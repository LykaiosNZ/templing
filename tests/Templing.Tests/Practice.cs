using Microsoft.AspNetCore.Components;

namespace Templing.Tests;

/// <summary>The practice services (clock, session, metronome, timer), wired as the app wires them, on a <see cref="FakeJs"/>.</summary>
public sealed record Practice(PracticeClock Clock, PracticeSession Session, MetronomeService Metro, TimerService Timer)
{
    public static async Task<Practice> StartAsync(FakeJs js, DataStore store)
    {
        var clock = new PracticeClock(js);
        var session = new PracticeSession(clock, store);
        var metro = new MetronomeService(js, store, clock, session);
        var timer = new TimerService(js, clock, store);
        await metro.InitAsync();
        return new(clock, session, metro, timer);
    }

    public PlanRunner Runner(DataStore store, NavigationManager nav) => new(Clock, Session, Metro, Timer, store, nav);

    // what clock.js reports
    public void Playing(double active) => Clock.OnClockEvent($$"""{"running":true,"phase":"work","active":{{active}}}""");
    public void Stopped(double active) => Clock.OnClockEvent($$"""{"running":false,"phase":"stopped","event":"stopped","active":{{active}}}""");
    public void Finished(FinishReason reason, double active) =>
        Clock.OnClockEvent($$"""{"running":false,"phase":"stopped","event":"finished","reason":"{{EngineContract.Word(reason)}}","active":{{active}}}""");
}
