# ClinicBook — Appointment & Reservation API

![CI](https://github.com/eksllbrs-xx/clinicbook-appointment-api/actions/workflows/ci.yml/badge.svg)
![.NET](https://img.shields.io/badge/.NET-10%20LTS-512BD4?logo=dotnet&logoColor=white)
![MySQL](https://img.shields.io/badge/MySQL-8.4-4479A1?logo=mysql&logoColor=white)
![License](https://img.shields.io/badge/license-MIT-green)

A REST API for clinic appointment booking, built with **ASP.NET Core 10** and **MySQL**. Patients find free time slots and book them; staff manage services and schedules. The database itself **guarantees that a practitioner can never be double-booked**, even when two requests arrive at the same moment.

> **Project status: 🚧 in development (week 1 of 4).** The skeleton, CI, Docker setup, health checks, **authentication** and the **clinic catalog** (services, practitioners, working hours, time off) are done. Availability search and booking are next. See the [roadmap](#roadmap).

## Why this project

Small clinics often book by phone or spreadsheet, which leads to double bookings, unclear availability and no cancellation policy. The interesting engineering problem is **concurrency**. "Check whether the slot is free, then insert" is a race condition. ClinicBook solves it with a slot-occupancy table whose primary key makes overlapping bookings impossible ([ADR-002](docs/decisions.md#adr-002-prevent-double-booking-with-a-slot-occupancy-table-and-a-primary-key)).

## Features

**Done**
- JWT access tokens (15 min) + **single-use rotating refresh tokens** with reuse detection: replaying an old token revokes the whole token family
- Refresh is **race-safe**: concurrent refreshes with the same token succeed exactly once (one conditional `UPDATE`)
- Account lockout after 5 failed logins, per-IP rate limiting on `/api/auth/*`, and a single generic error message, so login can't be used to discover which emails are registered
- Roles: **Admin**, **Practitioner**, **Patient**; public sign-up only creates patients, and the first admin is seeded from configuration
- Services with durations on a 15-minute grid; practitioners (created by admins together with their sign-in account) and the services they offer
- Weekly working hours with split shifts, entered in the clinic's local time; overlapping or off-grid intervals are rejected with a clear validation error
- Time off (leave, holidays) entered in local time and stored as UTC, including correct handling of daylight-saving gaps and overlaps
- Practitioners manage their **own** schedule; admins manage everyone's

**Planned**
- Availability search that computes free slots, time-zone aware (UTC storage)
- Booking, rescheduling and cancellation with clinic policies
- Background email-confirmation queue and audit log

Design notes: [auth design (ADR-005)](docs/decisions.md#adr-005-hand-written-jwt--rotating-refresh-tokens-instead-of-aspnet-core-identity-endpoints) · [requirements](docs/requirements.md) · [architecture & ERD](docs/architecture.md) · [design decisions](docs/decisions.md)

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

## API (so far)

| Method | Path | Access | Description |
|---|---|---|---|
| POST | `/api/auth/register` | public | Create a patient account → `201` / `409` if the email is taken / `400` validation errors |
| POST | `/api/auth/login` | public | Email + password → access token + refresh token |
| POST | `/api/auth/refresh` | public | Exchange a refresh token for a new pair (single use) |
| POST | `/api/auth/logout` | signed in | Revoke a refresh token (and its family) |
| GET | `/api/auth/me` | signed in | The current user |
| GET | `/api/users?page&pageSize` | admin | Paged list of users |
| GET | `/api/services` · `/api/services/{id}` | public | Active services (`?includeInactive=true` for admins) |
| POST · PUT | `/api/services` · `/api/services/{id}` | admin | Create / update / deactivate a service |
| GET | `/api/practitioners?serviceId` · `/api/practitioners/{id}` | public | Practitioners and the services they offer |
| POST · PUT | `/api/practitioners` · `/api/practitioners/{id}` | admin | Create a practitioner + account / update profile |
| PUT | `/api/practitioners/{id}/services` | admin | Replace offered services |
| GET · PUT | `/api/practitioners/{id}/working-hours` | GET public · PUT admin or self | Weekly hours in clinic local time |
| GET · POST · DELETE | `/api/practitioners/{id}/time-off` | admin or self | Leave and days off |
| GET | `/health`, `/health/ready` | public | Liveness / readiness (checks MySQL) |

All errors use [RFC 9457 ProblemDetails](https://www.rfc-editor.org/rfc/rfc9457). Full interactive docs are at `/scalar` when running in Development. Use the **Authorize** button with the `accessToken` from login.

Example:

```bash
curl -X POST localhost:8080/api/auth/register -H "Content-Type: application/json" \
  -d '{"email":"ana@example.com","password":"a-long-passphrase","fullName":"Ana Cruz"}'
curl -X POST localhost:8080/api/auth/login -H "Content-Type: application/json" \
  -d '{"email":"ana@example.com","password":"a-long-passphrase"}'
```

## Getting started

### Option A — Docker Compose (easiest)

Requires Docker.

```bash
git clone https://github.com/eksllbrs-xx/clinicbook-appointment-api.git
cd clinicbook-appointment-api
cp .env.example .env        # then edit the passwords and the JWT signing key in .env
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
dotnet user-secrets set "Jwt:SigningKey" "$(openssl rand -base64 48)"
dotnet user-secrets set "SeedAdmin:Email" "admin@clinicbook.local"
dotnet user-secrets set "SeedAdmin:Password" "<a long admin password>"
dotnet run                  # Development applies database migrations on startup
```

### Configuration

| Setting | Environment variable | Description |
|---|---|---|
| `ConnectionStrings:ClinicDb` | `ConnectionStrings__ClinicDb` | MySQL connection string (required) |
| `Clinic:TimeZoneId` | `Clinic__TimeZoneId` | IANA time zone for working hours and time off (default `Asia/Manila`) |
| `Jwt:SigningKey` | `Jwt__SigningKey` | HMAC key, ≥ 32 bytes (required) |
| `Jwt:AccessTokenMinutes` / `Jwt:RefreshTokenDays` | `Jwt__…` | Token lifetimes (15 min / 14 days) |
| `Auth:MaxFailedLogins` / `Auth:LockoutMinutes` | `Auth__…` | Lockout policy (5 / 15 min) |
| `Auth:RateLimitPermitLimit` / `Auth:RateLimitWindowSeconds` | `Auth__…` | Auth rate limit per IP (10 / 60 s) |
| `SeedAdmin:Email` / `SeedAdmin:Password` | `SeedAdmin__…` | First admin account, created if missing |
| `Database:MigrateOnStartup` | `Database__MigrateOnStartup` | Apply EF migrations at startup (on in Development) |
| `Serilog:MinimumLevel:Default` | `Serilog__MinimumLevel__Default` | Log level (default `Information`) |

The app refuses to start if the signing key is missing or shorter than 32 bytes.

Secrets are never committed. Use `.env` (git-ignored) for Docker, and user-secrets or environment variables otherwise.

## Running the tests

```bash
dotnet test
```

The integration tests start a disposable MySQL 8.4 container through Testcontainers, so **Docker must be running**. Current suite: **77 tests** (38 unit + 39 integration). Highlights:
- **unit tests:** lockout rules, time-range overlap logic, working-hours validation (overlaps, split shifts, the 15-minute grid) and time-zone conversion, including daylight-saving gaps and repeated hours
- **integration tests:** validation errors, the generic login error, lockout and unlock (using a fake clock), refresh rotation, reuse detection, **a 5-way concurrent refresh race**, forged-token rejection, role-based access, rate limiting, local-time to UTC storage of time off, and "practitioners can only edit their own schedule"

Each test app gets its own fresh MySQL database, so tests never share data.

## Roadmap

- [x] Requirements, architecture and decision records
- [x] Solution skeleton, health checks, ProblemDetails, logging
- [x] Docker Compose stack and CI pipeline
- [x] Authentication & authorisation
- [x] Services, practitioners and schedules
- [ ] Availability search and concurrency-safe booking
- [ ] Booking policies, audit log, email queue
- [ ] Deployment and live demo

## License

[MIT](LICENSE) © 2026 Erika Llabres
