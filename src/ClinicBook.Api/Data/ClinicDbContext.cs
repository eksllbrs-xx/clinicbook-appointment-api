using ClinicBook.Api.Infrastructure.Notifications;
using ClinicBook.Domain.Bookings;
using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace ClinicBook.Api.Data;

public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    public DbSet<ClinicService> Services => Set<ClinicService>();

    public DbSet<Practitioner> Practitioners => Set<Practitioner>();

    public DbSet<TimeOff> TimeOff => Set<TimeOff>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        CaptureBookingEvents();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        CaptureBookingEvents();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Turns the events recorded by changed bookings into audit rows and outbox messages.
    /// They are added to this same SaveChanges, so they commit or roll back together with
    /// the booking change itself (ADR-006). A failed save leaves the context unusable for a
    /// retry, which is fine: each request uses its own context and does not retry.
    /// </summary>
    private void CaptureBookingEvents()
    {
        var changed = ChangeTracker.Entries<Booking>().Select(e => e.Entity).Where(b => b.Events.Count > 0).ToList();
        foreach (var booking in changed)
        {
            foreach (var e in booking.Events)
            {
                AuditEntries.Add(new AuditEntry(e));
                if (e.NotifiesPatient)
                {
                    OutboxMessages.Add(OutboxMessage.For(e));
                }
            }

            booking.ClearEvents();
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ClinicDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // MySQL DATETIME has no time zone. Everything is stored as UTC, so mark values
        // read back as UTC; otherwise they come back as DateTimeKind.Unspecified.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();

        // MySql.EntityFrameworkCore writes TimeOnly to a TIME column but reads it back as a
        // TimeSpan, which throws InvalidCastException. Storing it as TimeSpan avoids that (ADR-003).
        configurationBuilder.Properties<TimeOnly>().HaveConversion<TimeOnlyToTimeSpanConverter>();
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class TimeOnlyToTimeSpanConverter() : ValueConverter<TimeOnly, TimeSpan>(
        v => v.ToTimeSpan(),
        v => TimeOnly.FromTimeSpan(v));

    private sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? v.Value.ToUniversalTime() : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
