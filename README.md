# OpsCompass

[![CI](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml/badge.svg)](https://github.com/pedroodesu/opscompass/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

OpsCompass is an IT Service Management (ITSM) platform based on **ITIL 4**, focused on
**governance**: audit trail, segregation of duties, SLA tracking and approvals.

> **Status:** early development (Phase 1, step 1: repository structure and minimal CI).
> Nothing runnable yet.

## Planned stack

| Layer | Technology |
|-------|------------|
| API | C# with ASP.NET Core on .NET 10 (LTS), Npgsql + Dapper, versioned SQL migrations |
| Database | PostgreSQL 18 (critical rules enforced in the database: constraints, triggers, functions) |
| Web UI (phase 2) | TypeScript + React (Vite) |
| Inventory agent (phase 3) | Go, single executable feeding the CMDB |
| Tests | xUnit (unit tests without a database; integration tests against PostgreSQL) |
| CI | GitHub Actions |

## Planned modules

1. Incident management (priority matrix, SLA with pausable clock)
2. Change enablement (risk assessment, CAB approval, requester cannot approve own change)
3. Problem management
4. Service requests with a service catalog
5. CMDB (configuration items and impact queries)
6. Knowledge base
7. Cross-cutting governance: roles, append-only audit trail, KPIs

## Roadmap

- **Phase 1:** API in C# + PostgreSQL (structure, migrations, incidents with SLA, changes with approval, audit, tests, CI)
- **Phase 2:** React web interface on top of the API
- **Phase 3:** Go agent feeding the CMDB

## Repository layout

```text
.
├── .github/workflows/ci.yml   # Continuous integration
├── .env.example               # Template for local configuration (never commit .env)
├── .gitattributes             # Line ending rules (LF)
├── .gitignore
├── LICENSE                    # MIT
└── README.md
```

## Configuration

Copy `.env.example` to `.env` and adjust the values. The real `.env` file is ignored by Git
and must never be committed. CI fails if an env file other than `.env.example` is tracked.

## License

[MIT](LICENSE)
