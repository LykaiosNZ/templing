using System.Text.Json;

namespace Templing.Tests;

/// <summary>The practice clock, the session, and the Metronome and Timer that start the clock.</summary>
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

    // ---- opening an address ----

    [Fact]
    public async Task Opening_an_address_loads_what_it_names_and_leaves_what_s_loaded_as_it_is()
    {
        var piece = new Piece { Id = "a", Name = "A", Map = { Sections = [new Section { Id = "s1", Bpm = 100 }, new Section { Id = "s2", Bpm = 100 }] } };
        var (p, store, _) = await Init(piece);

        Assert.True(await p.Metro.OpenAsync(new OpensPiece("a", null)));
        Assert.Equal("a", p.Session.Piece!.Id);
        await p.Metro.StartAsync();
        p.Stopped(30);

        // the same piece, on another section: the time stays, and the metronome moves to it
        Assert.True(await p.Metro.OpenAsync(new OpensPiece("a", "s2")));
        Assert.Equal(30, p.Session.ActiveSec);
        Assert.Equal(1, p.Metro.CurrentStep);
        // the page as it is, and the Timer on the same piece: nothing changes
        Assert.True(await p.Session.OpenAsync(null));
        Assert.True(await p.Session.OpenAsync(new OpensPiece("a", null)));
        Assert.Equal(30, p.Session.ActiveSec);

        // something deleted: nothing loads, and the page goes to its plain address
        Assert.False(await p.Metro.OpenAsync(new OpensPiece("gone", null)));
        Assert.False(await p.Metro.OpenAsync(new OpensPreset("gone")));
        Assert.Equal("a", p.Session.Piece!.Id);

        Assert.True(await p.Metro.OpenAsync(new OpensFree()));
        Assert.True(p.Session.IsFree);
    }

    [Fact]
    public async Task A_deleted_piece_s_address_loads_nothing_even_while_it_s_still_loaded()
    {
        var piece = new Piece { Id = "a", Name = "A", Map = { Sections = [new Section { Id = "s1", Bpm = 100 }, new Section { Id = "s2", Bpm = 100 }] } };
        var (p, store, _) = await Init(piece);
        await p.Metro.OpenAsync(new OpensPiece("a", null));
        await store.DeletePieceAsync(store.GetPiece("a")!, deleteLogs: false);

        Assert.False(await p.Metro.OpenAsync(new OpensPiece("a", "s2")));
        Assert.False(await p.Metro.OpenAsync(new OpensPiece("a", null)));
    }

    // ---- Log practice ----

    [Fact]
    public async Task Log_practice_logs_the_session_or_else_a_new_log_of_the_loaded_piece()
    {
        var (p, store, _) = await Init(new Piece { Id = "a", Name = "A" });
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!);
        p.Prompts.SaveLogs = false;

        await p.Settler.LogPracticeAsync();
        Assert.Equal("a", p.Prompts.Logs[^1].PieceId);
        Assert.Null(p.Prompts.Logs[^1].DurationSec); // a new log, nothing practised
        Assert.False(p.Prompts.PieceFixed[^1]);

        await p.Metro.StartAsync();
        p.Playing(40);
        await p.Settler.LogPracticeAsync();
        Assert.Equal(40, p.Prompts.Logs[^1].DurationSec); // the session's
    }

    // ---- kept through a refresh ----

    static SavedPractice? Saved(FakeJs js) => js.Db.Row<SavedPractice>("session", PracticeSession.SavedKey);

    [Fact]
    public async Task Unlogged_practice_survives_a_refresh_on_what_it_was_on()
    {
        var piece = new Piece { Id = "a", Name = "A", Map = { Sections = [new Section { Id = "s1", Bpm = 100 }, new Section { Id = "s2", Bpm = 100 }] } };
        var (p, store, js) = await Init(piece);
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!, "s2");
        await p.Metro.StartAsync();
        p.Clock.OnClockEvent("""{"running":true,"phase":"work","active":30,"track":{"factor":0.8}}""");
        p.Clock.OnClockEvent("""{"running":true,"phase":"work","active":60,"track":{"factor":0.9}}""");
        p.Stopped(60);

        var after = await Practice.StartAsync(js, store);
        await after.Session.RestoreAsync();
        Assert.IsType<PieceSource>(after.Session.Current);
        Assert.Equal("a", after.Session.Piece!.Id);
        Assert.Equal("s2", after.Session.SectionId);
        Assert.Equal(60, after.Session.ActiveSec);
        var log = after.Session.BuildLog();
        Assert.Equal(60, log.DurationSec);
        Assert.Equal(90, log.Value); // the range heard, kept with it
        Assert.Equal(80, log.ValueMin);

        // the page then opens the same piece: the time stays
        await after.Metro.LoadPieceAsync(store.GetPiece("a")!, "s2");
        Assert.Equal(60, after.Session.ActiveSec);
    }

    [Fact]
    public async Task While_it_plays_the_session_is_saved_every_few_seconds_and_at_once_on_a_pause()
    {
        var (p, _, js) = await Init();
        await p.Metro.StartAsync();
        p.Playing(PracticeSession.SaveEverySec - 1);
        Assert.Null(Saved(js));
        p.Playing(PracticeSession.SaveEverySec + 2);
        Assert.Equal(PracticeSession.SaveEverySec + 2, Saved(js)!.Sec);
        p.Playing(PracticeSession.SaveEverySec + 4);
        Assert.Equal(PracticeSession.SaveEverySec + 2, Saved(js)!.Sec); // not grown enough yet

        await p.Clock.PauseAsync();
        Assert.Equal(PracticeSession.SaveEverySec + 4, Saved(js)!.Sec);
    }

    [Fact]
    public async Task A_run_that_finishes_saves_no_dip_before_it_banks()
    {
        var (p, _, js) = await Init();
        await p.Metro.StartAsync();
        p.Playing(15);
        Assert.Equal(15, Saved(js)!.Sec);
        // clock.js says it has stopped a moment before the finish, which banks the run, once its last sound has played
        p.Clock.OnClockEvent("""{"running":false,"phase":"stopped","event":"state","active":15}""");
        Assert.Equal(15, Saved(js)!.Sec);
        p.Finished(FinishReason.Interval, 15);
        Assert.Equal(15, Saved(js)!.Sec);
    }

    [Fact]
    public async Task Logging_or_discarding_the_session_forgets_the_saved_one()
    {
        var (p, store, js) = await Init();
        await p.Timer.StartAsync();
        p.Playing(30);
        p.Stopped(30);
        Assert.Equal(30, Saved(js)!.Sec);

        p.Prompts.LogOrDiscard = false;
        await p.Settler.DiscardAsync();
        Assert.Null(Saved(js));

        var after = await Practice.StartAsync(js, store);
        await after.Session.RestoreAsync();
        Assert.Equal(0, after.Session.ActiveSec);
    }

    [Fact]
    public async Task Time_from_the_timer_comes_back_as_the_timer_s_so_a_log_of_it_has_no_tempo()
    {
        var (p, store, js) = await Init(new Piece { Id = "a", Name = "A" });
        await p.Session.LoadPieceAsync(store.GetPiece("a")!);
        await p.Timer.StartAsync();
        p.Playing(45);
        p.Stopped(45);

        var after = await Practice.StartAsync(js, store);
        await after.Session.RestoreAsync();
        Assert.True(after.Session.TimeFromOther(after.Metro));
        Assert.False(after.Session.TimeFromOther(after.Timer));
        var log = after.Session.BuildLog();
        Assert.Equal(45, log.DurationSec);
        Assert.Null(log.Value);
    }

    [Fact]
    public async Task A_session_on_a_piece_deleted_since_is_not_taken_back()
    {
        var (p, store, js) = await Init(new Piece { Id = "a", Name = "A" });
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!);
        await p.Metro.StartAsync();
        p.Stopped(30);
        await store.DeletePieceAsync(store.GetPiece("a")!, deleteLogs: true);

        var after = await Practice.StartAsync(js, store);
        await after.Session.RestoreAsync();
        Assert.True(after.Session.IsFree);
        Assert.Equal(0, after.Session.ActiveSec);
        Assert.Null(Saved(js));
    }

    [Fact]
    public async Task Starting_the_metronome_starts_the_clock_with_its_click_and_the_timer_without()
    {
        var (p, store, js) = await Init();
        await store.ChangeSettingsAsync(s =>
        {
            s.Metronome.Interval = new IntervalSettings { Enabled = false, WorkSec = 180 };
            s.Timer = new IntervalSettings { WorkSec = 1200, Rounds = 1, VoiceCues = true };
        });

        await p.Metro.StartAsync();
        Assert.IsType<FakeModule>(LastStart(js)); // the click track
        Assert.False(ClockConfig(js).GetProperty("interval").GetProperty("enabled").GetBoolean());
        Assert.Same(p.Metro, p.Clock.StartedBy);

        await p.Timer.StartAsync();
        Assert.Null(LastStart(js));
        var iv = ClockConfig(js).GetProperty("interval");
        Assert.True(iv.GetProperty("enabled").GetBoolean()); // the Timer is its countdown
        Assert.Equal(1200, iv.GetProperty("workSec").GetDouble());
        Assert.True(iv.GetProperty("cues").GetBoolean());
        Assert.Same(p.Timer, p.Clock.StartedBy);
    }

    [Fact]
    public async Task The_click_track_knows_nothing_of_intervals_and_the_clock_nothing_of_tempo()
    {
        var (p, _, js) = await Init();
        await p.Metro.StartAsync();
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
        await p.Timer.StartAsync();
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
        await p.Timer.StartRestAsync(120);
        Assert.True(ClockConfig(js).GetProperty("restOnly").GetBoolean());
        Assert.Equal(120, ClockConfig(js).GetProperty("restFirstSec").GetDouble());
        p.Playing(30);
        Assert.True(p.Timer.RestOnlyRunning);
        Assert.Equal(0, p.Session.ActiveSec);
        p.Finished(FinishReason.Rest, 30);
        Assert.Equal(0, p.Session.ActiveSec);
    }

    [Fact]
    public async Task A_rest_ignores_pinned_intervals_plays_no_track_and_takes_cue_changes()
    {
        var (p, store, js) = await Init();
        await p.Clock.PinAsync(new Intervals(true, 300, 60, 2));
        await p.Timer.StartRestAsync(60);
        var cfg = ClockConfig(js);
        Assert.False(cfg.GetProperty("interval").GetProperty("enabled").GetBoolean());
        Assert.False(cfg.GetProperty("holdAtEnd").GetBoolean());
        Assert.Null(LastStart(js));
        p.Playing(0);

        await p.Timer.ChangeSettingsAsync(s => s.VoiceCues = !s.VoiceCues);
        cfg = ClockConfig(js);
        Assert.True(cfg.GetProperty("restOnly").GetBoolean()); // still the rest
        Assert.Equal(store.Settings.Timer.VoiceCues, cfg.GetProperty("interval").GetProperty("cues").GetBoolean());

        await Assert.ThrowsAsync<ArgumentException>(() => p.Clock.StartAsync(ClockRun.Rest(60, false), this, new FakeModule()));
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
    public async Task A_session_logs_the_time_its_clock_shows()
    {
        var (p, _, _) = await Init();
        await p.Timer.StartAsync();
        p.Playing(1.6);
        p.Stopped(1.6);
        Assert.Equal("0:01", Format.Clock(p.Session.ActiveSec)); // the app bar
        Assert.Equal(1, p.Session.BuildLog().DurationSec);    // not rounded up to 2
    }

    [Fact]
    public async Task A_metronome_session_logs_its_tempo_and_a_timer_session_doesn_t()
    {
        var piece = new Piece { Id = "a", Name = "A", StartTempo = 90, Map = { Sections = [new Section { Bpm = 120 }, new Section { Bpm = 100 }] } };
        var (p, store, _) = await Init(piece);
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!);

        // nothing played yet (a quick log): the tempo it opens at
        var log = p.Session.BuildLog();
        Assert.Equal(90, log.Value);

        // practised on the Timer: no click, so no tempo
        await p.Timer.StartAsync();
        p.Playing(30);
        p.Stopped(30);
        Assert.Same(p.Timer, p.Session.TimeFrom);
        log = p.Session.BuildLog();
        Assert.Equal("a", log.PieceId);
        Assert.Equal(30, log.DurationSec);
        Assert.Null(log.Value);

        // logged (the switch asks first); then on the metronome: the range heard
        p.Session.Clear();
        Assert.Null(p.Session.TimeFrom);
        await p.Metro.StartAsync();
        p.Clock.OnClockEvent("""{"running":true,"phase":"work","active":10,"track":{"factor":0.75}}""");
        Assert.Same(p.Metro, p.Session.TimeFrom); // while it plays, too
        p.Clock.OnClockEvent("""{"running":true,"phase":"work","active":20,"track":{"factor":0.8}}""");
        p.Stopped(20);
        log = p.Session.BuildLog();
        Assert.Equal(20, log.DurationSec);
        Assert.Equal(96, log.Value);
        Assert.Equal(90, log.ValueMin);
    }

    [Fact]
    public async Task Starting_over_a_run_stops_it_first_so_its_time_is_banked()
    {
        var (p, _, js) = await Init();
        await p.Timer.StartAsync();
        p.Playing(30);
        await p.Metro.StartAsync();
        var calls = Clock(js).Calls.Select(c => c.fn).ToList();
        Assert.Equal(["stop", "start"], calls.Where(f => f is "stop" or "start").TakeLast(2));
    }

    [Fact]
    public async Task Loading_on_the_timer_sets_the_metronome_up_too()
    {
        var piece = new Piece { Id = "a", Name = "A", StartTempo = 90, Map = { Sections = [new Section { Bpm = 120 }, new Section { Bpm = 100 }] } };
        var (p, store, _) = await Init(piece);
        await p.Session.LoadPieceAsync(store.GetPiece("a")!);
        Assert.IsType<PieceSource>(p.Session.Current);
        Assert.Equal(2, p.Metro.Sections.Count);
        Assert.Equal(90, p.Metro.Value);
    }

    [Fact]
    public async Task Editing_the_loaded_piece_reaches_the_session()
    {
        var piece = new Piece { Id = "a", Name = "A", Map = { Sections = [new Section { Bpm = 100 }] } };
        var (p, store, _) = await Init(piece);
        await p.Metro.LoadPieceAsync(store.GetPiece("a")!);
        var edit = JsonSerializer.Deserialize<Piece>(JsonSerializer.Serialize(store.GetPiece("a"), DataStore.Json), DataStore.Json)!;
        edit.Name = "B";
        await store.SavePieceAsync(edit);
        Assert.Same(edit, p.Session.Piece);
        Assert.Equal("B", p.Session.Title);
    }

    [Fact]
    public async Task Loading_another_piece_or_metronome_would_replace_the_session_but_the_same_one_wouldn_t()
    {
        var (p, store, _) = await Init(new Piece { Id = "a", Name = "A" });
        Assert.False(p.Session.WouldReplace(new OpensFree()));
        Assert.True(p.Session.WouldReplace(new OpensPiece("a", null)));
        await p.Session.LoadPieceAsync(store.GetPiece("a")!);
        Assert.False(p.Session.WouldReplace(new OpensPiece("a", null)));
        Assert.True(p.Session.WouldReplace(new OpensPiece("b", null)));
        Assert.True(p.Session.WouldReplace(new OpensPreset("a")));
        Assert.True(p.Session.WouldReplace(new OpensFree()));
        Assert.False(p.Session.WouldReplace(new OpensPiece("a", "another section")));
        Assert.False(p.Session.WouldReplace(null)); // the page as it is
    }

    [Fact]
    public async Task Each_is_running_only_when_it_started_the_clock()
    {
        var (p, _, _) = await Init();
        await p.Timer.StartAsync();
        p.Playing(1);
        Assert.True(p.Timer.IsRunning);
        Assert.False(p.Metro.IsRunning);

        await p.Metro.StartAsync();
        p.Playing(1);
        Assert.True(p.Metro.IsRunning);
        Assert.False(p.Timer.IsRunning);
    }

    [Fact]
    public async Task Intervals_edited_mid_run_reach_the_run_that_s_playing_only()
    {
        var (p, store, js) = await Init();
        await p.Timer.StartAsync();
        p.Playing(1);
        await p.Metro.ChangeSettingsAsync(s => s.Interval.WorkSec = 420); // the metronome's intervals: not the Timer's run
        Assert.Equal(store.Settings.Timer.WorkSec, ClockConfig(js).GetProperty("interval").GetProperty("workSec").GetDouble());
        await p.Timer.SetTimeAsync(600);
        Assert.Equal(600, ClockConfig(js).GetProperty("interval").GetProperty("workSec").GetDouble());
    }
}
