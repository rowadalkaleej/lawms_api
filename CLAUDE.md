# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Backend of LAWMS (legal department operations): ASP.NET Core minimal APIs on .NET 11 (SDK pinned in
`global.json`), PostgreSQL (schema `lawms`), ASP.NET Core Identity with permission-based authorization.
Sibling repositories: `lawms_web` (Angular client) and `lawms_docs` (feature plans). Code comments cite the
plans as `03-design §4.1`, `05-api §3`, rule ids `R1`, `R2`… and so on: they point at
`lawms_docs/docs/backend/NN-<feature>/`. Every feature numbers its rules from `R1`, so look an id up in the
plan of the feature whose code cites it. Read the plan of a feature before changing it.

## Commands

```bash
dotnet build LAWMS.slnx                      # warnings are errors (Directory.Build.props)
dotnet test --solution LAWMS.slnx            # everything; CI adds --max-parallel-test-modules 1
dotnet test --project tests/LAWMS.UnitTests  # one test project
dotnet test --project tests/LAWMS.UnitTests --filter-class "*PermissionResolverTests"
dotnet test --project tests/LAWMS.IntegrationTests --filter-method "*Wrong_password_and_unknown_email*"
dotnet run --project API                     # applies migrations and seeds default roles on start
dotnet tool restore && dotnet ef migrations add <Name> --project Infrastructure --startup-project API -o Persistence/Migrations
```

- Tests run on Microsoft.Testing.Platform with xunit v3: filter with `--filter-class`, `--filter-method`,
  `--filter-namespace`, `--filter-trait` (not `--filter "FullyQualifiedName~..."`).
- Integration and performance tests need PostgreSQL: Docker (Testcontainers) by default, or set
  `LAWMS_TEST_CONNECTION` to an existing server; a fresh database is created per run.
- Performance tests assert p95 budgets and write query plans; `LAWMS_PERF_TOLERANCE` (and the per-feature
  `LAWMS_<FEATURE>_PERF_TOLERANCE`) loosen the budgets on slow machines. CI runs test projects one at a time
  so the load tests do not share the CPU.
- Running the API locally needs the `JwtSettings:Key` and `RefreshTokens:HashKey` user-secrets (see README).
  Package versions are central in `Directory.Packages.props`.

## Architecture

Layers, enforced by `tests/LAWMS.ArchitectureTests`: `SharedKernel` ← `Domain` ← `Application` ←
`Infrastructure` ← `API`.

Request flow for one endpoint:

1. `API/Endpoints/*Endpoints.cs`: one `IEndpoint` class per route group, found by reflection
   (`MapEndpoints`). Handlers are static methods that take an `IQueryHandler<,>` / `ICommandHandler<>` from
   DI and return `result.IsSuccess ? Results.X(...) : result.ToProblem()`.
2. `Application/Features/<Feature>/<Feature>Features.cs`: the query / command records, their FluentValidation
   validators and thin handlers, usually one file per feature (`Auths/` has `Commands/` and `Queries/`).
   Handlers are registered by a Scrutor scan and wrapped by decorators: Logging (outer) → Validation →
   handler. There is no MediatR. The KPI, handover and work item attachment endpoints skip this step and call
   their service directly, so no validator or logging decorator runs for them: the service checks the input.
3. Handlers call service interfaces in `Application/Interfaces`; the implementations with the EF Core and
   business logic live in `Infrastructure` (`Services/` for identity and admin, one folder per later feature:
   `WorkItems/`, `Tasks/`, `Routings/`, `Kpis/`, `Reports/`, `Correspondence/`, `Documents/`,
   `Handovers/`, `Notifications/`).
4. Pure rules with no I/O sit in `Domain/Services` (`*Policy`, `PermissionResolver`, `KpiMath`, …), error
   values in `Domain/Errors`, fixed values and catalogs in `Domain/Constants`.

Failures are values, not exceptions: `Result` / `Error` (SharedKernel) become RFC 9457 ProblemDetails with a
`code` extension in `API/Infrastructure/CustomResults.cs`. The web client translates that `code`
(`errors.<code>` in its `ar.json` / `en.json`), so a new error code needs both texts there.

### One write = one unit of work

