# ClinicBook — Architecture

## 1. System overview

```mermaid
flowchart LR
    Client[API client / future React app] -->|HTTPS + JWT| Api
    subgraph Api[ClinicBook.Api · ASP.NET Core 10]
        EP[Endpoints<br/>auth · services · schedules · availability · bookings]
        MW[Middleware<br/>ProblemDetails · rate limiting · auth]
        BG[Background worker<br/>email queue]
        DATA[EF Core DbContext]
    end
    EP --> DOM[ClinicBook.Domain<br/>entities · slot calculator · booking rules]
    EP --> DATA
    BG --> SINK[(Email sink<br/>log in v1)]
    DATA --> DB[(MySQL 8.4)]
```

## 2. Project structure

Two production projects. That is enough to keep business rules testable without the ceremony of a four-layer "clean architecture" for an app this size (see [decisions.md](decisions.md), ADR-001).

```
ClinicBook.slnx
src/
  ClinicBook.Domain/            # pure C#, no framework dependencies
    Entities/                   # User, Practitioner, Service, Booking, ...
    Catalog/  Practitioners/    # services, practitioners, working hours, time off
    Bookings/                   # Booking + BookingSlot (one row per 15-minute block)
    Scheduling/                 # TimeRange, SlotGrid, ClinicTimeZone, SlotCalculator
    Errors/                     # DomainException + error codes
  ClinicBook.Api/
    Program.cs                  # composition root
    Features/                   # one folder per feature (vertical slices)
      Auth/  Users/  Services/  Practitioners/  Availability/  Bookings/
    Data/                       # ClinicDbContext, EF configurations, migrations, seeding
    Infrastructure/             # JWT, password hashing, email queue, error handling
tests/
  ClinicBook.UnitTests/         # domain rules (fast, no I/O)
  ClinicBook.IntegrationTests/  # full HTTP pipeline + real MySQL via Testcontainers
docs/
```

## 3. Database design

```mermaid
erDiagram
    USERS ||--o{ REFRESH_TOKENS : has
    USERS ||--o| PRACTITIONERS : "is (optional)"
    PRACTITIONERS ||--o{ PRACTITIONER_SERVICES : offers
    SERVICES ||--o{ PRACTITIONER_SERVICES : "offered by"
    PRACTITIONERS ||--o{ WORKING_HOURS : works
    PRACTITIONERS ||--o{ TIME_OFF : "is away"
    PRACTITIONERS ||--o{ BOOKINGS : attends
    USERS ||--o{ BOOKINGS : "books (patient)"
    SERVICES ||--o{ BOOKINGS : for
    BOOKINGS ||--o{ BOOKING_SLOTS : occupies
    BOOKINGS ||--o{ BOOKING_AUDIT : "changes recorded"

    USERS { guid Id PK; string Email UK; string PasswordHash; string FullName; string Role; int FailedLogins; datetime LockoutEndUtc }
    REFRESH_TOKENS { guid Id PK; guid UserId FK; string TokenHash UK; guid FamilyId; datetime ExpiresUtc; datetime UsedUtc; datetime RevokedUtc }
    PRACTITIONERS { guid Id PK; guid UserId FK,UK; string Title; string Bio; bool IsActive }
    SERVICES { guid Id PK; string Name UK; string Description; int DurationMinutes; decimal Price; bool IsActive }
    PRACTITIONER_SERVICES { guid PractitionerId PK,FK; guid ServiceId PK,FK }
    WORKING_HOURS { guid Id PK; guid PractitionerId FK; int DayOfWeek; time StartLocal; time EndLocal }
    TIME_OFF { guid Id PK; guid PractitionerId FK; datetime StartUtc; datetime EndUtc; string Reason }
    BOOKINGS { guid Id PK; guid PractitionerId FK; guid PatientId FK; guid ServiceId FK; datetime StartUtc; datetime EndUtc; string Status; string Notes; int Version }
    BOOKING_SLOTS { guid PractitionerId PK; datetime SlotStartUtc PK; guid BookingId FK }
    BOOKING_AUDIT { long Id PK; guid BookingId FK; guid ActorUserId; string Action; datetime AtUtc; datetime StartUtc; datetime PreviousStartUtc; string Reason }
    OUTBOX_MESSAGES { long Id PK; string Type; json Payload; datetime CreatedUtc; datetime NextAttemptUtc; int Attempts; datetime SentUtc; datetime FailedUtc; string LastError }
```

