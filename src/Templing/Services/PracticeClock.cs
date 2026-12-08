using System.Text.Json;
using Microsoft.JSInterop;
using Templing.Models;

namespace Templing.Services;

/// <summary>A run's work / rest plan: work blocks of <see cref="WorkSec"/>, <see cref="Rounds"/> of them (0: until stopped), with rests between.</summary>
public record Intervals(bool Enabled, double WorkSec, double RestSec, int Rounds)
{
    public static Intervals From(IntervalSettings s, bool enabled) => new(enabled, s.WorkMin * 60, s.RestMin * 60, s.Rounds);
}

/// <summary>
/// What runs the practice clock: the Metronome (its click plays in the work phases) or the Timer (the clock alone).
/// The owner's own interval settings apply unless something pins the clock's (<see cref="PracticeClock.PinAsync"/>).
/// </summary>
public interface IClockOwner
{
    /// <summary>The click track the clock plays in its work phases (a track clock.js knows), or null for none.</summary>
    string? Track { get; }
    /// <summary>The owner's own intervals.</summary>
    Intervals OwnIntervals { get; }
    /// <summary>Play the audio cues (3-2-1 before a change, tones at the changes).</summary>
    bool Cues { get; }
    /// <summary>Starts a run (the owner sets itself up first).</summary>
    Task StartAsync();
}

/// <summary>What clock.js reports.</summary>
public class ClockState
{
    public bool running { get; set; }
    /// <summary>Paused mid-run: still <see cref="running"/> (the run goes on when resumed), but the clock is stopped.</summary>
    public bool paused { get; set; }
    /// <summary>"work", "rest", "countin" (the track's lead-in) or "stopped".</summary>
    public string phase { get; set; } = "stopped";
    /// <summary>Practice time in this run (seconds): work only.</summary>
    public double active { get; set; }
    /// <summary>Time left in the work or rest phase, or null when work isn't timed.</summary>
    public double? remaining { get; set; }
    public int round { get; set; } = 1;
    public double? workElapsed { get; set; }
    public string? finished { get; set; }
    public string? @event { get; set; }
    public string? reason { get; set; }
    /// <summary>The track's own state (the metronome's: see <see cref="ClickState"/>), or null when the run has none.</summary>
    public JsonElement? track { get; set; }
}

/// <summary>
/// The practice clock: one run at a time, of work and rest phases, with pause, cues and practice time. It lives for the
/// whole app. The Metronome and the Timer run it (<see cref="IClockOwner"/>); whoever controls a run from outside (a
/// plan) can pin its intervals. It knows nothing about pieces, plans or tempo.
/// </summary>
public class PracticeClock(IJSRuntime js) : IAsyncDisposable
{
    private IJSObjectReference? _mod;
    private DotNetObjectReference<PracticeClock>? _ref;

    /// <summary>Who runs the clock now, or last did: the page that's open sets it while nothing runs.</summary>
    public IClockOwner? Owner { get; private set; }
    public ClockState State { get; private set; } = new();
    /// <summary>A run is under way, playing or paused.</summary>
    public bool IsRunning => State.running;
    /// <summary>Paused mid-run: <see cref="IsRunning"/> stays true, and play resumes from where it was.</summary>
    public bool IsPaused => State.running && State.paused;
    /// <summary>True while a rest is counting down (between rounds, or a rest-only run).</summary>
    public bool Resting => IsRunning && State.phase == "rest";
    /// <summary>The run is a rest countdown (<see cref="StartRestAsync"/>): not practice time.</summary>
    public bool RestOnly => IsRunning && _restSec > 0;
    /// <summary>Why the last run finished on its own ("interval", "training", "end", "rest"), or null if it was stopped.</summary>
    public string? LastFinishReason { get; private set; }

    /// <summary>The rest of a rest-only run (seconds), or 0. Cleared when the run ends.</summary>
    private double _restSec;

    /// <summary>
    /// Intervals pinned from outside (a plan step): they apply whoever owns the clock, until unpinned, and the run lasts
    /// exactly that long (a track that reaches its end waits at its top, paused, rather than ending the run).
    /// </summary>
    public Intervals? Pinned { get; private set; }
    public bool IntervalsPinned => Pinned != null;

    /// <summary>The intervals a run by <paramref name="owner"/> uses: the pinned ones, else its own.</summary>
    public Intervals IntervalsFor(IClockOwner owner) => Pinned ?? owner.OwnIntervals;

    public event Action? Changed;
    /// <summary>A new state arrived, before <see cref="Banked"/>, <see cref="Finished"/> and <see cref="Changed"/>: owners read their track's part here.</summary>
    public event Action<ClockState>? Updated;
    /// <summary>A run stopped or finished with this much practice time (seconds). Fires before <see cref="Changed"/>.</summary>
    public event Action<double>? Banked;
    /// <summary>A run completed on its own, with the reason ("interval", "training", "end", "rest").</summary>
    public event Action<string>? Finished;

