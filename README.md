# OpsCompass

[![CI](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml/badge.svg)](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

OpsCompass is an IT Service Management (ITSM) platform based on **ITIL 4**, focused on
**governance**: audit trail, segregation of duties, SLA tracking and approvals.

> **Status:** early development. Phase 1 is feature complete: incidents with SLA, changes with CAB approval,
> audit trail, indicators and role-based authorization. The web interface (phase 2) comes next.

## Stack

| Layer | Technology |
|-------|------------|
| API | C# with ASP.NET Core on .NET 10 (LTS), Npgsql, DbUp (versioned SQL migrations), Argon2id password hashing, JWT bearer authentication, Dapper |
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
│       ├── Audit/
│       │   ├── AuditService.cs     # Writes and reads the audit trail
│       │   └── AuditEndpoints.cs   # GET /audit (auditors and administrators only)
│       ├── Database/
│       │   ├── Migrations/         # Versioned SQL migrations (embedded in the assembly)
│       │   ├── DatabaseMigrator.cs # Applies pending migrations with DbUp
│       │   ├── DatabaseHealthCheck.cs
│       │   └── DemoUserSeeder.cs   # Creates one demo user per role (development only)
│       ├── Changes/
│       │   ├── ChangeService.cs    # Change lifecycle: risk, approval, schedule (audited)
│       │   ├── ChangeEndpoints.cs  # The /changes routes
│       │   └── ChangeModels.cs     # Request/response types, change types and statuses
│       ├── Indicators/
│       │   ├── IndicatorService.cs    # Reads the indicators calculated by the database
│       │   └── IndicatorEndpoints.cs  # GET /indicators
│       ├── Incidents/
│       │   ├── IncidentService.cs  # Opens, assigns and moves incidents (audited)
│       │   ├── IncidentEndpoints.cs# The /incidents routes
│       │   └── IncidentModels.cs   # Request/response types, impact and urgency names
│       ├── Auth/
│       │   ├── AuthEndpoints.cs    # POST /auth/login and GET /auth/me
│       │   └── UserAuthenticator.cs# Checks username, password and active status
│       ├── Security/
│       │   ├── PasswordHasher.cs   # Argon2id hashing and verification
│       │   ├── TokenService.cs     # Issues signed JWTs
│       │   ├── JwtOptions.cs       # JWT settings (the signing key is a secret)
│       │   ├── CurrentUser.cs      # The caller and roles, read from the token
│       │   └── Policies.cs         # Roles allowed on each protected action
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
   It stores the connection string and a random JWT signing key in .NET user-secrets, outside the repository:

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

### Trying the login

With the API running, in another PowerShell window:

```powershell
$body = @{ username = "analyst.demo"; password = "OpsCompass#Demo1" } | ConvertTo-Json
```

```powershell
$login = Invoke-RestMethod -Method Post -Uri http://localhost:5080/auth/login -ContentType "application/json" -Body $body
```

```powershell
Invoke-RestMethod -Uri http://localhost:5080/auth/me -Headers @{ Authorization = "Bearer $($login.accessToken)" }
```

The last command prints the user and the roles taken from the token.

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
| POST | `/incidents` | Opens an incident. Body: `title` (3 to 200 characters), `description` (up to 5000), `impact` and `urgency` (`HIGH`, `MEDIUM` or `LOW`). The caller becomes the requester | `201` with the incident and a `Location` header; `400` with the invalid fields; `401` without a token; `403` for auditors |
| GET | `/incidents` | Lists incidents, newest first. Optional `?status=`, `?sla=` (an SLA state, to find incidents `AT_RISK` or `BREACHED`) and `?limit=` (1 to 200, default 50) | `200`; `400` for an unknown status or SLA state |
| GET | `/incidents/{id}` | Shows one incident | `200`; `404` if it does not exist **or you may not see it** |
| POST | `/incidents/{id}/assign` | Assigns the incident. Body: `assigneeUsername` (an active analyst or administrator), optional `reason`. Only analysts and administrators | `200` with the incident; `400` for an invalid assignee; `403`; `404`; `409` if the incident is closed |
| POST | `/incidents/{id}/transitions` | Moves the incident to another status. Body: `toStatus`, plus `reason` (required for `PENDING` and `REOPENED`) or `resolution` (required for `RESOLVED`) | `200` with the incident; `400` for missing fields; `403`; `404`; `409` if the status machine refuses the change |
| POST | `/changes` | Opens a change request in `DRAFT`. Body: `title` (3 to 200 characters), `description` (1 to 5000), `type` (`STANDARD`, `NORMAL` or `EMERGENCY`). Auditors cannot | `201` with the change; `400`; `401`; `403` |
| GET | `/changes` | Lists changes, newest first. Optional `?status=`, `?type=` and `?limit=` (1 to 200, default 50) | `200`; `400` for an unknown status or type |
| GET | `/changes/{id}` | Shows one change, including `decisionComment` once the CAB has decided | `200`; `404` if it does not exist **or you may not see it** |
| GET | `/changes/risk-questions` | The questionnaire, with the weight of each question | `200`; `401` |
| PUT | `/changes/{id}/risk` | Saves or replaces the risk answers of a `DRAFT` change. Body: `answers`, an object with every question code set to `true` or `false`. The requester, analysts and administrators | `200` with the change and its `risk`; `400`; `403`; `404`; `409` if it is no longer `DRAFT` |
| POST | `/changes/{id}/submit` | Sends a `DRAFT` change to the CAB. The requester, analysts and administrators | `200`; `403`; `404`; `409` if it is not `DRAFT` or has no risk assessment |
| POST | `/changes/{id}/decision` | Body: `decision` (`APPROVED` or `REJECTED`), `comment` (required to reject). Only approvers, never on their own change | `200`; `400`; `403`; `404`; `409` if it is not `PENDING_APPROVAL` |
| POST | `/changes/{id}/schedule` | Body: `start` and `end` (ISO 8601 with offset), start in the future. Analysts and administrators | `200`; `400`; `403`; `404`; `409` if it is not `APPROVED` |
| POST | `/changes/{id}/transitions` | Body: `status` (`IMPLEMENTING`, `COMPLETED`, `FAILED` or `CANCELLED`), `comment` (required to fail or cancel). Analysts and administrators; the requester may cancel | `200`; `400`; `403`; `404`; `409` if the status path is not allowed |
| GET | `/indicators` | Totals for a period. Optional `from` and `to` (ISO 8601 with offset), default the last 30 days. Not for requesters | `200`; `400`; `401`; `403` |
| GET | `/audit` | Audit trail, newest first. Optional `?limit=` (1 to 200, default 50). Only roles `AUDITOR` and `ADMINISTRATOR` | `200` with the events; `401` without a token; `403` for other roles |
| POST | `/auth/login` | Body `{"username": "...", "password": "..."}`. Returns a JWT | `200` with `accessToken`, `tokenType`, `expiresAtUtc`; `400` if a field is missing; `401` if the credentials are wrong |
| GET | `/auth/me` | Requires `Authorization: Bearer <token>`. Shows who is calling | `200` with `id`, `username`, `fullName`, `roles`; `401` without a valid token |

## Database

SQL migrations live in `src/OpsCompass.Api/Database/Migrations` and are applied by DbUp in file name order.
DbUp records each applied script in the `schemaversions` table, so the same code works on a brand new
database and on an existing one: only new scripts run, each inside its own transaction.

**Applied migrations are immutable.** A change is always a new file with the next number
(for example `0002_...sql`), never an edit of an old one.

| Migration | Content |
|-----------|---------|
| `0001_create_roles_and_users.sql` | `roles` (seeded with the five roles), `users`, `user_roles` |
| `0002_create_audit_log.sql` | `audit_log`, the append-only audit trail, and the triggers that protect it |
| `0003_create_incidents.sql` | `incidents`, the priority matrix and the status state machine |
| `0004_add_incident_sla.sql` | SLA policies, the clock columns, the state functions and the `incident_sla` view |
| `0005_create_change_requests.sql` | `change_requests`, the change status machine and the no self-approval constraint |
| `0006_add_change_risk_assessment.sql` | `risk_questions`, `change_risk_assessments`, the score trigger and the assessment requirement |
| `0007_require_cab_approver.sql` | Only an active approver can approve or reject |
| `0008_add_change_schedule.sql` | Planned window and implementation times |
| `0009_add_operational_indicators.sql` | `operational_indicators` function |

Rules enforced by the database itself (not only by the application):

- Usernames are lowercase (`a-z`, `0-9`, `.`, `_`, `-`, 3 to 50 characters) and unique.
- E-mails are lowercase, well formed and unique.
- A user role must be one of the five known roles, and a user that still has roles cannot be deleted.

Migrations run on startup only when `Database:MigrateOnStartup` is `true`, and demo users are created only when
`Database:SeedDemoUsers` is `true`. Both are set in `appsettings.Development.json` and are `false` by default.

Passwords are never stored in clear text: `users.password_hash` holds an Argon2id hash that already contains its
random salt and parameters (`$argon2id$v=19$m=...,t=...,p=...$salt$hash`).

## Incidents

An incident is an unplanned interruption of a service. Opening one needs a title, a description, an **impact**
(how many people or how much business is affected) and an **urgency** (how fast it must be fixed).

**Priority** is calculated by the database, never typed by the client (a manual value is rejected):

| Impact \ Urgency | HIGH | MEDIUM | LOW |
|------------------|------|--------|-----|
| **HIGH** | P1 | P2 | P3 |
| **MEDIUM** | P2 | P3 | P4 |
| **LOW** | P3 | P4 | P4 |

**Status** always starts at `NEW` and can only change along these paths (a trigger rejects anything else):

```text
NEW -> IN_PROGRESS <-> PENDING
IN_PROGRESS -> RESOLVED -> CLOSED
RESOLVED -> REOPENED -> IN_PROGRESS
```

Also enforced by the database: an incident that is not `NEW` has an assignee; `RESOLVED` and `CLOSED` need a
resolution text; the requester and the creation time never change; a `CLOSED` incident cannot be changed at all.
The trigger raises the custom error codes `OC001` (closed), `OC002` (invalid status change) and `OC003`
(immutable field), which later steps map to HTTP `409`.

**Who sees what:** analysts, administrators and auditors see every incident; everyone else sees only the incidents
they opened. Asking for someone else's incident answers `404`, so the API never confirms that it exists.
Opening an incident writes an `INCIDENT_CREATED` audit event **in the same transaction**: both are saved or neither.

### Working on an incident

| Change | Who may ask |
|--------|-------------|
| Assign | Analysts and administrators |
| `IN_PROGRESS`, `PENDING`, `RESOLVED` | Analysts and administrators |
| `CLOSED`, `REOPENED` | Analysts and administrators, and the requester of that incident |

The analyst who moves a `NEW` incident to `IN_PROGRESS` takes it if nobody was assigned yet. Auditors can read
everything but change nothing. Someone who cannot see an incident gets `404` for these actions too.

The status machine is the database's. When it refuses a change the API answers **`409 Conflict`** with the reason
(for example `invalid incident status change: NEW -> RESOLVED`, or `incident 12 is closed and cannot be changed`),
and **nothing is saved or audited**. Every change that succeeds writes `INCIDENT_ASSIGNED` or
`INCIDENT_STATUS_CHANGED` (who, from and to, and the reason or resolution) **in the same transaction**.

| Problem | HTTP |
|---------|------|
| Missing or invalid field (`toStatus`, `reason`, `resolution`, `assigneeUsername`) | `400` |
| Not allowed for your role | `403` |
| Incident does not exist, or you may not see it | `404` |
| The incident is closed, or the status change is not legal (`OC001`, `OC002`, `OC003`) | `409` |

### SLA

Every incident has two clocks. The targets come from the table `sla_policies` (calendar time, 24x7):

| Priority | Response target | Resolution target |
|----------|-----------------|-------------------|
| P1 | 15 minutes | 4 hours |
| P2 | 30 minutes | 8 hours |
| P3 | 4 hours | 24 hours |
| P4 | 8 hours | 72 hours |

- **Response** runs from creation until the incident leaves `NEW` (the first response). It never pauses.
- **Resolution** runs from creation until `RESOLVED`. It **stops while the incident is `PENDING`** (waiting for the
  user) and while it is `RESOLVED`, so a reopened incident does not pay for that time.

Each clock has a state: `ON_TRACK`, `AT_RISK` (75% or more of the target used), `BREACHED`, `PAUSED` (resolution
only, while `PENDING`; an incident that was already over the target when it paused stays `BREACHED`) and `MET`.
The API returns them in the `sla` field of every incident (targets, due times and both states), and
`GET /incidents?sla=BREACHED` lists the incidents with any breached clock.

The clock fields (`first_response_at`, `pending_since`, `paused_seconds`, `resolved_at`, `closed_at`) are maintained
by the database trigger and cannot be changed by hand (error `OC003`). The states come from pure SQL functions
that take the current time as a parameter, which makes every boundary testable. Incidents that already existed when
migration `0004` ran get their first response time from their last known update.

```powershell
$body = @{ title = "Printer on fire"; description = "The 3rd floor printer is smoking"; impact = "HIGH"; urgency = "HIGH" } | ConvertTo-Json
```

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5080/incidents -ContentType "application/json" -Body $body -Headers @{ Authorization = "Bearer $($login.accessToken)" }
```

(`$login` comes from the login example above.)

## Changes

A change request is a planned modification of a service. It has a type (`STANDARD`, `NORMAL` or `EMERGENCY`),
starts as `DRAFT` and can only move along these paths (enforced by a trigger):

```text
DRAFT -> SUBMITTED -> PENDING_APPROVAL -> APPROVED -> SCHEDULED -> IMPLEMENTING -> COMPLETED | FAILED
PENDING_APPROVAL -> REJECTED
DRAFT, SUBMITTED, PENDING_APPROVAL, APPROVED, SCHEDULED -> CANCELLED
```

`REJECTED`, `COMPLETED`, `FAILED` and `CANCELLED` are final. Also enforced by the database:

- **The requester can never approve or reject their own change** (`ck_changes_no_self_approval`).
- From the decision onwards a change always records who decided and when.
- Title, description and type are frozen once the change leaves `DRAFT`, so what is approved cannot be rewritten.

**Who sees what:** analysts, approvers, administrators and auditors see every change; others see only their own.
Creating a change writes `CHANGE_CREATED` to the audit trail **in the same transaction**.

### Risk assessment

Six yes/no questions; "yes" always means more risk. The score is the sum of the weights answered "yes".

| Code | Question | Weight |
|------|----------|--------|
| `PRODUCTION_IMPACT` | Does it affect a production service used by many people? | 25 |
| `DOWNTIME` | Does it require downtime? | 20 |
| `NO_ROLLBACK` | Is it missing a tested rollback plan? | 25 |
| `NOT_TESTED` | Was it left untested outside production? | 15 |
| `SENSITIVE_DATA` | Does it touch sensitive or personal data? | 10 |
| `BUSINESS_HOURS` | Must it run during business hours? | 5 |

Levels: `LOW` (0 to 29), `MEDIUM` (30 to 59), `HIGH` (60 to 100). The database computes both, refuses
incomplete answers (`OC004`, HTTP `400`), freezes the assessment once the change leaves `DRAFT`, and does not let a
change be submitted without one. Each save writes `CHANGE_RISK_ASSESSED` to the audit trail in the same transaction.

### CAB approval

`submit` moves a change from `DRAFT` to `PENDING_APPROVAL`; one member of the Change Advisory Board (role
`APPROVER`) then approves or rejects it. The database enforces both rules: the decider must be an active approver
(`OC005`) and can never be the requester, even if the requester is an approver (`ck_changes_no_self_approval`).
`CHANGE_SUBMITTED`, `CHANGE_APPROVED` and `CHANGE_REJECTED` are audited in the same transaction.

Current limits: one approval is enough for any risk level, standard changes follow the same path as the others,
and there is no check for overlapping windows.

### Scheduling and implementation

An `APPROVED` change gets a planned window (`SCHEDULED`), is started (`IMPLEMENTING`) and ends as `COMPLETED` or
`FAILED`. The database requires the window, refuses a start in the past (`OC006`) and sets `started_at` and
`finished_at` itself. It does not require the implementation to start inside the window. Scheduling writes
`CHANGE_SCHEDULED`; the other steps write `CHANGE_STATUS_CHANGED` with the comment as the reason.

## Indicators

`GET /indicators` returns, for incidents and changes **opened in the period**: incidents opened and resolved, how
many were resolved within the SLA (`slaCompliancePct`), open incidents already breached, and changes opened,
completed, failed and rejected (`changeSuccessPct` = completed / (completed + failed)). A percentage is `null`
when there is nothing to measure.

## Audit trail

Every event answers four questions: **who** (`actor_username`, plus `actor_id` when the actor is a known user),
**when** (`occurred_at`, filled in by the database), **what** (`action`, `entity_type`, `entity_id`, `details`) and
**why** (`reason`). Today the API records `LOGIN_SUCCEEDED`, `LOGIN_FAILED` (the reason says if the user was unknown,
the password wrong or the user inactive), `USER_CREATED` (demo users, actor `system`), `INCIDENT_CREATED`, `INCIDENT_ASSIGNED`, `INCIDENT_STATUS_CHANGED`, `CHANGE_CREATED` and
`CHANGE_RISK_ASSESSED`, `CHANGE_SUBMITTED`, `CHANGE_APPROVED`, `CHANGE_REJECTED`, `CHANGE_SCHEDULED` and
`CHANGE_STATUS_CHANGED`.

The table is **append-only, enforced by the database**: triggers reject `UPDATE`, `DELETE` and `TRUNCATE` with
the error `audit_log is append-only`. The `action` format, the actor name length and the entity pair are checked by
constraints too. If an event cannot be recorded, the action that caused it fails: nothing happens without a trace.

Known limit: the owner of the table (or a superuser) can still drop the triggers. In production the API should
connect with a role that does not own the table; that hardening is planned.

## Authentication

- `POST /auth/login` checks the password against the Argon2id hash and issues a JWT signed with HMAC-SHA256.
  The token carries `sub` (user id), `preferred_username`, `name` and one `role` claim per role.
- Wrong password, unknown user and inactive user all return the same `401` answer, so the API never reveals which
  usernames exist. A hash is verified even for unknown users, so the response time does not reveal it either.
- Usernames longer than 200 characters, usernames with control characters and passwords longer than 1024
  characters are rejected with `400` before any database work.
- Tokens are not revoked: a token stays valid until it expires, even if the user is deactivated meanwhile.
  Keeping `Jwt:ExpiresMinutes` short limits that window.
- Tokens expire after `Jwt:ExpiresMinutes` (60 by default). The API accepts only HS256 tokens with the right issuer,
  audience and signature, and allows 30 seconds of clock skew.
- The **signing key is a secret**: at least 32 characters, random, different on every machine. It lives in user-secrets
  (created by `scripts/setup-local-db.ps1`) or in the environment variable `Jwt__SigningKey`, and the API refuses to
  start without it. It is never committed.

## Authorization

| Action | Requester | Analyst | Approver | Administrator | Auditor |
|--------|:---:|:---:|:---:|:---:|:---:|
| Open incidents and changes | yes | yes | yes | yes | no |
| Assign incidents, schedule changes | no | yes | no | yes | no |
| Approve or reject changes (not their own) | no | no | yes | no | no |
| Read indicators | no | yes | yes | yes | yes |
| Read the audit trail | no | no | no | yes | yes |

The roles come from the token and are checked by named policies (`Security/Policies.cs`). Rules that depend on
the record, such as "only your own change", are checked by the services and, when critical, by the database.

## Business rules

- Incident priority (P1 to P4) comes from an impact x urgency matrix, and the SLA clock pauses in `PENDING`.
- Incidents and changes can only follow the status paths enforced by the database.
- A change cannot be submitted without a risk assessment, and its score is computed by the database.
- Only an active approver can decide on a change, and never on their own.
- The audit trail is append-only: `UPDATE`, `DELETE` and `TRUNCATE` are blocked by the database.

- A scheduled change has a planned window, and its implementation times are set by the database.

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
- **The API stops with `Jwt:SigningKey must be set and have at least 32 characters`:** run `scripts/setup-local-db.ps1` (it generates the key) or set the environment variable `Jwt__SigningKey`.
- **`GET /incidents/{id}` returns `404` for an incident that exists:** you are not the requester and have no `ANALYST`, `ADMINISTRATOR` or `AUDITOR` role.
- **`POST /incidents/{id}/transitions` returns `409`:** the status machine refused the change. The answer says which one; follow the paths in the Incidents section.
- **`GET /incidents?sla=...` returns `400`:** the SLA state must be one of `ON_TRACK`, `AT_RISK`, `BREACHED`, `PAUSED` or `MET`.
- **`POST /incidents` returns `400`:** the answer lists the invalid fields. `impact` and `urgency` must be `HIGH`, `MEDIUM` or `LOW`.
- **`/audit` returns `403`:** the token is valid, but the user has no `AUDITOR` or `ADMINISTRATOR` role. Log in as `auditor.demo` or `admin.demo`.
- **An update or delete on `audit_log` fails with `audit_log is append-only`:** that is the protection working. Record a new event instead.
- **`/auth/login` returns `401` for a demo user:** the demo password is `OpsCompass#Demo1`, and demo users only exist if the API ran in Development with a migrated database. Users are never changed once created.
- **`/health/ready` returns `503`:** PostgreSQL is not running or the connection string is wrong. Check the Windows service `postgresql-x64-18` and the API log.
- **`Address already in use`, or `404`/`405`/`500` after updating:** an old API process is still running in another window. Stop it (Ctrl+C) and run again.
- **Integration tests are skipped:** `OPSCOMPASS_TEST_CONNECTION` is not visible in the current window. Open a new PowerShell window.

## Roadmap

- **Phase 1:** API in C# + PostgreSQL: structure, migrations, incidents with SLA, changes with approval, audit, tests, CI
  - [x] Repository structure and minimal CI
  - [x] API skeleton with health endpoint and tests
  - [x] Database and migrations (roles and users)
  - [x] Password hashing (Argon2id) and demo users
  - [x] Authentication (JWT login, `/auth/me`)
  - [x] Role-based authorization rules (per endpoint)
  - [x] Append-only audit trail
  - [x] Incidents: opening and reading (priority matrix, status state machine)
  - [x] Incidents: assigning and changing status through the API
  - [x] Incidents: SLA (targets by priority, clock that pauses while `PENDING`, at risk and breached)
  - [x] Changes: opening and reading (status machine, no self-approval in the database)
  - [x] Changes: risk assessment
  - [x] Changes: CAB approval
  - [x] Changes: scheduling and implementation
  - [x] Indicators
- **Phase 2:** React web interface on top of the API
- **Phase 3:** Go agent feeding the CMDB

## Configuration

The API reads the connection string from `ConnectionStrings:Default` (user-secrets locally, the environment
variable `ConnectionStrings__Default` in CI and containers). `.env.example` lists the names of all settings.
Real values are never committed: `.env` files are ignored by Git, and CI fails if an env file other than
`.env.example` is tracked.

## License

[MIT](LICENSE)
