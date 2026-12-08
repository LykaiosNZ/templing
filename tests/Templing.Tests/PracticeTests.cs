using System.Text.Json;

namespace Templing.Tests;

/// <summary>The practice clock, the session, and the Metronome and Timer that run the clock.</summary>
public class PracticeTests
{
    static async Task<(Practice p, DataStore store, FakeJs js)> Init(params Piece[] pieces)
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("pieces", pieces));
        return (await Practice.StartAsync(js, store), store, js);
    }

    static FakeModule Clock(FakeJs js) => js.Modules["./js/clock.js"];
    /// <summary>The last config sent to clock.js.</summary>
    static JsonElement ClockConfig(FakeJs js) =>
        JsonDocument.Parse((string)Clock(js).Calls.Last(c => c.fn == "configure").args[0]!).RootElement;
    static JsonElement ClickConfig(FakeJs js) =>
        JsonDocument.Parse((string)js.Modules["./js/metronome.js"].Calls.Last(c => c.fn == "configure").args[0]!).RootElement;
    static object? LastStart(FakeJs js) => Clock(js).Calls.Last(c => c.fn == "start").args[0];

    [Fact]
    public async Task The_metronome_runs_the_clock_with_its_click_and_the_timer_without()
    {
        var (p, store, js) = await Init();
        store.Settings.Metronome.Interval = new IntervalSettings { Enabled = false, WorkMin = 3 };
        store.Settings.Metronome.Timer = new IntervalSettings { WorkMin = 20, Rounds = 1, VoiceCues = true };

        await p.Metro.StartAsync();
        Assert.Equal("metronome", LastStart(js));
        Assert.False(ClockConfig(js).GetProperty("interval").GetProperty("enabled").GetBoolean());

        await p.Timer.StartAsync();
        Assert.Null(LastStart(js));
        var iv = ClockConfig(js).GetProperty("interval");
        Assert.True(iv.GetProperty("enabled").GetBoolean()); // the Timer is its countdown
        Assert.Equal(1200, iv.GetProperty("workSec").GetDouble());
        Assert.True(iv.GetProperty("cues").GetBoolean());
    }

    [Fact]
    public async Task The_click_track_knows_nothing_of_intervals_and_the_clock_nothing_of_tempo()
    {
        var (_, _, js) = await Init();
        var click = ClickConfig(js);
        Assert.False(click.TryGetProperty("interval", out _));
        Assert.False(click.TryGetProperty("silent", out _));
        var clock = ClockConfig(js);
        Assert.False(clock.TryGetProperty("steps", out _));
        Assert.False(clock.TryGetProperty("factor", out _));
    }

    [Fact]
    public async Task Pinned_intervals_apply_to_either_and_hold_at_the_end()
    {
        var (p, _, js) = await Init();
        await p.Clock.PinAsync(new Intervals(true, 300, 60, 2));
        Assert.Equal(new Intervals(true, 300, 60, 2), p.Metro.EffectiveIntervals);
        Assert.Equal(new Intervals(true, 300, 60, 2), p.Timer.EffectiveIntervals);
        Assert.True(ClockConfig(js).GetProperty("holdAtEnd").GetBoolean());

        await p.Clock.UnpinAsync();
        Assert.False(ClockConfig(js).GetProperty("holdAtEnd").GetBoolean());
    }

    [Fact]
    public async Task A_rest_countdown_isn_t_practice()
    {
        var (p, _, js) = await Init();
        await p.Timer.StartRestAsync(2);
        Assert.True(ClockConfig(js).GetProperty("restOnly").GetBoolean());
        Assert.Equal(120, ClockConfig(js).GetProperty("restFirstSec").GetDouble());
        p.Playing(30);
        Assert.True(p.Timer.RestOnlyRunning);
        Assert.Equal(0, p.Session.ActiveSec);
        p.Finished("rest", 30);
        Assert.Equal(0, p.Session.ActiveSec);
    }

    [Fact]
    public async Task Practice_time_adds_up_across_runs_until_the_session_is_cleared()
    {
        var (p, _, _) = await Init();
        p.Playing(30);
        Assert.Equal(30, p.Session.ActiveSec);
        p.Stopped(40);
        p.Playing(10);
        Assert.Equal(50, p.Session.ActiveSec);
        p.Stopped(10);
        p.Session.Clear();
        Assert.Equal(0, p.Session.ActiveSec);
    }

    [Fact]
    public async Task A_metronome_session_logs_its_tempo_and_a_timer_session_doesn_t()
    {
        var piece = new Piece { Id = "a", Name = "A", StartTempo = 90, Sections = [new Section { Bpm = 120 }] };
        var (p, store, _) = await Init(piece);
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!);
        await p.Metro.StartAsync();
        p.Stopped(60);

        var log = p.Session.BuildLog();
        Assert.Equal("a", log.PieceId);
        Assert.Equal(60, log.DurationSec);
        Assert.Equal(90, log.Value);

        await p.Timer.UseAsync();
        log = p.Session.BuildLog();
        Assert.Equal("a", log.PieceId);
        Assert.Null(log.Value);
    }

    [Fact]
    public async Task Loading_on_the_timer_sets_the_metronome_up_too()
    {
        var piece = new Piece { Id = "a", Name = "A", StartTempo = 90, Sections = [new Section { Bpm = 120 }, new Section { Bpm = 100 }] };
        var (p, store, _) = await Init(piece);
        await p.Session.LoadPieceAsync(store.GetPiece("a")!);
        Assert.Equal(PracticeSource.Piece, p.Session.Source);
        Assert.Equal(2, p.Metro.Sections.Count);
        Assert.Equal(90, p.Metro.Value);
    }

    [Fact]
    public async Task Editing_the_loaded_piece_reaches_the_session()
    {
        var piece = new Piece { Id = "a", Name = "A", Sections = [new Section { Bpm = 100 }] };
        var (p, store, _) = await Init(piece);
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!);
        var edit = JsonSerializer.Deserialize<Piece>(JsonSerializer.Serialize(store.GetPiece("a"), DataStore.Json), DataStore.Json)!;
        edit.Name = "B";
        await store.SavePieceAsync(edit);
        Assert.Same(edit, p.Session.Piece);
        Assert.Equal("B", p.Session.Title);
    }

    [Fact]
    public async Task The_page_that_s_open_runs_the_clock_but_not_mid_run()
    {
        var (p, _, _) = await Init();
        Assert.Same(p.Metro, p.Clock.Owner);
        await p.Timer.UseAsync();
        Assert.Same(p.Timer, p.Clock.Owner);

        await p.Timer.StartAsync();
        p.Playing(1);
        await p.Metro.UseAsync();
        Assert.Same(p.Timer, p.Clock.Owner);
        Assert.False(p.Metro.IsRunning);
        Assert.True(p.Timer.IsRunning);
    }
}
