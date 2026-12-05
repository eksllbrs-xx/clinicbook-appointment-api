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
