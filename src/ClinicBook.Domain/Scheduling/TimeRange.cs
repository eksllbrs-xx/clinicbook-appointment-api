namespace ClinicBook.Domain.Scheduling;

/// <summary>
/// A half-open time interval [Start, End) in UTC.
/// Half-open means a range ending at 10:00 does NOT overlap one starting at 10:00,
/// so back-to-back appointments are allowed.
/// </summary>
public readonly record struct TimeRange
{
    public DateTime Start { get; }
    public DateTime End { get; }

    public TimeRange(DateTime start, DateTime end)
    {
        if (start.Kind != DateTimeKind.Utc || end.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("TimeRange values must be UTC (DateTimeKind.Utc).");
        }

        if (end <= start)
        {
            throw new ArgumentException($"End ({end:O}) must be after start ({start:O}).", nameof(end));
        }

        Start = start;
        End = end;
    }

    public TimeSpan Duration => End - Start;

    public bool Overlaps(TimeRange other) => Start < other.End && other.Start < End;

    public bool Contains(TimeRange other) => Start <= other.Start && other.End <= End;

    /// <summary>
    /// Splits the range into consecutive blocks of the given size, e.g. 15-minute slots.
    /// The range must start on a block boundary and be an exact multiple of the block size.
    /// </summary>
    public IEnumerable<DateTime> BlockStarts(TimeSpan blockSize)
    {
        if (blockSize <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(blockSize), "Block size must be positive.");
        }

        if (Start.Ticks % blockSize.Ticks != 0 || Duration.Ticks % blockSize.Ticks != 0)
        {
            throw new InvalidOperationException(
                $"Range {Start:O}–{End:O} is not aligned to {blockSize.TotalMinutes}-minute blocks.");
        }

        return Enumerate(Start, End, blockSize);

        static IEnumerable<DateTime> Enumerate(DateTime start, DateTime end, TimeSpan size)
        {
            for (var t = start; t < end; t += size)
            {
                yield return t;
            }
        }
    }
}
