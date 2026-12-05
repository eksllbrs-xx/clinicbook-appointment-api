# ClinicBook — Requirements

*Status: v1 planning · Last updated 2026-12-05*

## 1. Problem statement

Small clinics (dental, physiotherapy, general practice) often take appointments by phone, chat or a shared spreadsheet. This causes:

- **Double bookings**, when two receptionists or two online customers grab the same slot at the same moment
- **No live view of staff availability**: working hours, leave and holidays live in people's heads
- **Missed appointments and disputes** because there is no confirmation, history or cancellation policy

ClinicBook is a REST API that lets patients find free slots and book them, lets staff manage their schedules, and **guarantees at the database level that a practitioner can never be double-booked**, even under concurrent requests.

## 2. Objectives

1. Provide secure, role-based access for administrators, practitioners and patients.
2. Compute bookable time slots from working hours, exceptions and existing bookings.
3. Make it impossible to create overlapping bookings for the same practitioner.
4. Handle time zones correctly (store UTC, present in the clinic's local time).
5. Enforce clinic policies (booking lead time, cancellation window).
6. Be production-shaped: tested, containerised, CI-checked, documented and deployed.

## 3. Target users

| Role | Who | Main goals |
|---|---|---|
| **Admin** | Clinic manager / receptionist | Manage services, practitioners, schedules; see and manage all bookings |
| **Practitioner** | Doctor, dentist, therapist | See own schedule, add leave/exceptions, mark bookings completed / no-show |
| **Patient** | Member of the public | Register, find free slots, book, reschedule and cancel own appointments |

## 4. Functional requirements

### Authentication & accounts
- FR-1 Patients can register with email + password. The first admin is created from configuration (seed), not via public registration.
- FR-2 Users log in and receive a short-lived JWT access token and a refresh token.
- FR-3 Refresh tokens are single-use (rotation). Reusing an already-used refresh token revokes that whole token family.
- FR-4 Users can log out (revoke their refresh token).
- FR-5 Accounts lock for a period after repeated failed logins.
- FR-6 Admins can create practitioner accounts.

### Clinic catalogue
- FR-7 Admins manage **services** (name, duration in minutes, price, active flag). Durations are multiples of the slot granularity (15 min).
- FR-8 Admins assign which practitioners can perform which services.

### Schedules
- FR-9 Each practitioner has **weekly working hours** (one or more intervals per weekday, in clinic local time).
- FR-10 Practitioners/admins add **time off**: full or partial days off (leave, holidays).

### Availability & booking
- FR-11 `GET /availability?serviceId&date[&practitionerId]` returns free start times for that day, in clinic local time and UTC.
- FR-12 Patients book a slot for a service with a practitioner. The booking is rejected with **409 Conflict** if any part of it is already taken.
- FR-13 Bookings must start at least *N* hours in the future (configurable lead time) and within *M* days (booking horizon).
- FR-14 Patients can cancel or reschedule up to *X* hours before the start (cancellation window, default 24 h); practitioners and admins can always cancel or reschedule.
- FR-15 Practitioners/admins can mark bookings **Completed** or **NoShow** after their start time.
- FR-16 Patients see only their own bookings; practitioners see their own schedule; admins see everything (with filters and paging).

### Notifications & audit
- FR-17 Creating, rescheduling or cancelling a booking queues a confirmation email, sent by a background worker. In v1 the "email" goes to a log/dev sink: no real SMTP credentials.
- FR-18 Booking state changes are written to an audit log (who, what, when).

## 5. Non-functional requirements

| ID | Area | Requirement |
|---|---|---|
| NFR-1 | Correctness | No overlapping active bookings per practitioner, enforced by a DB unique constraint and proven by a concurrency test |
| NFR-2 | Security | Passwords hashed (ASP.NET Core Identity `PasswordHasher`, PBKDF2); refresh tokens stored only as hashes; rate limiting on auth endpoints; role-based authorisation; no secrets in the repo |
| NFR-3 | Time | All instants stored as UTC; clinic time zone (IANA id) configurable; DST transitions handled |
| NFR-4 | API quality | RFC 9457 ProblemDetails for all errors; consistent validation messages; OpenAPI document + interactive docs |
| NFR-5 | Testing | Unit tests for domain rules; integration tests against a real MySQL (Testcontainers); CI runs everything on every push |
| NFR-6 | Operability | Structured logging (Serilog); `/health` liveness and `/health/ready` readiness (DB check); config via environment variables |
| NFR-7 | Performance | Availability query for one day < 200 ms on a small dataset; proper indexes on booking lookups |
| NFR-8 | Portability | Runs with one `docker compose up`; deployable as a single container + managed MySQL |

## 6. Technology stack

| Concern | Choice | Why |
|---|---|---|
| Runtime | **.NET 10 (LTS)**, ASP.NET Core minimal APIs | Current long-term-support release; minimal APIs keep endpoints small and explicit |
| Database | **MySQL 8.4 LTS** | Listed on my CV; widely used and cheap to host |
| ORM | EF Core 10 + **MySql.EntityFrameworkCore** (Oracle's official provider) | The popular Pomelo provider has no EF Core 10 release yet |
| Auth | JWT bearer + custom refresh-token rotation; `PasswordHasher<T>` | Shows I understand token auth instead of hiding it behind a full Identity UI |
| Validation | .NET 10 built-in minimal-API validation (DataAnnotations) + domain rules | No extra dependency for simple input checks; business rules live in the domain |
| API docs | Built-in OpenAPI 3.1 + **Scalar** UI | Swashbuckle is no longer in the .NET templates |
| Logging | Serilog | Structured logs, industry standard |
| Tests | xUnit v3, WebApplicationFactory, **Testcontainers for MySQL** | Real database in tests, which catches what in-memory providers miss |
| DevOps | Docker, Docker Compose, GitHub Actions | Reproducible run and CI |

## 7. Out of scope for v1

Payments, SMS, multiple clinics/tenants, recurring bookings, a frontend (planned separately as the React dashboard project), real email delivery.
