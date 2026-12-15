# LAWMS API

Backend of LAWMS (legal department operations). ASP.NET Core on **.NET 11**, PostgreSQL, ASP.NET Core
Identity with **permission-based authorization**. Layout and conventions follow the
`decorator-erp/backend` reference (SharedKernel / Domain / Application / Infrastructure / API, CQRS
with Scrutor decorators, minimal APIs through `IEndpoint`, `Result` / `Error` → ProblemDetails).

Design documents: `lawms_docs/docs/backend/01-identity-and-auth/` (business context, architecture,
design with security rules R1–R22, schema, API reference, implementation plan).

## Run locally

Requirements: .NET SDK 11.0.101 (pinned in `global.json`), PostgreSQL 16+.

```bash
# 1. PostgreSQL (any local server works; Docker example)
docker run -d --name lawms-db -p 5432:5432 \
  -e POSTGRES_USER=lawms -e POSTGRES_PASSWORD=lawms_dev_only -e POSTGRES_DB=lawms postgres:17-alpine

# 2. Secrets (never in appsettings or the repository, rule R1 / R9).
#    Two different random values of at least 32 bytes each.
cd API
dotnet user-secrets set "JwtSettings:Key"        "$(openssl rand -base64 48)"
dotnet user-secrets set "RefreshTokens:HashKey"  "$(openssl rand -base64 48)"

# 3. Run (migrations and the default roles are applied on start; users are never seeded)
dotnet run
```

Development serves the OpenAPI document at `/openapi/v1.json` and Scalar at `/scalar`.
`appsettings.Development.json` turns off the HTTPS check on `/api/auth`, uses the `LogOnly` email
sender (logs recipient and subject only) and points reset links at `http://localhost:4200`.

The app refuses to start when a secret is missing or too short, when the refresh pepper equals a
JWT key, or when any `/api` endpoint is neither anonymous, permission-gated nor marked self-scoped.

## Configuration

| Section | Keys | Notes |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | | PostgreSQL; schema `lawms` |
| `JwtSettings` | `Issuer`, `Audience`, `Key`\*, `KeyId`, `PreviousKey`\*, `PreviousKeyId`, `AccessTokenMinutes` (≤ 15) | \* secrets |
| `RefreshTokens` | `HashKey`\*, `IdleHours` (8), `AbsoluteDays` (7), `MaxSessionsPerUser` (5), `RetentionDays` (90) | \* secret |
| `Identity` | `PasswordMinLength` (10), `LockoutMaxAttempts` (5), `LockoutMinutes` (15), `ResetTokenMinutes` (120) | |
| `Cors:AllowedOrigins` | list | exact SPA origins; also the CSRF `Origin` allowlist |
| `Security:RequireHttps` | `true` | plain HTTP on `/api/auth/*` is refused |
| `RateLimits` | `LoginPerIpPerMinute` (20), `RefreshPerIpPerMinute` (30) | per-account limits are fixed in code |
| `Email` | `Provider` (`Smtp` / `LogOnly`), `Smtp:Host`, `Port`, `EnableSsl`, `From`, `UserName`, `Password`\* | |
| `Frontend:ResetPasswordUrl` | absolute URL | reset and welcome links |
| `ForwardedHeaders:KnownProxies` | IP list | the reverse proxy in front of the API |
| `Storage:PhotosPath` | folder path | profile picture files; required outside Development (default there: `API/App_Data/photos`) |

In production pass secrets as environment variables, e.g. `JwtSettings__Key`, `RefreshTokens__HashKey`.

## Deployment rules

- Serve the SPA and the API from the **same site**, ideally the same origin (SPA at `/`, API at
  `/api` behind one reverse proxy). The refresh cookie is `SameSite=Strict` and host-only (R16).
- HTTPS only; HSTS is sent outside Development. Add the proxy address to `ForwardedHeaders:KnownProxies`.
- Per-account login / reset limits and the permission-stamp cache are in memory: run one instance,
  or move them to a shared store before scaling out.
