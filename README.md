# OpsCompass

[![CI](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml/badge.svg)](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

OpsCompass is an IT Service Management (ITSM) platform based on **ITIL 4**, focused on
**governance**: audit trail, segregation of duties, SLA tracking and approvals.

> **Status:** early development. Phase 1, step 4: passwords are hashed with Argon2id and the API can create
> demo users (one per role). Login with JWT is the next step; business features (incidents, changes, audit) follow.

## Stack

| Layer | Technology |
|-------|------------|
| API | C# with ASP.NET Core on .NET 10 (LTS), Npgsql, DbUp (versioned SQL migrations), Argon2id password hashing, Dapper (planned) |
| Database | PostgreSQL 18, with critical rules enforced in the database: constraints, triggers, functions |
| Web UI (phase 2) | TypeScript + React (Vite) |
| Inventory agent (phase 3) | Go, single executable feeding the CMDB |
| Tests | xUnit (unit tests without a database; integration tests against PostgreSQL) |
| CI | GitHub Actions (with a PostgreSQL service container) |

## Project structure

```text
.
├── .github/workflows/ci.yml        # CI: repository hygiene + API build, tests and smoke tests
├── scripts/
│   └── setup-local-db.ps1          # Creates the local database/role and stores the secrets (Windows)
├── src/
│   └── OpsCompass.Api/             # ASP.NET Core Web API
│       ├── Database/
│       │   ├── Migrations/         # Versioned SQL migrations (embedded in the assembly)
│       │   ├── DatabaseMigrator.cs # Applies pending migrations with DbUp
│       │   ├── DatabaseHealthCheck.cs
│       │   └── DemoUserSeeder.cs   # Creates one demo user per role (development only)
│       ├── Security/
│       │   └── PasswordHasher.cs   # Argon2id hashing and verification
│       ├── Program.cs
│       └── appsettings*.json
├── tests/
│   └── OpsCompass.Api.Tests/       # xUnit tests (in-memory HTTP + PostgreSQL integration tests)
├── Directory.Build.props           # Shared build settings (net10.0, nullable, warnings as errors)
├── Directory.Packages.props        # Exact NuGet package versions in one place
├── global.json                     # Pins the .NET SDK
├── OpsCompass.slnx                 # Solution
├── .env.example                    # Names of the settings (never commit real values)
├── .gitattributes                  # Line endings (LF)
├── .gitignore
├── LICENSE                         # MIT
└── README.md
```

## Running

### Without Docker (recommended on Windows)

Requirements:

- **.NET SDK 10.0.404 or a later 10.0.4xx patch** ([download](https://dotnet.microsoft.com/download/dotnet/10.0))
- **PostgreSQL 18** ([download](https://www.postgresql.org/download/windows/)) with the command line tools, and `psql` available in `PATH`

1. Clone the repository:

   ```powershell
   git clone https://github.com/pedroodesu/opscompass.git
   cd opscompass
   ```

2. Create the local database and role. The script asks for the `postgres` password (set during the
   PostgreSQL installation) and for a new password for the `opscompass` role, both at a hidden prompt.
   It stores the connection string in .NET user-secrets, outside the repository:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\setup-local-db.ps1
   ```

3. Run the API. In the Development environment it applies the SQL migrations and creates the demo users on startup:

   ```powershell
   dotnet run --project src/OpsCompass.Api
   ```

4. In another PowerShell window:

   ```powershell
   Invoke-RestMethod http://localhost:5080/health
   ```

   ```powershell
   Invoke-RestMethod http://localhost:5080/health/ready
   ```

   Both should print `Healthy`.

### Demo users

Created automatically in Development, one per role. All of them share the same **public demo password**,
so these accounts must never hold real data:

| Username | Role |
|----------|------|
| `requester.demo` | Requester |
| `analyst.demo` | Analyst |
| `approver.demo` | Approver |
| `auditor.demo` | Auditor |
| `admin.demo` | Administrator |

Password for all of them: `OpsCompass#Demo1`. Existing users are never changed, so running the API again is safe.
Creating demo users is refused in the Production environment.

### With Docker

Not available yet. A Docker setup will be added in a later step and verified by the CI.

## API

| Method | Path | Description | Response |
|--------|------|-------------|----------|
| GET | `/health` | Liveness: the process is up (does not touch the database) | `200` with body `Healthy` |
| GET | `/health/ready` | Readiness: the API can reach PostgreSQL | `200` `Healthy`, or `503` `Unhealthy` |

## Database

SQL migrations live in `src/OpsCompass.Api/Database/Migrations` and are applied by DbUp in file name order.
DbUp records each applied script in the `schemaversions` table, so the same code works on a brand new
database and on an existing one: only new scripts run, each inside its own transaction.

**Applied migrations are immutable.** A change is always a new file with the next number
(for example `0002_...sql`), never an edit of an old one.

| Migration | Content |
|-----------|---------|
| `0001_create_roles_and_users.sql` | `roles` (seeded with the five roles), `users`, `user_roles` |

Rules enforced by the database itself (not only by the application):

- Usernames are lowercase (`a-z`, `0-9`, `.`, `_`, `-`, 3 to 50 characters) and unique.
- E-mails are lowercase, well formed and unique.
- A user role must be one of the five known roles, and a user that still has roles cannot be deleted.

Migrations run on startup only when `Database:MigrateOnStartup` is `true`, and demo users are created only when
`Database:SeedDemoUsers` is `true`. Both are set in `appsettings.Development.json` and are `false` by default.

Passwords are never stored in clear text: `users.password_hash` holds an Argon2id hash that already contains its
random salt and parameters (`$argon2id$v=19$m=...,t=...,p=...$salt$hash`).

## Business rules (planned)

- Incident priority P1 to P4 from an impact x urgency matrix; SLA clock pauses while waiting for the user.
- A change requester can never approve their own change, enforced by the database.
- The audit trail is append-only: UPDATE and DELETE are blocked by a trigger.

## Tests

```powershell
dotnet test OpsCompass.slnx
```

Tests that need no database always run (this includes the password hashing tests). The **PostgreSQL integration tests** run when the environment
variable `OPSCOMPASS_TEST_CONNECTION` is set (the setup script sets it for you; open a new PowerShell
window afterwards). Without it they are reported as skipped. Each test creates its own temporary
database and drops it at the end, so the role must be allowed to create databases.

In CI, a PostgreSQL 18.7 service container provides the database and a guard test fails the build if the
variable is missing, so the integration tests can never be skipped silently. The CI also starts the compiled
API twice and prints the HTTP status it received from `GET /health` and from `GET /health/ready`
(the second run, against the database, also checks that migration `0001` was applied on startup).

## Troubleshooting

- **`A compatible .NET SDK was not found` / `Requested SDK version: 10.0.404`:** install the .NET SDK 10.0.404 or a later 10.0.4xx patch. `global.json` pins the SDK on purpose.
- **`psql` is not recognized:** open a **new** PowerShell window after installing PostgreSQL. If it still fails, add `C:\Program Files\PostgreSQL\18\bin` to your user `PATH`.
- **`password authentication failed`:** the script asks for two different passwords: the `postgres` one (from the installation) and the new one for the `opscompass` role. Run the script again to replace the role password.
- **The API stops with `Database:MigrateOnStartup is enabled but the connection string 'Default' is not configured`:** run `scripts/setup-local-db.ps1`, or set `ConnectionStrings__Default`.
- **The API stops with `Database:SeedDemoUsers must not be enabled in Production`:** demo users are for development only. Unset `Database__SeedDemoUsers` or run with `ASPNETCORE_ENVIRONMENT=Development`.
- **`/health/ready` returns `503`:** PostgreSQL is not running or the connection string is wrong. Check the Windows service `postgresql-x64-18` and the API log.
- **`Address already in use`, or `404`/`405`/`500` after updating:** an old API process is still running in another window. Stop it (Ctrl+C) and run again.
- **Integration tests are skipped:** `OPSCOMPASS_TEST_CONNECTION` is not visible in the current window. Open a new PowerShell window.

## Roadmap

- **Phase 1:** API in C# + PostgreSQL: structure, migrations, incidents with SLA, changes with approval, audit, tests, CI
  - [x] Repository structure and minimal CI
  - [x] API skeleton with health endpoint and tests
  - [x] Database and migrations (roles and users)
  - [x] Password hashing (Argon2id) and demo users
  - [ ] Authentication (JWT login and role-based authorization)
  - [ ] Append-only audit trail
  - [ ] Incidents, then SLA
  - [ ] Changes with approval
  - [ ] Indicators
- **Phase 2:** React web interface on top of the API
- **Phase 3:** Go agent feeding the CMDB

## Configuration

The API reads the connection string from `ConnectionStrings:Default` (user-secrets locally, the environment
variable `ConnectionStrings__Default` in CI and containers). `.env.example` lists the names of all settings.
Real values are never committed: `.env` files are ignored by Git, and CI fails if an env file other than
`.env.example` is tracked.

## License

[MIT](LICENSE)
