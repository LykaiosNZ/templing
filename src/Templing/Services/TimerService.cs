using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The Timer: the practice clock with no click, counting down your own work / rest blocks (Settings: its countdown),
/// or a rest between pieces. Whatever is loaded in the <see cref="PracticeSession"/> is what's practised.
/// </summary>
public class TimerService(PracticeClock clock, DataStore store) : IClockOwner
{
    /// <summary>The Timer's countdown settings (always on: the Timer is its countdown).</summary>
    public IntervalSettings Settings => store.Settings.Metronome.Timer;

    public string? Track => null;
    public Intervals OwnIntervals => Intervals.From(Settings, enabled: true);
    public bool Cues => Settings.VoiceCues;

    /// <summary>The countdown the next run uses: a pinned one (a plan step's), else the Timer's own.</summary>
    public Intervals EffectiveIntervals => clock.IntervalsFor(this);

    /// <summary>The Timer is running (playing or paused).</summary>
    public bool IsRunning => clock.IsRunning && clock.Owner == this;
    /// <summary>A rest countdown is running (not practice time).</summary>
    public bool RestOnlyRunning => IsRunning && clock.RestOnly;

    /// <summary>The Timer's page is open: it runs the clock (unless something else is running).</summary>
    public Task UseAsync() => clock.UseAsync(this);

    /// <summary>Starts the countdown.</summary>
    public Task StartAsync() => clock.StartAsync(this);

    /// <summary>A rest countdown between pieces. Not counted as practice.</summary>
    public Task StartRestAsync(double minutes) => clock.StartRestAsync(this, minutes * 60);

    /// <summary>Sets the countdown to one block of <paramref name="seconds"/>.</summary>
    public Task SetTimeAsync(double seconds)
    {
        Settings.WorkMin = seconds / 60;
        Settings.Rounds = 1;
        return ApplyAsync();
    }

    /// <summary>The settings changed: save them and send them to a run in progress.</summary>
    public async Task ApplyAsync()
    {
        store.SaveSettingsSoon();
        await clock.RefreshAsync();
    }
}