- Profile pictures are files in `Storage:PhotosPath` (`{userId}/{version}_{master|320|96}.webp`). Keep the folder
  **outside** the web root, give the API user write access only to it, and **back it up together with the
  database** (a restore needs both). With more than one API server it must be a shared folder. The API refuses
  to start if it cannot write there, and moves pictures still stored in the database to files at startup.

### Rotating the JWT signing key (R3)

1. Set `JwtSettings:PreviousKey` = current key and `PreviousKeyId` = current `KeyId`.
2. Set `JwtSettings:Key` = new key and a new `KeyId`; restart. New tokens use the new key, old ones
   stay valid until they expire (≤ 10 minutes).
3. After 15 minutes remove `PreviousKey` / `PreviousKeyId`.

Changing `RefreshTokens:HashKey` signs everybody out (all stored hashes stop matching).

## Default roles and the first administrator

**Default roles** are defined in code (`Domain/Constants/DefaultRoles.cs`): admin, manager, leader,
employee, reviewer, approver and viewer, with their default permissions. On every start, after the
migrations, the API creates any of them that is missing, as system roles. It never changes a role
that already exists, so permissions you add or remove in the matrix are kept. Set
`Database:SeedDefaultRoles` to `false` to turn this off (the integration tests do).

**Development admin.** In the Development environment only, the API also creates one administrator
on startup from `AdminSeed:Email` (in `appsettings.Development.json`) and `AdminSeed:Password`, which
you set once with user-secrets so it never reaches git:

```bash
dotnet user-secrets set "AdminSeed:Password" "<at least 10 chars, upper, lower, digit, symbol>" --project API
```

It is create-only: if a user with that email exists, nothing changes. The password is hashed by
Identity and must meet the password policy; the user is active, has the `admin` role and is not asked
to change the password. Leave the password empty to skip it. It never runs outside Development.

**No other users are seeded**, and nothing is seeded in other environments. Create the first
production administrator yourself:

1. Create the first administrator with a password hashed by Identity, never plain SQL text. One way
   is a throw-away console app that references `Microsoft.Extensions.Identity.Core`:

   ```csharp
   var hash = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(new object(), "<temporary password>");
   Console.WriteLine(hash);
   ```

   Insert the user into `lawms.users` with that `password_hash`, `normalized_email` /
   `normalized_user_name` in upper case, a random `security_stamp` and `concurrency_stamp`,
   `is_active = true`, `lockout_enabled = true`, `must_change_password = true`, and link the admin role
   in `lawms.user_roles`.
2. Sign in, change the password, and create everyone else through `POST /api/users`.

## Tests

```bash
dotnet test --solution LAWMS.slnx
```

- `LAWMS.ArchitectureTests`: layer dependency rules.
- `LAWMS.UnitTests`: permission catalog and permission algebra.
- `LAWMS.IntegrationTests`: the real API on PostgreSQL through `WebApplicationFactory`. Uses
  Testcontainers (Docker) by default, or an existing server when `LAWMS_TEST_CONNECTION` is set
  (a fresh database is created per run). Includes one or more tests per security rule R1–R22 and the
  role × admin-endpoint matrix. Tests build their own data with `TestDataBuilder`.

## API overview

| Group | Routes |
|---|---|
| `/api/auth` | `login`, `refresh-token`, `logout`, `logout-everywhere`, `sessions`, `forgot-password`, `reset-password`, `change-password`, `me`, `me/permissions` |
| `/api/users` | list, detail, create, update, activate / deactivate, unlock, reset-password, roles, effective permissions, overrides |
| `/api/roles` | list, detail, create, update, delete, permissions |
| `/api/permissions` | catalog, matrix, matrix cell |

Full contract: `lawms_docs/docs/backend/01-identity-and-auth/05-api.md`.
