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
/// How a run of the clock goes, as whoever starts it says. Either work (<see cref="Work"/>): its intervals (pinned ones,
/// <see cref="PracticeClock.PinAsync"/>, win) and maybe a track to play. Or a rest (<see cref="Rest"/>): one rest of
/// <see cref="RestOnlySec"/> that finishes when it's up, which isn't practice time, plays no track and ignores
/// intervals, pinned or not (a rest between pieces). <see cref="Cues"/> sounds the 3-2-1 and start / end cues either way.
/// </summary>
public sealed record ClockRun
{
    public Intervals Intervals { get; }
    public bool Cues { get; }
    /// <summary>A rest run's length (seconds), or null for work.</summary>
    public double? RestOnlySec { get; }
    public bool IsRestOnly => RestOnlySec != null;

    private ClockRun(Intervals intervals, bool cues, double? restOnlySec) { Intervals = intervals; Cues = cues; RestOnlySec = restOnlySec; }

    public static ClockRun Work(Intervals intervals, bool cues) => new(intervals, cues, null);
    public static ClockRun Rest(double seconds, bool cues) => new(new Intervals(false, 0, 0, 1), cues, Math.Max(1, seconds));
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
/// whole app. Whatever starts it says how the run goes (<see cref="ClockRun"/>) and can hand it a track to play in the
/// work phases (the metronome's click); the clock never calls back into it. Whoever controls practice from outside (a
/// plan) can pin its intervals. It knows nothing about metronomes, timers, pieces or plans.
/// </summary>
public class PracticeClock(IJSRuntime js) : IAsyncDisposable
{
    private IJSObjectReference? _mod;
    private DotNetObjectReference<PracticeClock>? _ref;

    public ClockState State { get; private set; } = new();
    /// <summary>A run is under way, playing or paused.</summary>
    public bool IsRunning => State.running;
    /// <summary>Paused mid-run: <see cref="IsRunning"/> stays true, and play resumes from where it was.</summary>
    public bool IsPaused => State.running && State.paused;
    /// <summary>True while a rest is counting down (between rounds, or a rest-only run).</summary>
    public bool Resting => IsRunning && State.phase == "rest";
    /// <summary>The run is a rest (<see cref="ClockRun.Rest"/>): not practice time.</summary>
    public bool RestOnly => IsRunning && _run is { IsRestOnly: true };
    /// <summary>Why the last run finished on its own ("interval", "training", "end", "rest"), or null if it was stopped.</summary>
    public string? LastFinishReason { get; private set; }
    /// <summary>Who started the current (or last) run, as they said when starting it. The clock only keeps it, for them to ask.</summary>
    public object? StartedBy { get; private set; }

    /// <summary>The current (or last) run's settings.</summary>
    private ClockRun? _run;

    /// <summary>
    /// Intervals pinned from outside (a plan step): every run uses them, whoever starts it, until unpinned, and the run
    /// lasts exactly that long (a track that reaches its end waits at its top, paused, rather than ending the run).
    /// </summary>
    public Intervals? Pinned { get; private set; }
    public bool IntervalsPinned => Pinned != null;

    /// <summary>The intervals a run asking for <paramref name="own"/> gets: the pinned ones, else those.</summary>
    public Intervals IntervalsFor(Intervals own) => Pinned ?? own;

    public event Action? Changed;
    /// <summary>A new state arrived, before <see cref="Banked"/>, <see cref="Finished"/> and <see cref="Changed"/>: whoever handed the run a track reads its part here.</summary>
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
    }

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
    /// <summary>
    /// Starts a run (stopping one under way). <paramref name="by"/> is who's starting it, kept for them to ask
    /// (<see cref="StartedBy"/>); <paramref name="track"/> is a track to play in the work phases (see clock.js), if any:
    /// never with a rest run, which has none.
    /// </summary>
    public async Task StartAsync(ClockRun run, object by, IJSObjectReference? track = null)
    {
        if (run.IsRestOnly && track != null) throw new ArgumentException("A rest run plays no track.", nameof(track));
        await InitAsync();
        // the run under way (or one finishing) reports its end first, so its practice time is banked (and counted as
        // its starter's) before this run's starter takes over
        await _mod!.InvokeVoidAsync("stop");
        _run = run;
        StartedBy = by;
        await PushConfig();
        LastFinishReason = null;
        await _mod!.InvokeVoidAsync("start", track);
    }

    /// <summary>
    /// The run's settings changed while it plays (the intervals or cues were edited): it carries on with them. A run of
    /// the other kind (work for a rest) is ignored: that would be a new run.
    /// </summary>
    public async Task UpdateAsync(ClockRun run)
    {
        if (!IsRunning || _run == null || run.IsRestOnly != _run.IsRestOnly) return;
        _run = run;
        await PushConfig();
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

    /// <summary>The play button: <paramref name="start"/> when nothing runs, else pause or resume.</summary>
    public Task PlayPauseAsync(Func<Task> start) =>
        !IsRunning ? start() : IsPaused ? ResumeAsync() : PauseAsync();

    /// <summary>Ends the current rest now: the next round starts (a rest-only countdown finishes).</summary>
    public async Task SkipRestAsync()
    {
        if (_mod != null && Resting) await _mod.InvokeVoidAsync("skipRest");
    }

    private async Task PushConfig()
    {
        if (_mod == null || _run is not { } run) return;
        var rest = run.IsRestOnly;
        var iv = rest ? run.Intervals : Pinned ?? run.Intervals;
        var cfg = new
        {
            restFirstSec = run.RestOnlySec ?? 0,
            restOnly = rest,
            holdAtEnd = Pinned != null && !rest,
            interval = new
            {
                enabled = iv.Enabled,
                workSec = iv.WorkSec,
                restSec = iv.RestSec,
                rounds = iv.Rounds,
                cues = run.Cues,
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
        if (_run is { IsRestOnly: true }) s.active = 0; // a rest isn't practice
        State = s;
        Updated?.Invoke(s);
        if (s.@event is "stopped" or "finished" && s.active > 0) Banked?.Invoke(s.active);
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
