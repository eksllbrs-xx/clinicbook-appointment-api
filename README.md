# ClinicBook — Appointment & Reservation API

![CI](https://github.com/eksllbrs-xx/clinicbook-appointment-api/actions/workflows/ci.yml/badge.svg)
![.NET](https://img.shields.io/badge/.NET-10%20LTS-512BD4?logo=dotnet&logoColor=white)
![MySQL](https://img.shields.io/badge/MySQL-8.4-4479A1?logo=mysql&logoColor=white)
![License](https://img.shields.io/badge/license-MIT-green)

A REST API for clinic appointment booking, built with **ASP.NET Core 10** and **MySQL**. Patients find free time slots and book them; staff manage services and schedules. The database itself **guarantees that a practitioner can never be double-booked**, even when two requests arrive at the same moment.

> **Project status: ✅ complete.** All planned API features are done: authentication, the clinic catalog, availability search, concurrency-safe booking, rescheduling, a cancellation window, an audit trail and queued email notifications. It runs locally with Docker Compose; it is not deployed to a public host. See the [roadmap](#roadmap).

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
- **Availability search:** free start times every 15 minutes, computed from working hours, time off, existing bookings, a minimum lead time and a booking horizon, shown in both local time and UTC
- **Booking that cannot double-book:** proven by tests that race 10 simultaneous requests. Exactly one wins, and an experiment shows the database key, not the pre-check, is what guarantees it ([ADR-002](docs/decisions.md#adr-002-prevent-double-booking-with-a-slot-occupancy-table-and-a-primary-key))
- Bookings are visible only to the patient, their practitioner and admins; cancelling frees the time immediately
- **Rescheduling** to any free time, including a time that overlaps the booking's current one. The move is protected by the same database key, tested by racing one reschedule against nine new bookings
- **Cancellation window:** patients can cancel or reschedule online until 24 hours before the appointment; practitioners and admins can always do so
- Practitioners mark appointments **Completed** or **No-show** once they have started
- **Simultaneous changes to one booking** (10 cancels at once, for example) queue on a row lock: one succeeds and the others get a clear `400` or `409`, never a server error ([ADR-007](docs/decisions.md#adr-007-lock-the-booking-row-before-changing-it))
- **Audit trail** (`/api/bookings/{id}/history`): every change, who made it and when
- **Email notifications through a transactional outbox:** the email is queued in the same database transaction as the change, then a background worker sends it with retries and exponential backoff ([ADR-006](docs/decisions.md#adr-006-audit-log-and-emails-through-a-transactional-outbox)). In this version emails are written to the log, not really sent
- Optimistic concurrency: two simultaneous changes to the same booking cannot both succeed

Design notes: [outbox (ADR-006)](docs/decisions.md#adr-006-audit-log-and-emails-through-a-transactional-outbox) · [auth design (ADR-005)](docs/decisions.md#adr-005-hand-written-jwt--rotating-refresh-tokens-instead-of-aspnet-core-identity-endpoints) · [requirements](docs/requirements.md) · [architecture & ERD](docs/architecture.md) · [design decisions](docs/decisions.md)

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

## API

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
| GET | `/api/availability?serviceId&date[&practitionerId]` | public | Free start times for a local date, per practitioner |
| POST | `/api/bookings` | patient | Book a slot from availability → `201`, or `409` if it was taken meanwhile |
| GET | `/api/bookings?from&to&status&practitionerId&page` | signed in | Own bookings (patient), own schedule (practitioner), all (admin) |
| GET | `/api/bookings/{id}` | owner, practitioner, admin | One booking (`404` for anyone else) |
| POST | `/api/bookings/{id}/cancel` | owner, practitioner, admin | Cancel and free the time (patients: until 24 h before) |
| POST | `/api/bookings/{id}/reschedule` | owner, practitioner, admin | Move to another free start time (patients: until 24 h before) |
| POST | `/api/bookings/{id}/complete` · `/no-show` | practitioner, admin | Close out an appointment once it has started |
| GET | `/api/bookings/{id}/history` | owner, practitioner, admin | Audit trail of the booking |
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
| `Booking:LeadTimeMinutes` / `Booking:HorizonDays` | `Booking__…` | Earliest and latest bookable start (60 min / 60 days ahead) |
| `Booking:CancellationWindowHours` | `Booking__CancellationWindowHours` | Patients can cancel or reschedule until this many hours before the start (24) |
| `Notifications:Enabled` | `Notifications__Enabled` | Run the email outbox worker (on) |
| `Notifications:PollIntervalSeconds` / `BatchSize` | `Notifications__…` | How often the worker looks for emails, and how many it takes at once (5 s / 20) |
| `Notifications:MaxAttempts` / `RetryBaseDelaySeconds` | `Notifications__…` | Retry policy: attempts before giving up, first retry delay, doubling each time (5 / 30 s) |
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

The integration tests start a disposable MySQL 8.4 container through Testcontainers, so **Docker must be running**. Current suite: **124 tests** (60 unit + 64 integration). Highlights:
- **unit tests:** the slot calculator (split shifts, lead time, horizon, back-to-back bookings, daylight-saving gaps), how bookings map to 15-minute slot keys, rescheduling, the cancellation window and status rules, lockout rules, working-hours validation and time-zone conversion
- **integration tests:** **booking races with 10 simultaneous requests** (same slot, overlapping slots, and a reschedule racing new bookings), 10 simultaneous cancels of one booking, email retries with backoff using a fake clock, a 5-way concurrent token refresh, refresh-token reuse detection, lockout using a fake clock, role and ownership rules, and local-time to UTC storage

Each test app gets its own fresh MySQL database, so tests never share data.

## Roadmap

- [x] Requirements, architecture and decision records
- [x] Solution skeleton, health checks, ProblemDetails, logging
- [x] Docker Compose stack and CI pipeline
- [x] Authentication & authorisation
- [x] Services, practitioners and schedules
- [x] Availability search and concurrency-safe booking
- [x] Rescheduling, cancellation window, complete / no-show, audit log, email outbox

Not built: deployment to a public host and a live demo. Everything runs locally with one `docker compose up`.

## License

[MIT](LICENSE) © 2026 Erika Llabres
