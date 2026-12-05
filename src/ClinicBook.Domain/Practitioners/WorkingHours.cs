namespace ClinicBook.Domain.Practitioners;

/// <summary>
/// One working interval in the clinic's local time, e.g. Monday 09:00–12:00.
/// A practitioner can have several per day (morning and afternoon shifts).
/// </summary>
public sealed class WorkingHours
{
    // Required by EF Core.
    private WorkingHours()
    {
    }

    internal WorkingHours(Guid practitionerId, DayOfWeek dayOfWeek, TimeOnly startLocal, TimeOnly endLocal)
    {
        Id = Guid.CreateVersion7();
        PractitionerId = practitionerId;
        DayOfWeek = dayOfWeek;
        StartLocal = startLocal;
        EndLocal = endLocal;
    }

    public Guid Id { get; private set; }

    public Guid PractitionerId { get; private set; }

    public DayOfWeek DayOfWeek { get; private set; }

    public TimeOnly StartLocal { get; private set; }

    public TimeOnly EndLocal { get; private set; }
}

/// <summary>Input for replacing a practitioner's weekly schedule.</summary>
public sealed record WorkingHoursInterval(DayOfWeek DayOfWeek, TimeOnly Start, TimeOnly End);
