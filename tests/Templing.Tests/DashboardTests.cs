using Microsoft.Extensions.Time.Testing;

namespace Templing.Tests;

/// <summary>The Dashboard's rows (<see cref="Dashboard.Build"/>), as of a fixed day.</summary>
public class DashboardTests
{
    // a Wednesday: the week started on Monday the 16th
    static readonly DateTime Today = new(2026, 3, 18);

    static Piece Song(string id, double? goal = 100, bool favourite = false, bool archived = false) =>
        new() { Id = id, Name = id, Goal = goal, Favourite = favourite, Archived = archived };

    static PracticeLog Log(string pieceId, int daysAgo, double? value = 50, int sec = 600) =>
        new() { Id = $"{pieceId}-{daysAgo}-{value}", PieceId = pieceId, PieceName = pieceId, Date = Today.AddDays(-daysAgo), Value = value, DurationSec = sec };

    // plans run in the last days, newer than any log: they fill Jump back in, so the pieces fall to the rows after it
    static PracticePlan[] RecentPlans(int count) =>
        Enumerable.Range(0, count).Select(i => new PracticePlan { Id = $"plan{i}", Name = $"Plan {i}", LastRun = Today.AddHours(-i) }).ToArray();

    static async Task<Dashboard> Build(Piece[] pieces, PracticeLog[] logs, PracticePlan[]? plans = null, int weeklyGoalMin = 60)
    {
        var (store, _) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", pieces);
            db.Seed("logs", logs);
            if (plans != null) db.Seed("plans", plans);
        });
        return Dashboard.Build(store, weeklyGoalMin, Today);
    }

    static IEnumerable<string> Ids(IEnumerable<DashCard> row) =>
        row.Select(c => c switch { PieceCard p => p.Piece.Id, PlanCard p => p.Plan.Id });

    [Fact]
    public async Task Each_piece_shows_once_favourites_first_and_archived_never()
    {
        var d = await Build(
            [Song("fav", favourite: true), Song("recent"), Song("gone", favourite: true, archived: true), Song("old-archived", archived: true)],
            [Log("fav", 0), Log("recent", 1), Log("gone", 0), Log("old-archived", 2)]);

        Assert.Equal(["fav"], Ids(d.Favourites));
        Assert.Equal(["recent"], Ids(d.Recent));
        var all = Ids(d.Favourites.Concat(d.Recent).Concat(d.Closest).Concat(d.NewGoal).Concat(d.Lately)).ToList();
        Assert.Equal(all.Distinct().Count(), all.Count);
        Assert.DoesNotContain("gone", all);
        Assert.DoesNotContain("old-archived", all);
    }

    [Fact]
    public async Task Jump_back_in_mixes_pieces_and_plans_by_when_and_stops_at_a_row()
    {
        var plans = new[] { new PracticePlan { Id = "routine", Name = "Routine", LastRun = Today.AddDays(-2).AddHours(18) } };
        var d = await Build([Song("a"), Song("b")], [Log("a", 1), Log("b", 3)], plans);
        Assert.Equal(["a", "routine", "b"], Ids(d.Recent));
        Assert.Equal("Yesterday · 50", Assert.IsType<PieceCard>(d.Recent[0].Value).Meta);

        var many = await Build([Song("a")], [Log("a", 5)], RecentPlans(Dashboard.PerRow + 2));
        Assert.Equal(Dashboard.PerRow, many.Recent.Count);
        Assert.DoesNotContain("a", Ids(many.Recent));
    }

    [Fact]
    public async Task The_rows_after_jump_back_in_sort_pieces_by_their_goal()
    {
        var d = await Build(
            [Song("near"), Song("far"), Song("done"), Song("dropped"), Song("no-goal", goal: null), Song("stale")],
            [
                Log("near", 3, 90), Log("far", 2, 40), Log("done", 4, 101), // practised lately
                Log("dropped", 20, 60), Log("no-goal", 20, 60), // untouched for a while
                Log("stale", 40, 70), // over 30 days: not "closest", but dropped
            ],
            RecentPlans(Dashboard.PerRow));

        Assert.DoesNotContain(Ids(d.Recent), id => !id.StartsWith("plan"));
        Assert.Equal(["near", "dropped", "far"], Ids(d.Closest)); // practised in the last 30 days, nearest first (90%, 60%, 40%)
        Assert.Equal(["done"], Ids(d.NewGoal));
        Assert.Equal(["stale"], Ids(d.Lately)); // "dropped" already shows in Closest
    }

    [Fact]
    public async Task The_week_counts_from_monday_against_the_goal()
    {
        var d = await Build([Song("a")], [Log("a", 0, sec: 1200), Log("a", 2, sec: 600), Log("a", 3, sec: 900)], weeklyGoalMin: 60);
        Assert.Equal(1800, d.WeekSec); // today and Monday; Sunday was last week
        Assert.Equal(0.5, d.WeekPct, 9);
        Assert.Equal(1, d.Streak.current);
    }
}

public class AppTimeTests
{
    [Fact]
    public void The_day_turning_is_told_once()
    {
        var fake = new FakeTimeProvider(new DateTimeOffset(2026, 3, 18, 23, 58, 0, TimeSpan.Zero));
        var time = new AppTime(fake, TestFire.Throw);
        var turned = 0;
        time.DayChanged += () => turned++;

        fake.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, turned);
        fake.Advance(TimeSpan.FromMinutes(1)); // midnight
        Assert.Equal(1, turned);
        Assert.Equal(new DateTime(2026, 3, 19), time.Today);
        fake.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, turned);
    }

    [Fact]
    public void Dates_show_their_year_only_outside_the_current_one()
    {
        var d = new DateTime(2025, 11, 14);
        Assert.DoesNotContain("2025", Format.Day(d, new DateTime(2025, 12, 1)));
        Assert.Contains("2025", Format.Day(d, new DateTime(2026, 1, 2)));
        Assert.Contains("2025", Format.Date(d, new DateTime(2026, 1, 2)));
    }

    [Fact]
    public void The_current_week_is_this_week_by_the_day_given()
    {
        var weeks = new List<(DateTime week, int sec)> { (new DateTime(2026, 3, 9), 0), (new DateTime(2026, 3, 16), 0) };
        Assert.Equal(Strings.Stats_ThisWeek, Format.WeekLabels(weeks, new DateTime(2026, 3, 18))[^1]);
        Assert.NotEqual(Strings.Stats_ThisWeek, Format.WeekLabels(weeks, new DateTime(2026, 3, 23))[^1]);
    }
}
