using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Practitioners;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ClinicBook.Api.Data.Configurations;

internal sealed class ClinicServiceConfiguration : IEntityTypeConfiguration<ClinicService>
{
    public void Configure(EntityTypeBuilder<ClinicService> builder)
    {
        builder.ToTable("services");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever(); // ids are created by the domain (Guid v7)
        builder.Property(s => s.Name).HasMaxLength(ClinicService.NameMaxLength).IsRequired();
        builder.HasIndex(s => s.Name).IsUnique();
        builder.Property(s => s.Description).HasMaxLength(ClinicService.DescriptionMaxLength);
        builder.Property(s => s.Price).HasPrecision(10, 2);
        builder.Ignore(s => s.Duration);
    }
}

internal sealed class PractitionerConfiguration : IEntityTypeConfiguration<Practitioner>
{
    public void Configure(EntityTypeBuilder<Practitioner> builder)
    {
        builder.ToTable("practitioners");
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever(); // ids are created by the domain (Guid v7)
        builder.Property(p => p.Title).HasMaxLength(Practitioner.TitleMaxLength).IsRequired();
        builder.Property(p => p.Bio).HasMaxLength(Practitioner.BioMaxLength);

        // One practitioner profile per user account.
        builder.HasIndex(p => p.UserId).IsUnique();
        builder.HasOne(p => p.User).WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(p => p.Services)
            .WithMany()
            .UsingEntity(
                "practitioner_services",
                r => r.HasOne(typeof(ClinicService)).WithMany().HasForeignKey("ServiceId").OnDelete(DeleteBehavior.Cascade),
                l => l.HasOne(typeof(Practitioner)).WithMany().HasForeignKey("PractitionerId").OnDelete(DeleteBehavior.Cascade));

        // Replacing the weekly schedule deletes the old rows (they are owned by the practitioner).
        builder.HasMany(p => p.WorkingHours)
            .WithOne()
            .HasForeignKey(w => w.PractitionerId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(p => p.Services).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Navigation(p => p.WorkingHours).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class WorkingHoursConfiguration : IEntityTypeConfiguration<WorkingHours>
{
    public void Configure(EntityTypeBuilder<WorkingHours> builder)
    {
        builder.ToTable("working_hours");
        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).ValueGeneratedNever(); // ids are created by the domain (Guid v7)
        builder.HasIndex(w => new { w.PractitionerId, w.DayOfWeek });
    }
}

internal sealed class TimeOffConfiguration : IEntityTypeConfiguration<TimeOff>
{
    public void Configure(EntityTypeBuilder<TimeOff> builder)
    {
        builder.ToTable("time_off");
        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).ValueGeneratedNever(); // ids are created by the domain (Guid v7)
        builder.Property(t => t.Reason).HasMaxLength(TimeOff.ReasonMaxLength);
        builder.HasIndex(t => new { t.PractitionerId, t.StartUtc });
        builder.HasOne<Practitioner>().WithMany().HasForeignKey(t => t.PractitionerId).OnDelete(DeleteBehavior.Cascade);
        builder.Ignore(t => t.Range);
    }
}
