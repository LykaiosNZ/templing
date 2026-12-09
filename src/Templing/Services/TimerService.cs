using Microsoft.JSInterop;
using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The Timer: a countdown of your own work / rest blocks (its settings), or a rest between pieces. Starting it starts the
/// practice clock with that countdown and nothing to play. Whatever is loaded in the <see cref="PracticeSession"/> is
/// what's practised. Its ring (countdown.js) watches the clock.
/// </summary>
public class TimerService(IJSRuntime js, PracticeClock clock, SettingsService settings) : IAsyncDisposable
{
    private IJSObjectReference? _ring;

    /// <summary>The Timer's countdown settings (always on: the Timer is its countdown). Read only: change them with <see cref="ChangeSettingsAsync"/>.</summary>
    public IIntervalSettings Settings => settings.Current.Metronome.Timer;

    /// <summary>The countdown the next run uses: a pinned one (a plan step's), else the Timer's own.</summary>
    public Intervals EffectiveIntervals => clock.IntervalsFor(Own);
    private Intervals Own => Intervals.From(Settings, enabled: true);

    /// <summary>The length of the rest the Timer last started (seconds), or null if it last started its countdown.</summary>
    private double? _restSec;
    private ClockRun Run => _restSec is { } rest ? ClockRun.Rest(rest, Settings.VoiceCues) : ClockRun.Work(Own, Settings.VoiceCues);

    /// <summary>The Timer started the clock's run, and it's under way (playing or paused).</summary>
    public bool IsRunning => clock.IsRunning && clock.StartedBy == this;
    /// <summary>A rest countdown is running (not practice time).</summary>
    public bool RestOnlyRunning => IsRunning && clock.RestOnly;

    /// <summary>Starts the countdown.</summary>
    public Task StartAsync()
    {
        _restSec = null;
        return clock.StartAsync(Run, this);
    }

    /// <summary>A rest countdown between pieces. Not counted as practice.</summary>
    public Task StartRestAsync(double minutes)
    {
        _restSec = minutes * 60;
        return clock.StartAsync(Run, this);
    }

    /// <summary>Sets the countdown to one block of <paramref name="seconds"/>.</summary>
    public Task SetTimeAsync(double seconds) => ChangeSettingsAsync(s => { s.WorkMin = seconds / 60; s.Rounds = 1; });

    /// <summary>Changes the countdown settings (saved), and a run of the Timer's that's going carries on with them (a rest, its cues).</summary>
    public async Task ChangeSettingsAsync(Action<IntervalSettings> change)
    {
        settings.ChangeSoon(s => change(s.Metronome.Timer));
        if (IsRunning) await clock.UpdateAsync(Run);
    }

    /// <summary>Draws the Timer's ring as the run stands (the page calls this once it has rendered).</summary>
    public async Task RefreshRingAsync()
    {
        _ring ??= await js.InvokeAsync<IJSObjectReference>("import", "./js/countdown.js");
        await _ring.InvokeVoidAsync("refresh");
    }

    public async ValueTask DisposeAsync()
    {
        if (_ring != null) { try { await _ring.DisposeAsync(); } catch { } }
    }
}
