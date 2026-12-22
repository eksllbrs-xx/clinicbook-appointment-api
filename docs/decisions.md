# Architecture Decision Records

Short records of the important choices and the reasons for them.

## ADR-001: Two projects (Domain + Api) instead of four-layer clean architecture

**Context.** Clean architecture templates usually split Domain / Application / Infrastructure / Api. For a single-database CRUD-plus-rules API, the extra layers mostly add interfaces and mapping code.

**Decision.** `ClinicBook.Domain` holds entities and pure business rules (slot calculation, booking policies), with no framework references. Everything else lives in `ClinicBook.Api`, organised by feature folders.

**Consequences.** Business rules stay unit-testable in isolation, and endpoint code stays easy to follow. If the app grows (a second front end, message consumers), an Application project can be extracted later.

## ADR-002: Prevent double booking with a slot-occupancy table and a primary key

**Context.** MySQL has no exclusion constraint for overlapping time ranges (unlike PostgreSQL). Checking "is there an overlapping booking?" and then inserting is a classic race condition: two requests can both pass the check before either inserts.

**Options considered.**
1. *Check then insert* → unsafe under concurrency.
2. *Lock the practitioner row (`SELECT … FOR UPDATE`) then check* → safe, but serialises all bookings for a practitioner, and correctness depends on every code path remembering to lock.
3. *Slot-occupancy table* → every booking inserts one row per 15-minute block into `booking_slots` with primary key `(practitioner_id, slot_start_utc)`.

**Decision.** Option 3. The database itself guarantees that no two active bookings share a block. A duplicate-key error becomes `409 Conflict`.

**Consequences.** Service durations must be multiples of the granularity (15 min). Cancelling deletes the slot rows in the same transaction. The API still runs a friendly pre-check, using the same `SlotCalculator` as the availability search, so ordinary conflicts get a clear 409. The primary key is the guarantee when requests race.

**Verified.** Two integration tests fire 10 simultaneous booking requests: one for the same slot, and one for overlapping slots with different start times (09:00 and 09:30 for a 45-minute service). Exactly one succeeds each time. Two experiments show which mechanism does the work:

| Experiment | Successful bookings out of 10 racing requests |
|---|---|
| Normal code | **1** |
| Pre-check disabled, database key only | **1**, so the key alone is sufficient |
| Slot rows disabled, pre-check only | **9**, so check-then-insert is a real race condition |

Rescheduling uses the same guarantee: the slot rows a move newly claims are inserted under the same primary key. A test races one reschedule against nine new bookings for the same time, and exactly one request wins.

## ADR-003: Oracle's MySql.EntityFrameworkCore provider

**Context.** Pomelo is the most popular community MySQL provider, but its latest release targets EF Core 9, not EF Core 10.

**Decision.** Use the official `MySql.EntityFrameworkCore` 10.x provider on .NET 10 LTS.

**Consequences.** Some community examples assume Pomelo-specific APIs (`UseMySql(..., ServerVersion.AutoDetect(...))`). This project uses `UseMySQL(connectionString)`. Revisit if Pomelo ships an EF Core 10 release.

**Provider quirks found by the integration tests** (both are handled in `ClinicDbContext` / the EF configurations):
- `TimeOnly` is written to a `TIME` column but read back as `TimeSpan`, which throws `InvalidCastException`. Fix: a value converter stores `TimeOnly` as `TimeSpan`.
- `DATETIME` values come back with `DateTimeKind.Unspecified`. Fix: a converter marks them as UTC on read.

Separately from the provider, every entity id is created by the domain (`Guid.CreateVersion7()`) and configured with `ValueGeneratedNever()`. Otherwise EF treats a new child row that already has an id, such as a working-hours interval, as an existing row and issues an `UPDATE` instead of an `INSERT`.

## ADR-004: Times in UTC, clinic time zone in configuration

**Decision.** Store every instant as UTC (`DATETIME(6)`). Store weekly working hours as local wall-clock times plus the clinic's IANA time zone id (e.g. `Asia/Manila`), and convert per date when computing availability, so DST transitions in other zones are handled correctly.

## ADR-005: Hand-written JWT + rotating refresh tokens instead of ASP.NET Core Identity endpoints

**Context.** ASP.NET Core Identity's built-in API endpoints issue opaque tokens and bring many tables and features this API does not need. Writing the token flow by hand, with the framework's own building blocks, shows the security reasoning explicitly.

