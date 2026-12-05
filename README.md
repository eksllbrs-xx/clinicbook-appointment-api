# ClinicBook — Appointment & Reservation API

![CI](https://github.com/eksllbrs-xx/clinicbook-appointment-api/actions/workflows/ci.yml/badge.svg)
![.NET](https://img.shields.io/badge/.NET-10%20LTS-512BD4?logo=dotnet&logoColor=white)
![MySQL](https://img.shields.io/badge/MySQL-8.4-4479A1?logo=mysql&logoColor=white)
![License](https://img.shields.io/badge/license-MIT-green)

A REST API for clinic appointment booking, built with **ASP.NET Core 10** and **MySQL**. Patients find free time slots and book them; staff manage services and schedules. The database itself **guarantees that a practitioner can never be double-booked**, even when two requests arrive at the same moment.

> **Project status: 🚧 in development (week 1 of 4).** The project skeleton, CI, Docker setup and health checks are done. Authentication is next. See the [roadmap](#roadmap).

## Why this project

Small clinics often book by phone or spreadsheet, which leads to double bookings, unclear availability and no cancellation policy. The interesting engineering problem is **concurrency**. "Check whether the slot is free, then insert" is a race condition. ClinicBook solves it with a slot-occupancy table whose primary key makes overlapping bookings impossible ([ADR-002](docs/decisions.md#adr-002-prevent-double-booking-with-a-slot-occupancy-table-and-a-primary-key)).

## Planned features

- JWT authentication with refresh-token rotation, account lockout and rate limiting
- Roles: **Admin**, **Practitioner**, **Patient**
- Services, practitioners, weekly working hours and leave/exceptions
- Availability search that computes free slots, time-zone aware (UTC storage)
- Booking, rescheduling and cancellation with clinic policies
- Background email-confirmation queue and audit log

Full details: [requirements](docs/requirements.md) · [architecture & ERD](docs/architecture.md) · [design decisions](docs/decisions.md)

## Tech stack

| Layer | Technology |
|---|---|
| API | ASP.NET Core 10 minimal APIs, OpenAPI 3.1, Scalar docs UI |
| Data | EF Core 10, MySQL 8.4 (`MySql.EntityFrameworkCore`) |
| Logging & errors | Serilog, RFC 9457 ProblemDetails |
| Testing | xUnit v3, WebApplicationFactory, Testcontainers (real MySQL) |
| DevOps | Docker, Docker Compose, GitHub Actions |

## Project structure

```
src/
  ClinicBook.Domain/        # pure business rules (no framework dependencies)
  ClinicBook.Api/           # endpoints, data access, infrastructure
tests/
  ClinicBook.UnitTests/         # fast domain tests
  ClinicBook.IntegrationTests/  # full HTTP pipeline against real MySQL
docs/                       # requirements, architecture, decision records
```

## Getting started

### Option A — Docker Compose (easiest)

Requires Docker.

```bash
git clone https://github.com/eksllbrs-xx/clinicbook-appointment-api.git
cd clinicbook-appointment-api
cp .env.example .env        # then edit the passwords in .env
docker compose up --build
```

- API: http://localhost:8080
- Interactive API docs: http://localhost:8080/scalar
- Health: http://localhost:8080/health · readiness (checks MySQL): http://localhost:8080/health/ready

### Option B — run the API with the .NET SDK

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) and a MySQL 8.x server (for example `docker compose up mysql`).

```bash
cd src/ClinicBook.Api
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:ClinicDb" "Server=localhost;Port=3306;Database=clinicbook;User=clinicbook;Password=<your password>"
dotnet run
```

### Configuration

| Setting | Environment variable | Description |
|---|---|---|
| `ConnectionStrings:ClinicDb` | `ConnectionStrings__ClinicDb` | MySQL connection string (required) |
| `Serilog:MinimumLevel:Default` | `Serilog__MinimumLevel__Default` | Log level (default `Information`) |

Secrets are never committed. Use `.env` (git-ignored) for Docker, and user-secrets or environment variables otherwise.

## Running the tests

```bash
dotnet test
```

The integration tests start a disposable MySQL 8.4 container through Testcontainers, so **Docker must be running**. Current suite: 12 unit tests + 4 integration tests.

## Roadmap

- [x] Requirements, architecture and decision records
- [x] Solution skeleton, health checks, ProblemDetails, logging
- [x] Docker Compose stack and CI pipeline
- [ ] Authentication & authorisation
- [ ] Services, practitioners and schedules
- [ ] Availability search and concurrency-safe booking
- [ ] Booking policies, audit log, email queue
- [ ] Deployment and live demo

## License

[MIT](LICENSE) © 2026 Erika Llabres
