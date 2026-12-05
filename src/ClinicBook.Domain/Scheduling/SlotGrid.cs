namespace ClinicBook.Domain.Scheduling;

/// <summary>
/// Every appointment, shift and day off is aligned to this grid. A fixed grid is what lets
/// the database prevent double booking with a simple primary key (see ADR-002).
/// </summary>
public static class SlotGrid
{
    public const int Minutes = 15;

    public static TimeSpan Size { get; } = TimeSpan.FromMinutes(Minutes);

    public static bool IsAligned(TimeOnly time) => time.Ticks % Size.Ticks == 0;

    public static bool IsAligned(DateTime time) => time.Ticks % Size.Ticks == 0;

    public static bool IsMultiple(int minutes) => minutes > 0 && minutes % Minutes == 0;
}
