using System.ComponentModel.DataAnnotations;
using ClinicBook.Domain.Practitioners;
using ClinicBook.Domain.Users;

namespace ClinicBook.Api.Features.Practitioners;

public sealed record CreatePractitionerRequest(
    [property: Required, EmailAddress, StringLength(User.EmailMaxLength)] string Email,
    [property: Required, StringLength(User.FullNameMaxLength, MinimumLength = 2)] string FullName,
    [property: Required, StringLength(128, MinimumLength = 10)] string InitialPassword,
    [property: Required, StringLength(Practitioner.TitleMaxLength, MinimumLength = 2)] string Title,
    [property: StringLength(Practitioner.BioMaxLength)] string? Bio,
    IReadOnlyList<Guid>? ServiceIds);

public sealed record UpdatePractitionerRequest(
    [property: Required, StringLength(Practitioner.TitleMaxLength, MinimumLength = 2)] string Title,
    [property: StringLength(Practitioner.BioMaxLength)] string? Bio,
    bool IsActive = true);

public sealed record SetServicesRequest([property: Required] IReadOnlyList<Guid> ServiceIds);

public sealed record ServiceSummary(Guid Id, string Name, int DurationMinutes);

public sealed record PractitionerResponse(
    Guid Id, Guid UserId, string FullName, string Email, string Title, string? Bio, bool IsActive,
    IReadOnlyList<ServiceSummary> Services)
{
    public static PractitionerResponse From(Practitioner p) => new(
        p.Id, p.UserId, p.User.FullName, p.User.Email, p.Title, p.Bio, p.IsActive,
        [.. p.Services.OrderBy(s => s.Name).Select(s => new ServiceSummary(s.Id, s.Name, s.DurationMinutes))]);
}

/// <summary>Times are the clinic's local wall-clock time, e.g. "09:00".</summary>
public sealed record WorkingHoursItem(DayOfWeek DayOfWeek, TimeOnly Start, TimeOnly End);

public sealed record WorkingHoursRequest([property: Required, MaxLength(50)] IReadOnlyList<WorkingHoursItem> Intervals);

public sealed record WorkingHoursResponse(string TimeZone, IReadOnlyList<WorkingHoursItem> Intervals);

/// <summary>
/// Local clinic time without a UTC offset, e.g. "2027-03-01T09:00". Whole days off use 00:00 to 00:00.
/// </summary>
public sealed record TimeOffRequest(
    DateTime StartLocal,
    DateTime EndLocal,
    [property: StringLength(TimeOff.ReasonMaxLength)] string? Reason);

public sealed record TimeOffResponse(
    Guid Id, DateTime StartUtc, DateTime EndUtc, DateTime StartLocal, DateTime EndLocal, string? Reason);