**Decision.**
- **Passwords** are hashed with ASP.NET Core's `PasswordHasher<T>` (PBKDF2 with a salt; transparently re-hashed when the algorithm is upgraded). Rule: 10–128 characters, no forced character classes (NIST SP 800-63B).
- **Access tokens** are JWTs signed with HMAC-SHA256 and valid for 15 minutes. They carry `sub`, `email`, `name` and `role`.
- **Refresh tokens** are 256-bit random values valid for 14 days. Only their SHA-256 hash is stored, and each one is **single-use**. Every login starts a token *family*, and presenting an already-used token revokes the whole family, which protects against a stolen token being replayed.
- **Concurrency:** a refresh token is claimed with one conditional `UPDATE … WHERE UsedUtc IS NULL`, so if two requests race with the same token, exactly one wins. The other is treated as reuse.
- **Brute force:** 5 failed logins lock the account for 15 minutes, and `/api/auth/*` is rate-limited per IP (10 requests/minute by default).
- **No user enumeration on login:** an unknown email, a wrong password and a locked account all return the same 401 message. Registration does reveal that an email is taken (409). That is an accepted trade-off, because it helps genuine users and is rate-limited.
- **Admins** are never created by public sign-up. The first admin is seeded from configuration (`SeedAdmin:*`), supplied as environment variables or secrets.

**Consequences.** Access tokens can't be revoked before they expire (15 minutes at most), which is the usual JWT trade-off. Refresh-token revocation covers logout and theft.

## ADR-006: Audit log and emails through a transactional outbox

**Context.** Patients get an email when a booking is created, moved or cancelled, and every change must be traceable (who, what, when). Sending the email inside the request is fragile. If the mail provider is slow or down, the request fails or hangs. If the email is sent and the database save then fails, the patient is told about a booking that doesn't exist.

**Decision.**
- The `Booking` entity records an event for every change (`Created`, `Rescheduled`, `Cancelled`, `Completed`, `NoShow`), with the actor and the time.
- `ClinicDbContext.SaveChanges` turns those events into a `booking_audit` row and, for changes the patient must hear about, an `outbox_messages` row. Both are part of **the same transaction** as the booking change, so they commit or roll back together.
- `OutboxProcessor`, a background service, polls every 5 seconds for due messages, composes the email and hands it to `INotificationSender`. A failure schedules a retry with exponential backoff (30 s, 60 s, 120 s, …, at most 1 hour). After 5 failed attempts the message is marked failed and left for a person to inspect.
- v1 ships a `LoggingNotificationSender` that writes the email to the log with the address masked. A real provider only needs another `INotificationSender`.
- Each booking has a `Version` concurrency token, so two simultaneous changes to the same booking can't both succeed or both write audit rows. Since ADR-007, changes also lock the booking row first, so they queue instead of deadlocking.

**Consequences.**
- Delivery is **at least once**: if the process stops after sending but before recording success, that email is sent again.
- The worker is designed for **one API instance**. Two instances could pick up the same message. Scaling out would need a claim step, such as `SELECT … FOR UPDATE SKIP LOCKED` (MySQL 8) or a conditional "locked until" update.
- Email text is composed when it is sent. Times come from the event, so a reschedule email always shows the old and new times correctly. Names come from the database at send time.

**Verified.**
- Integration tests cover: one email per change and none sent twice; a failing sender retried after 30 s and 60 s and given up after the configured attempts; recovery after a single failure; and no audit row or email for requests rejected with 409.
- With the `Version` token removed, the 10-simultaneous-cancels test fails: 5 of the 9 losing requests end in a 500 error instead of a clean 409.
- Removing the "ignore the booking being moved" rule from the availability pre-check makes the 15-minute reschedule test fail.

## ADR-007: Lock the booking row before changing it

**Context.** On 22 Dec 2026 a CI run failed in the 10-simultaneous-cancels test: most losing requests got a `500`, and the log showed MySQL errors "Deadlock found when trying to get lock". Run locally, the test then failed in 3 of 3 runs. A change to a booking updates the `bookings` row (status and `Version`) and, in the same transaction, inserts `booking_audit` rows that reference it by foreign key. Most likely, as in OrderFlow's identical case, each request first takes a shared lock on the booking row through the foreign-key check and then needs an exclusive lock on the same row, so two requests wait for each other and MySQL fails one of them. The `Version` token (ADR-006) kept the data correct, but a deadlock is not a concurrency conflict, so it surfaced as a `500` instead of a `409`. The test had passed in the earlier CI runs, so the timing that triggers it is not reached on every run.

**Decision.** Cancel, reschedule, complete and no-show run in an explicit transaction that starts with `SELECT … FOR UPDATE` on the booking row, after the visibility check and before the booking is read. Simultaneous changes to one booking now queue on that lock. Each one reads the booking after the previous change has committed, so it sees the new status and the domain rules answer `400` (for example, "already cancelled"). The `Version` token stays as a second guard.

**Consequences.** Changes to the same booking run one after another; changes to different bookings don't block each other. A reschedule holds the lock while it runs the availability pre-check, which is a few short queries. Creating a booking is unchanged: it has no existing row to lock, and the slot primary key (ADR-002) still decides races between new bookings.

**Verified.** The 10-simultaneous-cancels test failed in 3 of 3 local runs before the change and passed in 3 of 3 after it; the full suite (124 tests, including the booking, reschedule and cancel races) then passed in 3 of 3 runs.