The order in a service is: change the entities → `INotificationPublisher.Publish` → KPI recorder / hooks →
`IAuditService.LogAsync` **last**.

- `Publish` only adds an outbox row; `NotificationDispatcher` sends it after the commit.
- `IKpiRecorder` and the lifecycle hooks add to the caller's unit of work and do not save (the exception is
  `OnAccessChangedAsync`, which runs after the save, in the same transaction).
- `LogAsync` calls `SaveChanges`, so it also saves everything still pending.
- Editable records carry a row version; clients send it back as `version`.

### Modules react to each other through interfaces

A work item or task never calls later modules directly. They register `IWorkItemLifecycleHook`,
`ITaskLifecycleHook`, `IWorkItemCloseGuard`, `IWorkItemArchiveGuard`, `IDeleteGuard` (legal hold) and
`ICalendarSource` in `Infrastructure/DependencyInjection.cs`. The registration order matters there: tasks, then
routings, then KPIs, so that KPI facts see the tasks a close has already cancelled. Reports, correspondence
and documents follow.

A new table with a `storage_key` must be added to `Infrastructure/WorkItems/AttachmentMaintenance.cs`: the
orphan cleanup deletes every file whose owner table is not listed.

### Authorization

- `Domain/Constants/Permissions.cs` is the permission catalog (`<module>.<action>`, snake case), with labels
  in `PermissionCatalog.cs` and the default role grants in `DefaultRoles.cs`. Adding a permission touches all
  three, and the web client's generated `permissions.ts` (`npm run gen:permissions` in `lawms_web`).
- Every `/api` endpoint must be `AllowAnonymous`, carry `HasPermissionAttribute` / `HasAnyPermissionAttribute`
  metadata, or be marked `SelfScopedAttribute` / `AnyAuthenticatedUserAttribute`. `ValidateEndpointPermissions`
  and `ValidateNoDuplicateRoutes` run at startup and throw otherwise, so a forgotten gate fails every
  integration test.
- A permission opens the module, not every record. Each module has one visibility rule, `IWorkItemAccess`,
  `ITaskAccess`, `IReportAccess`, `ICorrespondenceAccess` or `IDocumentAccess`: every list, count, search and
  detail goes through its `Visible(...)`. A hidden record answers like a missing one. A routing has no
  interface of its own: the inbox lists it to its sender and recipient only, and only while they can see its
  record (`RoutingQueryService`).
- Restricted records are for the people assigned to them and for holders of `records.full_access` (system role
  manager only, never granted on the permission screens). `AssignedRecordHandler` lets an assigned person read
  that one record without the module's read permission. A per-user denial wins over all of this.
- The `*Policy` classes in `Domain/Services` compute the `allowedActions` returned to the client, and the
  services check the same functions before acting. For documents the visibility rule exists twice, in SQL
  (`DocumentVisibility`) and in `DocumentPolicy.CanSee`: change both.
- Effective permissions = role grants plus per-user grant / deny overrides (`PermissionResolver`). A
  permission stamp is cached in memory; a stale one answers 401 `permissions_changed` and the client refreshes.
- Refresh tokens rotate, live in a `SameSite=Strict` cookie on `/api/auth`, and reuse of a rotated token is
  treated as theft and ends all the user's sessions. The one exception is a single retry within
  `RefreshTokens:GraceSeconds` (10) when the new token never arrived (`01-identity-and-auth/09-…`).
  Cookie endpoints also check the CSRF header and `Origin` (`API/Security`).

### Startup side effects

`Program.cs` applies migrations, prepares the photo and attachment folders (refuses to start if they are not
writable), seeds missing default roles (create-only, never edits an existing role) and, in Development only,
one admin from `AdminSeed`. The app also refuses to start on missing or weak secrets. Integration tests run
in the `Testing` environment with `Database:SeedDefaultRoles=false` and build their own data with
`TestDataBuilder`; they share one host through `[Collection(ApiCollection.Name)]`.

### State that is in memory

Per-account login / reset throttles, the permission-stamp cache and the KPI cache are in-process: the API is
designed for a single instance. Real-time notifications go over SignalR (`/hubs`, `NotificationsHub`).
