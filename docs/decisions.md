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

**Consequences.** Service durations must be multiples of the granularity (15 min, configurable). Cancelling deletes the slot rows in the same transaction. A dedicated integration test fires many parallel booking requests for the same slot and asserts exactly one succeeds.

## ADR-003: Oracle's MySql.EntityFrameworkCore provider

**Context.** Pomelo is the most popular community MySQL provider, but its latest release targets EF Core 9, not EF Core 10.

**Decision.** Use the official `MySql.EntityFrameworkCore` 10.x provider on .NET 10 LTS.

**Consequences.** Some community examples assume Pomelo-specific APIs (`UseMySql(..., ServerVersion.AutoDetect(...))`). This project uses `UseMySQL(connectionString)`. Revisit if Pomelo ships an EF Core 10 release.

## ADR-004: Times in UTC, clinic time zone in configuration

**Decision.** Store every instant as UTC (`DATETIME(6)`). Store weekly working hours as local wall-clock times plus the clinic's IANA time zone id (e.g. `Asia/Manila`), and convert per date when computing availability, so DST transitions in other zones are handled correctly.