**Key constraints and indexes**
- `BOOKING_SLOTS (PractitionerId, SlotStartUtc)` is the **primary key**. Every active booking inserts one row per 15-minute block it covers, so two overlapping bookings would need the same key, and MySQL rejects the second one even when both requests arrive at the same moment. See ADR-002.
- `BOOKINGS (PractitionerId, StartUtc)` and `(PatientId, StartUtc)` indexes for schedule and "my bookings" queries.
- `USERS.Email` unique; `REFRESH_TOKENS.TokenHash` unique.
- Cancelling a booking deletes its slot rows (in the same transaction), which frees the time. Rescheduling keeps the blocks shared by the old and new time, deletes the rest and inserts the new ones, so a move onto someone else's time hits the same primary key.
- `BOOKINGS.Version` is an optimistic-concurrency token: every change increments it, and an update whose `Version` no longer matches is rejected with `409`.
- `BOOKING_AUDIT` and `OUTBOX_MESSAGES` rows are written in the same transaction as the booking change they describe (ADR-006). `OUTBOX_MESSAGES (SentUtc, FailedUtc, NextAttemptUtc)` is indexed for the worker's "what is due?" query.

## 4. API sketch (v1)

| Method | Path | Role | Purpose |
|---|---|---|---|
| POST | `/api/auth/register` | public | Patient sign-up |
| POST | `/api/auth/login` | public | Get access + refresh token |
| POST | `/api/auth/refresh` | public | Rotate refresh token |
| POST | `/api/auth/logout` | any | Revoke refresh token |
| GET | `/api/auth/me` | any | Current user |
| GET/POST/PUT | `/api/services` | GET public, write admin | Service catalogue |
| GET/POST/PUT | `/api/practitioners` | GET public, write admin | Practitioners + their services |
| GET/PUT | `/api/practitioners/{id}/working-hours` | GET public, PUT admin / self | Weekly hours |
| GET/POST/DELETE | `/api/practitioners/{id}/time-off` | admin / self | Leave and days off |
| GET | `/api/availability?serviceId&date&practitionerId?` | public | Free start times |
| POST | `/api/bookings` | patient | Book (409 on conflict) |
| GET | `/api/bookings` | any (scoped) | List with filters + paging |
| GET | `/api/bookings/{id}` | owner / practitioner / admin | Details |
| POST | `/api/bookings/{id}/reschedule` | owner / practitioner / admin | Move to a new time (patients: outside the cancellation window) |
| POST | `/api/bookings/{id}/cancel` | owner / practitioner / admin | Cancel (patients: outside the cancellation window) |
| POST | `/api/bookings/{id}/complete` · `/no-show` | practitioner / admin | Close out, once the appointment has started |
| GET | `/api/bookings/{id}/history` | owner / practitioner / admin | Audit trail |
| GET | `/health` · `/health/ready` | public | Liveness / readiness |

## 5. Booking changes, audit and email

```mermaid
sequenceDiagram
    participant C as Client
    participant E as Endpoint
    participant B as Booking (domain)
    participant DB as MySQL
    participant W as OutboxProcessor
    participant S as INotificationSender
    C->>E: POST /api/bookings/{id}/reschedule
    E->>B: Reschedule(newTime, now, actor, window)
    B-->>B: check rules, move slots, record event
    E->>DB: SaveChanges: booking + slots + audit row + outbox row (one transaction)
    E-->>C: 200 OK
    loop every 5 s
        W->>DB: due outbox messages
        W->>S: send email
        W->>DB: mark sent, or schedule a retry
    end
```

## 6. Development plan

| Week | Milestone | Done when |
|---|---|---|
| 1 | **Skeleton** | Solution builds, health checks work, MySQL in Docker Compose, CI green, one integration test against real MySQL |
| 1 | **Auth** | Register/login/refresh/logout/me, lockout, rate limit, role policies, unit + integration tests |
| 2 | **Catalogue & schedules** | Services, practitioners, working hours, exceptions, admin seeding |
| 2–3 | **Availability & booking** | SlotCalculator unit-tested (DST included), booking with slot-row locking, concurrency test proving no double booking |
| 3 | **Policies & lifecycle** | Lead time, horizon, cancel window, reschedule, complete/no-show, audit log, email queue worker |
| 3 | **Hardening** | ProblemDetails everywhere, logging review, indexes, coverage report |
| 4 | **Docs & deploy** | README with screenshots and API table, deployed container + managed MySQL, live docs link |
| 4 | **Review** | Recruiter-style review and improvement list |
