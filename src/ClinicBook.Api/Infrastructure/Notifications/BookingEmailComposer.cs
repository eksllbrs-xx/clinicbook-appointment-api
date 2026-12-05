using System.Globalization;
using ClinicBook.Api.Data;
using ClinicBook.Domain.Bookings;
using ClinicBook.Domain.Scheduling;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.Api.Infrastructure.Notifications;

/// <summary>Turns a booking event from the outbox into the email the patient receives.</summary>
public sealed class BookingEmailComposer(ClinicDbContext db, ClinicTimeZone zone)
{
    public async Task<EmailMessage> ComposeAsync(BookingEvent e, CancellationToken ct)
    {
        var info = await (
            from b in db.Bookings.AsNoTracking()
            where b.Id == e.BookingId
            join patient in db.Users on b.PatientId equals patient.Id
            join s in db.Services on b.ServiceId equals s.Id
            join p in db.Practitioners on b.PractitionerId equals p.Id
            join pu in db.Users on p.UserId equals pu.Id
            select new { patient.Email, PatientName = patient.FullName, ServiceName = s.Name, PractitionerName = pu.FullName })
            .SingleOrDefaultAsync(ct)
            ?? throw new InvalidOperationException($"Booking {e.BookingId} not found.");

        var when = Format(e.StartUtc);
        var (subject, body) = e.Action switch
        {
            BookingAction.Created => (
                $"Booking confirmed: {info.ServiceName} on {when}",
                $"Your appointment for {info.ServiceName} with {info.PractitionerName} on {when} is confirmed."),
            BookingAction.Rescheduled => (
                $"Booking moved: {info.ServiceName} now on {when}",
                $"Your appointment for {info.ServiceName} with {info.PractitionerName} has moved " +
                $"from {Format(e.PreviousStartUtc ?? e.StartUtc)} to {when}."),
            BookingAction.Cancelled => (
                $"Booking cancelled: {info.ServiceName} on {when}",
                $"Your appointment for {info.ServiceName} with {info.PractitionerName} on {when} has been cancelled." +
                (e.Reason is null ? string.Empty : $" Reason: {e.Reason}")),
            _ => throw new InvalidOperationException($"No email is defined for {e.Action}."),
        };

        return new EmailMessage(info.Email, subject, $"Hello {info.PatientName},\n\n{body}\n\nClinicBook");
    }

    private string Format(DateTime utc) =>
        zone.ToLocal(utc).ToString("dddd d MMMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture) + $" ({zone.Id})";
}
