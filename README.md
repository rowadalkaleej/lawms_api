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

# 3. Run (migrations are applied on start; in Development the default roles are seeded, never users)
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

In production pass secrets as environment variables, e.g. `JwtSettings__Key`, `RefreshTokens__HashKey`.

## Deployment rules

- Serve the SPA and the API from the **same site**, ideally the same origin (SPA at `/`, API at
  `/api` behind one reverse proxy). The refresh cookie is `SameSite=Strict` and host-only (R16).
- HTTPS only; HSTS is sent outside Development. Add the proxy address to `ForwardedHeaders:KnownProxies`.
- Per-account login / reset limits and the permission-stamp cache are in memory: run one instance,
  or move them to a shared store before scaling out.

### Rotating the JWT signing key (R3)

1. Set `JwtSettings:PreviousKey` = current key and `PreviousKeyId` = current `KeyId`.
2. Set `JwtSettings:Key` = new key and a new `KeyId`; restart. New tokens use the new key, old ones
   stay valid until they expire (≤ 10 minutes).
3. After 15 minutes remove `PreviousKey` / `PreviousKeyId`.

Changing `RefreshTokens:HashKey` signs everybody out (all stored hashes stop matching).

## Default roles and the first administrator

**Development:** on start, the API creates the 7 default roles (admin, manager, leader, employee,
reviewer, approver, viewer) with the default permission matrix from the `DevelopmentSeed` section of
`appsettings.Development.json`. It only creates roles that are missing: existing roles, and any
matrix changes made in the app, are never touched. Set `DevelopmentSeed:Enabled` to `false` to turn
it off. An unknown permission key in that section stops startup with the reason.

**Every other environment (Production included):** nothing is seeded, even if the section is
copied into another settings file. A safer way to load roles in production is still to be decided.

**Users are never seeded**, in any environment. Create the first administrator yourself:

1. Outside Development, insert roles into `lawms.roles` and their permissions into `lawms.role_claims`
   (`claim_type = 'permissions'`, `claim_value = '<permission key>'`, plus `"group"` and `display_name`).
2. Create the first administrator with a password hashed by Identity, never plain SQL text. One way
   is a throw-away console app that references `Microsoft.Extensions.Identity.Core`:

   ```csharp
   var hash = new Microsoft.AspNetCore.Identity.PasswordHasher<object>().HashPassword(new object(), "<temporary password>");
   Console.WriteLine(hash);
   ```

   Insert the user into `lawms.users` with that `password_hash`, `normalized_email` /
   `normalized_user_name` in upper case, a random `security_stamp` and `concurrency_stamp`,
   `is_active = true`, `lockout_enabled = true`, `must_change_password = true`, and link the admin role
   in `lawms.user_roles`.
3. Sign in, change the password, and create everyone else through `POST /api/users`.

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
