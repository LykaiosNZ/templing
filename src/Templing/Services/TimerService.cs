using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The Timer: a countdown of your own work / rest blocks (its settings), or a rest between pieces. Starting it starts the
/// practice clock with that countdown and nothing to play. Whatever is loaded in the <see cref="PracticeSession"/> is
/// what's practised.
/// </summary>
public class TimerService(PracticeClock clock, DataStore store)
{
    /// <summary>The Timer's countdown settings (always on: the Timer is its countdown).</summary>
    public IntervalSettings Settings => store.Settings.Metronome.Timer;

    /// <summary>The countdown the next run uses: a pinned one (a plan step's), else the Timer's own.</summary>
    public Intervals EffectiveIntervals => clock.IntervalsFor(Own);
    private Intervals Own => Intervals.From(Settings, enabled: true);
    private ClockRun Run => new(Own, Settings.VoiceCues);

    /// <summary>The Timer started the clock's run, and it's under way (playing or paused).</summary>
    public bool IsRunning => clock.IsRunning && clock.StartedBy == this;
    /// <summary>A rest countdown is running (not practice time).</summary>
    public bool RestOnlyRunning => IsRunning && clock.RestOnly;

    /// <summary>Starts the countdown.</summary>
    public Task StartAsync() => clock.StartAsync(Run, this);

    /// <summary>A rest countdown between pieces. Not counted as practice.</summary>
    public Task StartRestAsync(double minutes) => clock.StartAsync(Run with { RestSec = Math.Max(1, minutes * 60) }, this);

    /// <summary>Sets the countdown to one block of <paramref name="seconds"/>.</summary>
    public Task SetTimeAsync(double seconds)
    {
        Settings.WorkMin = seconds / 60;
        Settings.Rounds = 1;
        return ApplyAsync();
    }

    /// <summary>The settings changed: save them, and a countdown that's running carries on with them.</summary>
    public async Task ApplyAsync()
    {
        store.SaveSettingsSoon();
        if (IsRunning) await clock.UpdateAsync(Run);
    }
}
