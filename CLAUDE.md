# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Backend of LAWMS (legal department operations): ASP.NET Core minimal APIs on .NET 11 (SDK pinned in
`global.json`), PostgreSQL (schema `lawms`), ASP.NET Core Identity with permission-based authorization.
Sibling repositories: `lawms_web` (Angular client) and `lawms_docs` (feature plans). Code comments cite the
plans as `03-design §4.1`, `05-api §3`, rule ids `R1`–`R22` and so on: they point at
`lawms_docs/docs/backend/NN-<feature>/`. Read the plan of a feature before changing it.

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
   validators and thin handlers, all in one file per feature. Handlers are registered by a Scrutor scan and
   wrapped by decorators: Logging (outer) → Validation → handler. There is no MediatR.
3. Handlers call service interfaces in `Application/Interfaces`; the implementations with the EF Core and
   business logic live in `Infrastructure` (`Services/` for identity and admin, one folder per later feature:
   `WorkItems/`, `Tasks/`, `Routings/`, `Kpis/`, `Reports/`, `Correspondence/`,
   `Documents/`, `Handovers/`, `Notifications/`).
4. Pure rules with no I/O sit in `Domain/Services` (`*Policy`, `PermissionResolver`, `KpiMath`, …), error
   values in `Domain/Errors`, fixed values and catalogs in `Domain/Constants`.

Failures are values, not exceptions: `Result` / `Error` (SharedKernel) become RFC 9457 ProblemDetails with a
`code` extension in `API/Infrastructure/CustomResults.cs`. The web client switches on that `code`.

### Authorization

- `Domain/Constants/Permissions.cs` is the permission catalog (`<module>.<action>`, snake case), with labels
  in `PermissionCatalog.cs` and the default role grants in `DefaultRoles.cs`. Adding a permission touches all
  three, and the web client's generated `permissions.ts` (`npm run gen:permissions` in `lawms_web`).
- Every `/api` endpoint must be `AllowAnonymous`, carry `HasPermissionAttribute` / `HasAnyPermissionAttribute`
  metadata, or be marked `SelfScopedAttribute` / `AnyAuthenticatedUserAttribute`. `ValidateEndpointPermissions`
  and `ValidateNoDuplicateRoutes` run at startup and throw otherwise, so a forgotten gate fails every
  integration test.
- Effective permissions = role grants plus per-user grant / deny overrides (`PermissionResolver`). A
  permission stamp is cached in memory; a stale one answers 401 `permissions_changed` and the client refreshes.
- Refresh tokens rotate, live in a `SameSite=Strict` cookie on `/api/auth`, and reuse of a rotated token is
  treated as theft. Cookie endpoints also check the CSRF header and `Origin` (`API/Security`).

### Startup side effects

`Program.cs` applies migrations, prepares the photo and attachment folders (refuses to start if they are not
writable), seeds missing default roles (create-only, never edits an existing role) and, in Development only,
one admin from `AdminSeed`. The app also refuses to start on missing or weak secrets. Integration tests run
in the `Testing` environment with `Database:SeedDefaultRoles=false` and build their own data with
`TestDataBuilder`; they share one host through `[Collection(ApiCollection.Name)]`.

### State that is in memory

Per-account login / reset throttles, the permission-stamp cache and the KPI cache are in-process: the API is
designed for a single instance. Real-time notifications go over SignalR (`/hubs`, `NotificationsHub`).
