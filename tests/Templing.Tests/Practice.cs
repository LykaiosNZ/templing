using Microsoft.AspNetCore.Components;

namespace Templing.Tests;

/// <summary>
/// The practice services (clock, session, metronome, timer, settling), wired as the app wires them, on a <see cref="FakeJs"/>,
/// with <see cref="FakePrompts"/> answering the questions.
/// </summary>
public sealed record Practice(PracticeClock Clock, PracticeSession Session, MetronomeService Metro, TimerService Timer,
    SessionSettler Settler, FakePrompts Prompts, SettingsService Settings, FakeJs Js)
{
    public static async Task<Practice> StartAsync(FakeJs js, DataStore store)
    {
        var clock = new PracticeClock(js);
        var settings = new SettingsService(store, TestFire.Throw);
        var session = new PracticeSession(clock, store, settings, new SessionStore(new IndexedDb(js)), TestFire.Throw);
        var metro = new MetronomeService(js, store, settings, clock, session);
        var timer = new TimerService(clock, settings);
        var prompts = new FakePrompts(store);
        var settler = new SessionSettler(clock, session, store) { Prompts = prompts };
        await metro.InitAsync();
        // clock.js reports a stop, pause or resume before the call returns, so whoever made it sees the result straight after
        // (a stop banks the run's time)
        js.Modules["./js/clock.js"].Called = fn =>
        {
            var s = clock.State;
            if (fn == "stop" && clock.IsRunning)
                clock.OnClockEvent($$"""{"running":false,"phase":"stopped","event":"stopped","active":{{s.active}}}""");
            else if (fn is "pause" or "resume" && clock.IsRunning)
                clock.OnClockEvent($$"""{"running":true,"paused":{{(fn == "pause" ? "true" : "false")}},"phase":"{{s.phase.ToJsonName()}}","active":{{s.active}}}""");
        };
        return new(clock, session, metro, timer, settler, prompts, settings, js);
    }

    public PlanRunner Runner(DataStore store, NavigationManager nav) => new(Clock, Session, Metro, Timer, store, new SessionStore(new IndexedDb(Js)), Settler, nav, TestFire.Throw);

    // what clock.js reports
    public void Playing(double active) => Clock.OnClockEvent($$"""{"running":true,"phase":"work","active":{{active}}}""");
    public void Resting() => Clock.OnClockEvent("""{"running":true,"phase":"rest","active":0}""");
    public void Stopped(double active) => Clock.OnClockEvent($$"""{"running":false,"phase":"stopped","event":"stopped","active":{{active}}}""");
    public void Finished(FinishReason reason, double active) =>
        Clock.OnClockEvent($$"""{"running":false,"phase":"stopped","event":"finished","reason":"{{reason.ToJsonName()}}","active":{{active}}}""");
}

/// <summary>Answers <see cref="SessionSettler"/>'s questions as told, and keeps what was asked and said.</summary>
public sealed class FakePrompts(DataStore store) : IPracticePrompts
{
    /// <summary>The log dialog saves what it's shown (as the real one does), or is backed out of.</summary>
    public bool SaveLogs { get; set; } = true;
    /// <summary>Log (true), discard (false) or keep going (null).</summary>
    public bool? LogOrDiscard { get; set; }
    public bool Confirm { get; set; }

    /// <summary>Every log the log dialog was shown (and whether its piece was fixed), every question's title, and everything said.</summary>
    public List<PracticeLog> Logs { get; } = [];
    public List<bool> PieceFixed { get; } = [];
    public List<string> Asked { get; } = [];
    public List<string> Said { get; } = [];

    public async Task<bool> LogAsync(PracticeLog log, bool pieceFixed = false)
    {
        Logs.Add(log);
        PieceFixed.Add(pieceFixed);
        if (SaveLogs) await store.SaveLogAsync(log);
        return SaveLogs;
    }

    public Task<bool?> LogOrDiscardAsync(string title, string text, string log) { Asked.Add(title); return Task.FromResult(LogOrDiscard); }
    public Task<bool> ConfirmAsync(string title, string text, string yes) { Asked.Add(title); return Task.FromResult(Confirm); }
    public void Done(string message) => Said.Add(message);
}

/// <summary>Work nobody awaits fails the test: <see cref="FireAndForget.Run"/> reports work that has already finished before it returns, which with FakeJs's immediate answers is all of it, so the throw reaches the call the test made.</summary>
public static class TestFire
{
    public static readonly FireAndForget Throw = new(e => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e));
}

public static class StoreSettings
{
    /// <summary>Changes the settings as the app does (through <see cref="SettingsService"/>), for a test's setup.</summary>
    public static Task ChangeSettingsAsync(this DataStore store, Action<AppSettings> change) => new SettingsService(store, TestFire.Throw).ChangeAsync(change);
}
