using Templing.Models;

namespace Templing.Services;

public record PieceStats(
    int DaysPracticed,
    int TotalSec,
    int Sessions,
    double? Last,
    double? LastMin,
    double? Best,
    DateTime? LastDate,
    DateTime? FirstDate,
    double? First,
    double? Progress);

public record SectionStats(Section Section, double? Last, double? Best, DateTime? LastDate, int Sessions, int TotalSec, double? Progress, int? Effort);

public record TempoPoint(DateTime Date, double Value, double? Min, string? Note, int? Effort = null);

public static class Stats
{
    /// <summary>Has the latest tempo reached the goal (within half a beat)?</summary>
    public static bool GoalReached(Piece piece, double? last) => piece.Goal is { } g && last is { } l && l >= g - 0.5;

    public static DateTime WeekStart(DateTime d)
    {
        int diff = ((int)d.DayOfWeek + 6) % 7; // Monday start
        return d.Date.AddDays(-diff);
    }

    public static PieceStats ForPiece(Piece piece, IEnumerable<PracticeLog> allLogs, string? sectionId = null)
    {
        var logs = allLogs.Where(l => l.PieceId == piece.Id && (sectionId == null || l.SectionId == sectionId))
            .OrderBy(l => l.Date).ToList();
        var valued = logs.Where(l => l.Value.HasValue && l.Unit == piece.Unit).ToList();
        var last = valued.LastOrDefault();
        var first = valued.FirstOrDefault();
        double? progress = piece.Goal is > 0 && last?.Value is { } v ? v / piece.Goal.Value : null;
        // multi-part pieces: overall progress is the average across parts (an unpractised part counts as 0)
        if (sectionId == null && piece.HasParts())
        {
            var parts = ForSections(piece, allLogs);
            if (parts.Any(p => p.Progress.HasValue)) progress = parts.Average(p => Math.Min(1, p.Progress ?? 0));
        }
        return new PieceStats(
            logs.Select(l => l.Date.Date).Distinct().Count(),
            logs.Sum(l => l.DurationSec ?? 0),
            logs.Count,
            last?.Value, last?.ValueMin,
            valued.Count > 0 ? valued.Max(l => l.Value!.Value) : null,
            logs.LastOrDefault()?.Date,
            logs.FirstOrDefault()?.Date,
            first?.Value,
            progress);
    }

    /// <summary>
    /// Per-section status. A section's latest tempo comes from its own logs or from a whole-piece
    /// run-through (no section), whichever is more recent: playing the full song at 90% means each part was at 90%.
    /// </summary>
    public static List<SectionStats> ForSections(Piece piece, IEnumerable<PracticeLog> allLogs)
    {
        var logs = allLogs.Where(l => l.PieceId == piece.Id).OrderBy(l => l.Date).ToList();
        var known = piece.Map.Sections.Select(s => s.Id).ToHashSet();
        return piece.Map.Sections.Select(s =>
        {
            var own = logs.Where(l => l.SectionId == s.Id).ToList();
            var relevant = logs.Where(l => l.SectionId == s.Id || l.SectionId == null || !known.Contains(l.SectionId)).ToList();
            var valued = relevant.Where(l => l.Value.HasValue && l.Unit == piece.Unit).ToList();
            var last = valued.LastOrDefault();
            double? progress = piece.Goal is > 0 && last?.Value is { } v ? v / piece.Goal.Value : null;
            return new SectionStats(s, last?.Value, valued.Count > 0 ? valued.Max(l => l.Value!.Value) : null,
                own.LastOrDefault()?.Date, own.Count, own.Sum(l => l.DurationSec ?? 0), progress,
                relevant.LastOrDefault(l => l.Effort.HasValue)?.Effort);
        }).ToList();
    }

    /// <summary>Daily tempo points (max of the day) for an piece, in the piece's unit.</summary>
    public static List<TempoPoint> TempoHistory(Piece piece, IEnumerable<PracticeLog> allLogs, string? sectionId = null) =>
        allLogs.Where(l => l.PieceId == piece.Id && l.Value.HasValue && l.Unit == piece.Unit && (sectionId == null || l.SectionId == sectionId))
            .GroupBy(l => l.Date.Date)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var top = g.MaxBy(l => l.Value)!;
                return new TempoPoint(g.Key, top.Value!.Value, top.ValueMin, string.Join(" · ", g.Where(x => !string.IsNullOrWhiteSpace(x.Notes)).Select(x => x.Notes)),
                    top.Effort ?? g.LastOrDefault(x => x.Effort.HasValue)?.Effort);
            }).ToList();

    /// <summary>Most recent rated session for an piece, if any.</summary>
    public static PracticeLog? LastRated(Piece piece, IEnumerable<PracticeLog> allLogs) =>
        allLogs.Where(l => l.PieceId == piece.Id && l.Effort.HasValue).OrderBy(l => l.Date).LastOrDefault();

    public static Dictionary<DateTime, int> SecondsByDay(IEnumerable<PracticeLog> logs) =>
        logs.GroupBy(l => l.Date.Date).ToDictionary(g => g.Key, g => g.Sum(l => l.DurationSec ?? 0));

    public static HashSet<DateTime> DaysPracticed(IEnumerable<PracticeLog> logs) => logs.Select(l => l.Date.Date).ToHashSet();

    public static (int current, int longest) Streaks(IEnumerable<PracticeLog> logs, DateTime today)
    {
        var days = DaysPracticed(logs);
        if (days.Count == 0) return (0, 0);
        // current streak: today counts if practiced; otherwise allow streak to end yesterday
        int current = 0;
        var d = days.Contains(today.Date) ? today.Date : today.Date.AddDays(-1);
        while (days.Contains(d)) { current++; d = d.AddDays(-1); }
        int longest = 0, run = 0; DateTime? prev = null;
        foreach (var day in days.OrderBy(x => x))
        {
            run = prev.HasValue && (day - prev.Value).TotalDays == 1 ? run + 1 : 1;
            longest = Math.Max(longest, run);
            prev = day;
        }
        return (current, longest);
    }

    public static List<(DateTime week, int sec)> WeeklySeconds(IEnumerable<PracticeLog> logs, DateTime today, int weeks)
    {
        var byWeek = logs.GroupBy(l => WeekStart(l.Date)).ToDictionary(g => g.Key, g => g.Sum(l => l.DurationSec ?? 0));
        var start = WeekStart(today).AddDays(-7 * (weeks - 1));
        return Enumerable.Range(0, weeks).Select(i => start.AddDays(7 * i))
            .Select(w => (w, byWeek.GetValueOrDefault(w))).ToList();
    }

    /// <summary>
    /// Elapsed time in whole seconds, as a clock shows it: the seconds that have passed, the part-second not yet.
    /// <see cref="Clock"/> shows this, and a log of practice time saves it, so the two always agree.
    /// (The tiny allowance keeps sums of reports like 0.1 + 0.2 from losing a second.)
    /// </summary>
    public static int WholeSeconds(double sec) => (int)Math.Floor(Math.Max(0, sec) + 1e-6);
}