    public async Task InitAsync()
    {
        if (_mod != null) return;
        _mod = await js.InvokeAsync<IJSObjectReference>("import", "./js/clock.js");
        _ref = DotNetObjectReference.Create(this);
        await _mod.InvokeVoidAsync("init", _ref);
        await PushConfig();
    }

    /// <summary>The page for <paramref name="owner"/> is open: it runs the clock from now on. Nothing changes while another's run is under way.</summary>
    public async Task UseAsync(IClockOwner owner)
    {
        if (Owner == owner || IsRunning) return;
        Owner = owner;
        _restSec = 0;
        await PushConfig();
        Changed?.Invoke();
    }

    /// <summary>Sends the owner's settings again (they changed).</summary>
    public Task RefreshAsync() => PushConfig();

    public async Task PinAsync(Intervals intervals)
    {
        Pinned = intervals with { Enabled = true, Rounds = Math.Max(1, intervals.Rounds) };
        await PushConfig();
        Changed?.Invoke();
    }

    public async Task UnpinAsync()
    {
        if (Pinned == null) return;
        Pinned = null;
        await PushConfig();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ transport
    /// <summary>Starts a run for <paramref name="owner"/>, playing its track in the work phases.</summary>
    public async Task StartAsync(IClockOwner owner)
    {
        Owner = owner;
        _restSec = 0;
        await RunAsync();
    }

    /// <summary>A rest countdown (between pieces, say): no work, and not practice time.</summary>
    public async Task StartRestAsync(IClockOwner owner, double seconds)
    {
        Owner = owner;
        _restSec = Math.Max(1, seconds);
        await RunAsync();
    }

    private async Task RunAsync()
    {
        await PushConfig();
        LastFinishReason = null;
        await _mod!.InvokeVoidAsync("start", _restSec > 0 ? null : Owner?.Track);
    }

    public async Task StopAsync()
    {
        if (_mod != null && IsRunning) await _mod.InvokeVoidAsync("stop");
    }

    /// <summary>Freezes the run where it is: the work / rest countdown, the track and practice time all wait.</summary>
    public async Task PauseAsync()
    {
        if (_mod != null && IsRunning && !IsPaused) await _mod.InvokeVoidAsync("pause");
    }

    /// <summary>Carries on from a pause.</summary>
    public async Task ResumeAsync()
    {
        if (_mod != null && IsPaused) await _mod.InvokeVoidAsync("resume");
    }

    /// <summary>The play button: starts (<paramref name="start"/>, else the owner's start), pauses, or resumes.</summary>
    public Task PlayPauseAsync(IClockOwner owner, Func<Task>? start = null) =>
        !IsRunning ? (start ?? owner.StartAsync)() : IsPaused ? ResumeAsync() : PauseAsync();

    /// <summary>Ends the current rest now: the next round starts (a rest-only countdown finishes).</summary>
    public async Task SkipRestAsync()
    {
        if (_mod != null && Resting) await _mod.InvokeVoidAsync("skipRest");
    }

    /// <summary>Draws the countdown ring and beat display as the run stands. False until the clock has loaded.</summary>
    public async Task<bool> RefreshDisplayAsync()
    {
        if (_mod == null) return false;
        await _mod.InvokeVoidAsync("refreshDisplay");
        return true;
    }

    private async Task PushConfig()
    {
        if (_mod == null) return;
        var iv = Pinned ?? Owner?.OwnIntervals ?? new Intervals(false, 0, 0, 1);
        var cfg = new
        {
            restFirstSec = _restSec,
            restOnly = _restSec > 0,
            holdAtEnd = Pinned != null,
            interval = new
            {
                enabled = _restSec <= 0 && iv.Enabled,
                workSec = iv.WorkSec,
                restSec = iv.RestSec,
                rounds = iv.Rounds,
                cues = Owner?.Cues ?? false,
            },
        };
        await _mod.InvokeVoidAsync("configure", JsonSerializer.Serialize(cfg));
    }

    // ------------------------------------------------------------ clock.js callbacks
    [JSInvokable]
    public void OnClockEvent(string json)
    {
        var s = JsonSerializer.Deserialize<ClockState>(json);
        if (s == null) return;
        var restOnly = _restSec > 0;
        if (restOnly) s.active = 0; // a rest countdown isn't practice
        State = s;
        Updated?.Invoke(s);
        if (s.@event is "stopped" or "finished")
        {
            _restSec = 0;
            if (s.active > 0) Banked?.Invoke(s.active);
        }
        if (s.@event == "finished")
        {
            LastFinishReason = s.reason;
            Finished?.Invoke(s.reason ?? "end");
        }
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        if (_mod != null) { try { await _mod.InvokeVoidAsync("stop"); await _mod.DisposeAsync(); } catch { } }
        _ref?.Dispose();
    }
}
