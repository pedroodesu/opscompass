# OpsCompass

[![CI](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml/badge.svg)](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

OpsCompass is an IT Service Management (ITSM) platform based on **ITIL 4**, focused on
**governance**: audit trail, segregation of duties, SLA tracking and approvals.

> **Status:** early development. Phase 1, step 2: the API skeleton runs and exposes a health endpoint.
> Business features (incidents, changes, audit) are coming in the next steps.

## Stack

| Layer | Technology |
|-------|------------|
| API | C# with ASP.NET Core on .NET 10 (LTS), Npgsql + Dapper, versioned SQL migrations (planned) |
| Database | PostgreSQL 18, with critical rules enforced in the database: constraints, triggers, functions (planned) |
| Web UI (phase 2) | TypeScript + React (Vite) |
| Inventory agent (phase 3) | Go, single executable feeding the CMDB |
| Tests | xUnit (unit tests without a database; integration tests against PostgreSQL) |
| CI | GitHub Actions |

## Project structure

```text
.
├── .github/workflows/ci.yml        # CI: repository hygiene + API build, tests and smoke test
├── src/
│   └── OpsCompass.Api/             # ASP.NET Core Web API
│       ├── Program.cs
│       ├── appsettings.json
│       └── Properties/launchSettings.json
├── tests/
│   └── OpsCompass.Api.Tests/       # xUnit tests (HTTP level, in memory)
├── Directory.Build.props           # Shared build settings (net10.0, nullable, warnings as errors)
├── Directory.Packages.props        # Exact NuGet package versions in one place
├── global.json                     # Pins the .NET SDK
├── OpsCompass.slnx                 # Solution
├── .env.example                    # Template for local configuration (never commit .env)
├── .gitattributes                  # Line endings (LF)
├── .gitignore
├── LICENSE                         # MIT
└── README.md
```

## Running

### Without Docker (recommended on Windows)

Requirements: **.NET SDK 10.0.404 or a later 10.0.4xx patch** ([download](https://dotnet.microsoft.com/download/dotnet/10.0)).
PostgreSQL is not needed yet; it arrives with the database step.

```powershell
git clone https://github.com/pedroodesu/opscompass.git
cd opscompass
dotnet run --project src/OpsCompass.Api
```

The API listens on `http://localhost:5080`. In another PowerShell window:

```powershell
Invoke-RestMethod http://localhost:5080/health
```

Expected output: `Healthy`.

### With Docker

Not available yet. A Docker setup will be added in a later step and verified by the CI.

## API

| Method | Path | Description | Response |
|--------|------|-------------|----------|
| GET | `/health` | Liveness check (a database check will be added later) | `200` with body `Healthy` |

## Business rules (planned)

- Incident priority P1 to P4 from an impact x urgency matrix; SLA clock pauses while waiting for the user.
- A change requester can never approve their own change, enforced by the database.
- The audit trail is append-only: UPDATE and DELETE are blocked by a trigger.

## Tests

```powershell
dotnet test OpsCompass.slnx
```

The CI also starts the compiled API and calls `GET /health`, printing the HTTP status code it received.

## Troubleshooting

- **`A compatible .NET SDK was not found` / `Requested SDK version: 10.0.404`:** install the .NET SDK 10.0.404 or a later 10.0.4xx patch. `global.json` pins the SDK on purpose, so everyone builds with the same version.
- **`Address already in use` or an old response after updating:** an old API process is still running in another window. Stop it (Ctrl+C) and run again.
- **Connection refused on `localhost:5080`:** check that `dotnet run` is still running and that it printed `Now listening on: http://localhost:5080`.

## Roadmap

- **Phase 1:** API in C# + PostgreSQL: structure, migrations, incidents with SLA, changes with approval, audit, tests, CI
  - [x] Repository structure and minimal CI
  - [x] API skeleton with health endpoint and tests
  - [ ] Database and migrations
  - [ ] Authentication (JWT)
  - [ ] Append-only audit trail
  - [ ] Incidents, then SLA
  - [ ] Changes with approval
  - [ ] Indicators
- **Phase 2:** React web interface on top of the API
- **Phase 3:** Go agent feeding the CMDB

## Configuration

Copy `.env.example` to `.env` and adjust the values when a step needs them. The real `.env` file is ignored by Git
and must never be committed. CI fails if an env file other than `.env.example` is tracked.

## License

[MIT](LICENSE)
