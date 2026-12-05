using ClinicBook.Domain.Catalog;
using ClinicBook.Domain.Errors;
using ClinicBook.Domain.Scheduling;
using ClinicBook.Domain.Users;

namespace ClinicBook.Domain.Practitioners;

/// <summary>
/// A staff member who sees patients. Linked one-to-one to a <see cref="Users.User"/> with the
/// Practitioner role, and owns the services they offer and their weekly working hours.
/// </summary>
public sealed class Practitioner
{
    public const int TitleMaxLength = 100;
    public const int BioMaxLength = 2000;

    private readonly List<ClinicService> _services = [];
    private readonly List<WorkingHours> _workingHours = [];

    // Required by EF Core.
    private Practitioner()
    {
    }

    public Practitioner(User user, string title, string? bio)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.Role != UserRole.Practitioner)
        {
            throw new ArgumentException("A practitioner profile requires a user with the Practitioner role.", nameof(user));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Id = Guid.CreateVersion7();
        User = user;
        UserId = user.Id;
        UpdateProfile(title, bio, isActive: true);
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public User User { get; private set; } = null!;

    public string Title { get; private set; } = string.Empty;

    public string? Bio { get; private set; }

    public bool IsActive { get; private set; }

    public IReadOnlyList<ClinicService> Services => _services;

    public IReadOnlyList<WorkingHours> WorkingHours => _workingHours;

    public void UpdateProfile(string title, string? bio, bool isActive)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        Title = title.Trim();
        Bio = string.IsNullOrWhiteSpace(bio) ? null : bio.Trim();
        IsActive = isActive;
    }

    public bool Offers(Guid serviceId) => _services.Any(s => s.Id == serviceId);

    public void SetServices(IEnumerable<ClinicService> services)
    {
        _services.Clear();
        _services.AddRange(services.DistinctBy(s => s.Id));
    }

    /// <summary>
    /// Replaces the whole weekly schedule. Every interval must be on the 15-minute grid,
    /// end after it starts, and not overlap another interval on the same day.
    /// </summary>
    public void ReplaceWorkingHours(IReadOnlyCollection<WorkingHoursInterval> intervals)
    {
        var errors = new List<string>();

        foreach (var i in intervals)
        {
            if (i.End <= i.Start)
            {
                errors.Add($"{i.DayOfWeek} {i.Start:HH\\:mm}–{i.End:HH\\:mm}: end must be after start.");
            }
            else if (!SlotGrid.IsAligned(i.Start) || !SlotGrid.IsAligned(i.End))
            {
                errors.Add($"{i.DayOfWeek} {i.Start:HH\\:mm}–{i.End:HH\\:mm}: times must be on a {SlotGrid.Minutes}-minute boundary.");
            }
        }

        foreach (var day in intervals.Where(i => i.End > i.Start).GroupBy(i => i.DayOfWeek))
        {
            var ordered = day.OrderBy(i => i.Start).ToList();
            for (var k = 1; k < ordered.Count; k++)
            {
                if (ordered[k].Start < ordered[k - 1].End)
                {
                    errors.Add($"{day.Key}: {ordered[k - 1].Start:HH\\:mm}–{ordered[k - 1].End:HH\\:mm} overlaps {ordered[k].Start:HH\\:mm}–{ordered[k].End:HH\\:mm}.");
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new DomainValidationException(new Dictionary<string, string[]> { ["workingHours"] = [.. errors] });
        }

        _workingHours.Clear();
        _workingHours.AddRange(intervals
            .OrderBy(i => i.DayOfWeek).ThenBy(i => i.Start)
            .Select(i => new WorkingHours(Id, i.DayOfWeek, i.Start, i.End)));
    }
}
