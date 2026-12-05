using ClinicBook.Domain.Bookings;
using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ClinicBook.Api.Data.Configurations;

internal sealed class BookingConfiguration : IEntityTypeConfiguration<Booking>
{
    public void Configure(EntityTypeBuilder<Booking> builder)
    {
        builder.ToTable("bookings");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();

        // Status doubles as a concurrency token: two simultaneous cancels cannot both succeed.
        builder.Property(b => b.Status).HasConversion<string>().HasMaxLength(20).IsConcurrencyToken();
        builder.Property(b => b.Notes).HasMaxLength(Booking.NotesMaxLength);
        builder.Property(b => b.CancellationReason).HasMaxLength(Booking.CancellationReasonMaxLength);

        builder.HasOne<Practitioner>().WithMany().HasForeignKey(b => b.PractitionerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<User>().WithMany().HasForeignKey(b => b.PatientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ClinicService>().WithMany().HasForeignKey(b => b.ServiceId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(b => new { b.PractitionerId, b.StartUtc });
        builder.HasIndex(b => new { b.PatientId, b.StartUtc });

        // Cancelling clears the slots; EF deletes the rows in the same SaveChanges transaction.
        builder.HasMany(b => b.Slots).WithOne().HasForeignKey(s => s.BookingId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(b => b.Slots).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(b => b.Time);
        builder.Ignore(b => b.IsActive);
    }
}

internal sealed class BookingSlotConfiguration : IEntityTypeConfiguration<BookingSlot>
{
    public void Configure(EntityTypeBuilder<BookingSlot> builder)
    {
        builder.ToTable("booking_slots");

        // THE double-booking guard (ADR-002): one row per practitioner per 15-minute block.
        builder.HasKey(s => new { s.PractitionerId, s.SlotStartUtc });
        builder.Property(s => s.PractitionerId).ValueGeneratedNever();
        builder.Property(s => s.SlotStartUtc).ValueGeneratedNever();
        builder.HasIndex(s => s.BookingId);
    }
}
