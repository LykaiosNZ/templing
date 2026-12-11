using Templing.Models;

namespace Templing.Services;

/// <summary>A Dashboard card for a piece, with the line that says why it's in its row.</summary>
public sealed record PieceCard(Piece Piece, PieceStats Stats, string Meta);
/// <summary>A Dashboard card for a plan, with its line.</summary>
public sealed record PlanCard(PracticePlan Plan, string Meta);
/// <summary>A Dashboard card: a piece or a plan.</summary>
public union DashCard(PieceCard, PlanCard);

/// <summary>
/// What the Dashboard shows, worked out from the store as of <c>today</c>: this week's time and streak, and its rows.
/// Favourites claim their pieces and plans first, then Jump back in, then the rest, so each shows in one row at most;
/// archived pieces never show. The page only draws it.
/// </summary>
public sealed record Dashboard(
    int WeekSec, double WeekPct, (int current, int longest) Streak,
    IReadOnlyList<DashCard> Favourites, IReadOnlyList<DashCard> Recent, IReadOnlyList<DashCard> Closest,
    IReadOnlyList<DashCard> NewGoal, IReadOnlyList<DashCard> Lately)
{
    /// <summary>The most a row ever shows; CSS (.fav-grid.one-row) hides the ones that don't fit on one line.</summary>
    public const int PerRow = 8;
    /// <summary>Closest to goal: practised within this many days.</summary>
    public const int ClosestWithinDays = 30;
    /// <summary>Not practised lately: untouched for more than this many days.</summary>
    public const int LatelyAfterDays = 14;

    public static Dashboard Build(DataStore store, int weeklyGoalMin, DateTime today)
    {
        var logs = store.Logs;
        var ws = Stats.WeekStart(today);
        var weekSec = logs.Where(l => l.Date >= ws).Sum(l => l.DurationSec ?? 0);
        var weekPct = weeklyGoalMin > 0 ? weekSec / 60.0 / weeklyGoalMin : 0;

        var pieces = store.Pieces.Where(p => !p.Archived).ToList();
        var stats = pieces.ToDictionary(p => p.Id, store.StatsFor);
        var latest = pieces.Where(p => store.LogsFor(p.Id).Count > 0).ToDictionary(p => p.Id, p => store.LogsFor(p.Id)[^1]); // oldest first
        var shown = new HashSet<string>(); // a piece or plan appears in one row only

        string Ago(DateTime d) => Format.Ago(d, today).Capitalise();
        string LastLine(Piece p) => latest.TryGetValue(p.Id, out var l) ? $"{Ago(l.Date)} · {l.ValueText}" : Strings.Home_NotPractised;
        // when first, as a piece's line ("Today · 132"): "3 days ago · 6 steps · 53 min"
        string PlanMeta(PracticePlan p) =>
            $"{(p.LastRun is { } lr ? Ago(lr) : Strings.Plans_NotRun)} · {Strings.Plans_StepCount.Plural(p.Steps.Count)} · {Format.SetLength(p.TotalSec)}";
        DashCard OfPiece(Piece p, string meta) { shown.Add(p.Id); return new PieceCard(p, stats[p.Id], meta); }
        DashCard OfPlan(PracticePlan p) { shown.Add(p.Id); return new PlanCard(p, PlanMeta(p)); }

        // Favourites first: they claim their pieces and plans before the other rows
        var favourites = store.Plans.Where(p => p.Favourite).OrderByDescending(p => p.LastRun ?? p.Created).Select(OfPlan)
            .Concat(store.PiecesByRecent().Where(p => p.Favourite).Select(p => OfPiece(p, LastLine(p))))
            .ToList();

        // Jump back in: the latest practice per piece, and plans by their last run
        var recentPieces = latest.Values.Where(l => !shown.Contains(l.PieceId!))
            .Select(l => (when: l.Date, card: (Func<DashCard>)(() => { var p = store.GetPiece(l.PieceId)!; return OfPiece(p, LastLine(p)); })));
        var recentPlans = store.Plans.Where(p => p.LastRun != null && !shown.Contains(p.Id))
            .Select(p => (when: p.LastRun!.Value, card: (Func<DashCard>)(() => OfPlan(p))));
        var recent = recentPieces.Concat(recentPlans).OrderByDescending(x => x.when).Take(PerRow).ToList().Select(x => x.card()).ToList();

        // Closest to goal: practised lately, not there yet, nearest first
        var closest = pieces.Where(p => !shown.Contains(p.Id) && p.Goal.HasValue
                    && stats[p.Id] is { Progress: < 1, LastDate: { } d } && d >= today.AddDays(-ClosestWithinDays))
            .OrderByDescending(p => stats[p.Id].Progress)
            .Take(PerRow).ToList()
            .Select(p => OfPiece(p, $"{Ago(stats[p.Id].LastDate!.Value)} · {string.Format(Strings.Home_OfGoal, $"{stats[p.Id].Last:0}", $"{p.Goal:0}{p.Unit.Suffix()}")}"))
            .ToList();

        // Ready for a new goal: at or past the goal, most recently practised first
        var newGoal = pieces.Where(p => !shown.Contains(p.Id) && Stats.GoalReached(p, stats[p.Id].Last))
            .OrderByDescending(p => stats[p.Id].LastDate)
            .Take(PerRow).ToList()
            .Select(p => OfPiece(p, LastLine(p)))
            .ToList();

        // Not practised lately: pieces with a goal to reach, untouched for a while, the longest-dropped first
        var lately = pieces.Where(p => !shown.Contains(p.Id) && p.Goal.HasValue
                    && stats[p.Id] is { Progress: < 1, LastDate: { } d } && d < today.AddDays(-LatelyAfterDays))
            .OrderBy(p => stats[p.Id].LastDate)
            .Take(PerRow).ToList()
            .Select(p => OfPiece(p, LastLine(p)))
            .ToList();

        return new(weekSec, weekPct, Stats.Streaks(logs, today), favourites, recent, closest, newGoal, lately);
    }
}
