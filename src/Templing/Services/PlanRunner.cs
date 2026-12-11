using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Templing.Models;

namespace Templing.Services;

public enum StepState { Ready, Running, Finished }

/// <summary>Shown after the last step: what got done.</summary>
public record PlanSummary(string PlanId, string Name, int Steps, int Done, int Logs, int LoggedSec);

/// <summary>
/// Walks through a practice plan one step at a time: it controls the practice clock, the metronome and the timer from
/// outside. Each step loads its piece, pins the step's intervals on the clock (and its tempo / trainer on the metronome),
/// and starts the Metronome or the Timer; rest steps run a rest countdown. Logs of the session made meanwhile are the plan's.
/// When a step reaches its end, the runner logs it (asking, or by itself with auto-log on) and moves on; leaving a step
/// with practice time asks to log or discard it. Both go through <see cref="SessionSettler"/>, whose questions the UI answers.
/// A free practice step pins only its intervals: the user plays anything on the Metronome or Timer, and the step ends
/// when its intervals do, like a piece step. The runner counts its practice time itself (across pieces, since loading
/// another piece starts a new practice session), and it's logged at the end, the piece chosen then.
/// The run (plan, step, progress) is saved in the "session" store so a page refresh resumes it.
/// A running plan can be edited (<see cref="ApplyEditAsync"/>): the changes are saved to the plan, or kept for this run only.
/// </summary>
public class PlanRunner
{
    private readonly PracticeClock _clock;
    private readonly PracticeSession _session;
    private readonly MetronomeService _metro;
    private readonly TimerService _timer;
    private readonly DataStore _store;
    private readonly SessionStore _saved;
    private readonly SessionSettler _settler;
    private readonly NavigationManager _nav;
    private readonly FireAndForget _fire;
    private const string RunKey = "planrun";

    /// <summary>Persisted run state (transient: deliberately not part of backups). <c>Edited</c>: the run's own copy of the plan, when it was changed for this run only.
    /// <c>FreeSec</c> / <c>FreeLoggedSec</c>: a free practice step's time so far, and how much of it was logged.</summary>
    private record RunState(string Id, string PlanId, int Index, List<string> Completed, int Logs, int LoggedSec, PracticePlan? Edited = null,
        double FreeSec = 0, double FreeLoggedSec = 0);

    public PlanRunner(PracticeClock clock, PracticeSession session, MetronomeService metro, TimerService timer, DataStore store,
        SessionStore saved, SessionSettler settler, NavigationManager nav, FireAndForget fire)
    {
        _clock = clock; _session = session; _metro = metro; _timer = timer; _store = store; _saved = saved; _settler = settler; _nav = nav; _fire = fire;
        _clock.Finished += OnClockFinished;
        _clock.Changed += OnClockChanged;
        _clock.Banked += OnClockBanked;
        _session.Building += TagLog;
        // the run is saved with the session, so a free step's time that the session keeps through a refresh, the step does too
        _session.Saving += _ => { if (Free) _fire.Run(SaveRunAsync); };
        _store.LogAdded += OnLogAdded;
    }

    /// <summary>The plan being run: the saved plan, or this run's own copy once it was changed for this session only.</summary>
    public PracticePlan? Plan { get; private set; }
    /// <summary>The run's steps were changed for this session only (the saved plan is as it was).</summary>
    public bool EditedForSession { get; private set; }
    public int Index { get; private set; }
    public StepState State { get; private set; }
    public bool Active => Plan != null;
    public PlanStep? Current => Plan != null && Index < Plan.Steps.Count ? Plan.Steps[Index] : null;
    public PlanStep? NextStep => Plan != null && Index + 1 < Plan.Steps.Count ? Plan.Steps[Index + 1] : null;
    public bool IsLast => Plan != null && Index >= Plan.Steps.Count - 1;
    /// <summary>Step ids that were logged (or completed, for rests) in this run.</summary>
    public HashSet<string> Completed { get; } = new();
    public int Logs { get; private set; }
    public int LoggedSec { get; private set; }
    /// <summary>Set when the plan finishes; cleared on dismiss or a new run.</summary>
    public PlanSummary? Summary { get; private set; }

    /// <summary>A free practice step's practice time so far (seconds), counting the run that's playing.</summary>
    public double FreeElapsedSec => FreeBankedSec + (_clock.IsRunning ? _clock.State.active : 0);
    /// <summary>A free practice step's practice time not logged yet (seconds).</summary>
    public double FreeUnloggedSec => Math.Max(0, FreeElapsedSec - FreeLoggedSec);
    private double FreeBankedSec, FreeLoggedSec;

    /// <summary>Planned seconds left: the current step and every later step not yet done.</summary>
    public int SecondsLeft => Plan == null ? 0
        : Plan.Steps.Skip(Index).Where(s => !Completed.Contains(s.Id)).Sum(s => s.TotalSec);

    private bool Free => Current is { Kind: PlanStepKind.Free };
    /// <summary>The step's practice time so far: a free step's own count (it spans pieces), else the practice session's.</summary>
    public double StepTimeSec => Free ? FreeElapsedSec : _session.ActiveSec;
    /// <summary>Practice time on this step that hasn't been logged.</summary>
    public double UnloggedSec => Free ? FreeUnloggedSec : _session.ActiveSec;
    /// <summary>The step has practice time to log or discard before leaving it (rests have none).</summary>
    public bool HasUnlogged => UnloggedSec >= 1 && Current is { Kind: PlanStepKind.Piece or PlanStepKind.Free };

    public event Action? Changed;
    /// <summary>Somewhere asked to edit the running plan; the plan bar handles it (it opens the plan's editor).</summary>
    public event Func<Task>? EditRequested;
    /// <summary>A run started (not one restored after a refresh). For <see cref="Analytics"/>.</summary>
    public event Action? RunStarted;
    /// <summary>A run reached the end of its plan (<see cref="Summary"/> is set). For <see cref="Analytics"/>.</summary>
    public event Action? RunFinished;

    /// <summary>
    /// The intervals a practice page can't change while a plan runs: a step's pinned ones, else (a rest) the page's own,
    /// <paramref name="own"/>, as they are. Null when they can be changed.
    /// </summary>
    public Intervals? LockedIntervals(Intervals own) => _clock.Pinned ?? (Active ? own : null);

    public Task RequestEditAsync() => EditRequested.RaiseAsync();

    public string Describe(PlanStep? s)
    {
        if (s == null) return "";
        if (s.Kind == PlanStepKind.Rest) return Strings.PlanStep_KindRest;
        if (s.Kind == PlanStepKind.Free) return Strings.Log_FreePractice;
        var piece = _store.GetPiece(s.PieceId);
        var part = piece?.Map.Sections.FirstOrDefault(x => x.Id == s.SectionId)?.Name;
        return piece == null ? Strings.Plan_MissingPiece : part != null ? string.Format(Strings.Common_PieceSection, piece.Name, part) : piece.Name;
    }

    /// <summary>Start a run, from the first step or from <paramref name="startIndex"/> (earlier steps count as skipped).</summary>
    public async Task StartAsync(PracticePlan plan, int startIndex = 0)
    {
        if (plan.Steps.Count == 0) return;
        await _clock.StopAsync();
        Plan = plan; EditedForSession = false; Index = Math.Clamp(startIndex, 0, plan.Steps.Count - 1); Completed.Clear(); Logs = 0; LoggedSec = 0; Summary = null;
        plan.LastRun = DateTime.Now;
        await _store.SavePlanAsync(plan);
        await LoadStepAsync(navigate: true, autoStartRest: true);
        RunStarted?.Invoke();
    }

    /// <summary>Resume a run saved before a refresh. Stays on the current page; rests wait for Start.</summary>
    public async Task RestoreAsync()
    {
        if (Plan != null) return;
        var run = await _saved.GetAsync<RunState>(RunKey, RowUpgrades.PlanRun);
        var plan = _store.GetPlan(run?.PlanId);
        if (run == null || plan == null || plan.Steps.Count == 0) { await _saved.RemoveAsync(RunKey); return; }
        EditedForSession = run.Edited is { Steps.Count: > 0 };
        if (EditedForSession) plan = run.Edited!;
        Plan = plan;
        Index = Math.Clamp(run.Index, 0, plan.Steps.Count - 1);
        Completed.Clear(); foreach (var id in run.Completed) Completed.Add(id);
        Logs = run.Logs; LoggedSec = run.LoggedSec;
        FreeBankedSec = run.FreeSec; FreeLoggedSec = run.FreeLoggedSec;
        await LoadStepAsync(navigate: false, autoStartRest: false, restoring: true);
    }

    /// <summary>Go to a step. Rests start straight away; a piece step only with <paramref name="autoStartPiece"/>.</summary>
    public async Task GoToAsync(int index, bool autoStartPiece = false)
    {
        if (Plan == null) return;
        await _clock.StopAsync();
        Index = Math.Clamp(index, 0, Plan.Steps.Count - 1);
        await LoadStepAsync(navigate: true, autoStartRest: true, autoStartPiece);
    }

    /// <summary>The next step (or end, after the last). Starts a piece step with <see cref="AppSettings.AutoStartPlanStepsOnSkip"/> on.</summary>
    public Task SkipAsync() => IsLast ? EndAsync() : GoToAsync(Index + 1, _store.Settings.AutoStartPlanStepsOnSkip);
    /// <summary>The previous step. Starts a piece step with <see cref="AppSettings.AutoStartPlanStepsOnSkip"/> on.</summary>
    public Task BackAsync() => GoToAsync(Math.Max(0, Index - 1), _store.Settings.AutoStartPlanStepsOnSkip);

    /// <summary>Finish step before its end: log it, always asking (even with auto-log on, since it didn't run its course), and move on. Backing out stays.</summary>
    public async Task FinishStepAsync()
    {
        if (Current is not { } s) return;
        if (UnloggedSec >= 1 && !await LogStepAsync(s, ask: true)) return;
        await AdvanceAsync();
    }

    /// <summary>
    /// Before leaving a step that's running or has practice time: log it, discard it, or keep going. Logging always
    /// shows the log dialog (auto-log is only for steps that reach their end); backing out of it stays. False to stay.
    /// </summary>
    /// <param name="verb">What's about to happen, as a button ("Leave this step"); the title asks it.</param>
    /// <param name="why">Why it's asked, said first, if not the user's own press.</param>
    /// <param name="cancel">Cancelled while asking (another navigation took over): nothing is done, and it stays.</param>
    public async Task<bool> ConfirmLeaveAsync(string verb, string? why = null, CancellationToken cancel = default)
    {
        if (Current is not { } step) return true;
        var title = string.Format(Strings.Common_Question, verb);
        if (HasUnlogged)
        {
            var text = Free ? string.Format(Strings.PlanBar_UnloggedFree, Format.Duration((int)UnloggedSec))
                : string.Format(Strings.PlanBar_Unlogged, Format.Duration((int)UnloggedSec), Describe(step));
            return await _settler.AskAsync(title, Because(why, text), Strings.Practice_LogIt, () => StepLog(step), cancel: cancel) is Settled.Logged or Settled.Discarded;
        }
        if (!_clock.IsRunning) return true;
        return await _settler.ConfirmStopAsync(title, Because(why, step.Kind == PlanStepKind.Rest ? Strings.PlanBar_RestRunning : Strings.PlanBar_StepRunning), verb, cancel: cancel);
    }

    /// <summary>Move to the next step, or end. With <see cref="AppSettings.AutoStartPlanSteps"/> on, a piece step starts straight away.</summary>
    public async Task AdvanceAsync()
    {
        if (Plan == null) return;
        if (Current != null) Completed.Add(Current.Id);
        if (IsLast) { await EndAsync(finished: true); return; }
        Index++;
        await LoadStepAsync(navigate: true, autoStartRest: true, autoStartPiece: _store.Settings.AutoStartPlanSteps);
    }

    /// <summary>Would running <paramref name="edited"/> change (or remove) the current step? Then applying it restarts that step.</summary>
    public bool ChangesCurrentStep(PracticePlan edited)
    {
        if (Current is not { } cur) return false;
        var now = edited.Steps.FirstOrDefault(s => s.Id == cur.Id);
        return now == null || JsonSerializer.Serialize(now, DataStore.Json) != JsonSerializer.Serialize(cur, DataStore.Json);
    }

    /// <summary>
    /// Carry on the run with an edited copy of its plan, saved to the plan (<paramref name="savePlan"/>) or for this run only.
    /// The run stays on the current step wherever it moved to; if it was removed, on the next step that's left. A changed
    /// current step is loaded again, so ask about its practice time first (see <see cref="ChangesCurrentStep"/>);
    /// changes to other steps leave whatever is playing alone.
    /// </summary>
    public async Task ApplyEditAsync(PracticePlan edited, bool savePlan)
    {
        if (Plan == null || edited.Steps.Count == 0) return;
        var restart = ChangesCurrentStep(edited);
        // on the old step's page: go to the new one (elsewhere, e.g. the Plans page, stay put)
        var onStepPage = Current is { } cur && OnPage(StepUrl(cur));
        var index = Plan.Steps.Skip(Index).Select(s => edited.Steps.FindIndex(e => e.Id == s.Id))
            .FirstOrDefault(i => i >= 0, Math.Min(Index, edited.Steps.Count - 1));
        if (savePlan)
        {
            // the dialog edits steps and name; anything changed on the plan meanwhile (star, last run) stays
            if (_store.GetPlan(edited.Id) is { } saved) { edited.Favourite = saved.Favourite; edited.LastRun = saved.LastRun; edited.Created = saved.Created; }
            await _store.SavePlanAsync(edited);
        }
        Plan = edited;
        EditedForSession = !savePlan;
        Index = index;
        Completed.RemoveWhere(id => !edited.Steps.Any(s => s.Id == id));
        if (restart)
        {
            await _clock.StopAsync();
            await LoadStepAsync(navigate: onStepPage, autoStartRest: false);
        }
        else
        {
            await SaveRunAsync();
            Changed?.Invoke();
        }
    }

    public bool FinishedAll => Summary != null;

    public async Task EndAsync(bool finished = false)
    {
        await _clock.StopAsync();
        await UnpinAsync();
        _settler.UnpinLogs();
        Summary = finished && Plan != null ? new PlanSummary(Plan.Id, Plan.Name, Plan.Steps.Count, Completed.Count, Logs, LoggedSec) : null;
        Plan = null;
        EditedForSession = false;
        await _saved.RemoveAsync(RunKey);
        Changed?.Invoke();
        if (Summary != null) RunFinished?.Invoke();
    }

    public void DismissSummary() { Summary = null; Changed?.Invoke(); }

    /// <summary>The page a step is practised on: the Timer for rests and timer steps, else the Metronome (with its section; as it is, for free practice).</summary>
    public static string StepUrl(PlanStep s) =>
        s.Kind == PlanStepKind.Rest ? Routes.Timer
        : s.Kind == PlanStepKind.Free || s.PieceId is not { } pieceId ? Routes.Metronome
        : s.Mode == StepMode.Timer ? Routes.TimerPiece(pieceId)
        : Routes.MetronomePiece(pieceId, s.SectionId);

    /// <summary>
    /// Start (or restart) the current step's clock. Practice stays on its page, so this goes to the step's page first
    /// (Start step / Resume can be pressed from anywhere).
    /// </summary>
    public async Task StartStepAsync()
    {
        var s = Current;
        if (s == null) return;
        if (s.Kind == PlanStepKind.Free)
        {
            // free practice: on whichever practice page you're on, as it is; from elsewhere, the Metronome
            if (OnPracticePage(PracticePage.Timer)) await _timer.StartAsync();
            else
            {
                if (!OnPracticePage(PracticePage.Metronome)) _nav.NavigateTo(StepUrl(s));
                await _metro.StartAsync();
            }
            State = StepState.Running;
            Changed?.Invoke();
            return;
        }
        var url = StepUrl(s);
        if (!OnPage(url)) _nav.NavigateTo(url);
        if (s.Kind == PlanStepKind.Rest) await _timer.StartRestAsync(s.WorkSec);
        else if (s.Mode == StepMode.Timer) await _timer.StartAsync();
        else await _metro.StartAsync();
        State = StepState.Running;
        Changed?.Invoke();
    }

    /// <summary>
    /// Opening this address would practise something other than the current step (another piece, a custom metronome or
    /// the free one), which only ending the plan allows. A piece step's own piece is fine (any section, on either page),
    /// and so is anything on a free step, or a practice page as it is.
    /// </summary>
    public bool WouldLeaveStep(PracticeAddress? to) =>
        Current is { } s && s.Kind != PlanStepKind.Free && to?.Opens is { } opens
        && !(s.Kind == PlanStepKind.Piece && opens is OpensPiece p && p.PieceId == s.PieceId);

    /// <summary>
    /// Before opening <paramref name="to"/> (the Metronome's picker, a piece's practise buttons…): if it would leave the
    /// step (<see cref="WouldLeaveStep"/>), ask to end the plan, and end it. False to stay. With <paramref name="cancel"/>
    /// cancelled while asking (Back pressed with the question open), the plan carries on: that navigation isn't happening.
    /// </summary>
    public async Task<bool> ConfirmOpenAsync(PracticeAddress? to, CancellationToken cancel = default)
    {
        if (Plan is not { } plan || !WouldLeaveStep(to)) return true;
        var name = to!.Opens switch
        {
            OpensPiece p => _store.GetPiece(p.PieceId)?.Name,
            OpensPreset p => _store.Presets.FirstOrDefault(x => x.Id == p.PresetId)?.Name,
            _ => null,
        };
        var why = name != null ? string.Format(Strings.PlanBar_OpeningEnds, name, plan.Name) : string.Format(Strings.PlanBar_OtherEnds, plan.Name);
        if (!await ConfirmEndAsync(why, cancel) || cancel.IsCancellationRequested) return false;
        await EndAsync();
        return true;
    }

    /// <summary>Before ending the plan: log or discard the step's practice time, or keep going (false).</summary>
    /// <param name="why">What ends it, said first, if not the user's own End.</param>
    /// <param name="cancel">As <see cref="ConfirmLeaveAsync"/>.</param>
    public async Task<bool> ConfirmEndAsync(string? why = null, CancellationToken cancel = default)
    {
        if (HasUnlogged || _clock.IsRunning) return await ConfirmLeaveAsync(Strings.Plan_End, why, cancel);
        return await _settler.ConfirmStopAsync(Strings.Plan_EndTitle,
            Because(why, string.Format(Strings.PlanBar_EndMessage, Index + 1, Plan?.Steps.Count)), Strings.Plan_End, cancel: cancel);
    }

    /// <summary>A question's text with why it's asked said first (two sentences, joined as the language joins them).</summary>
    private static string Because(string? why, string text) => why == null ? text : string.Format(Strings.Common_TwoSentences, why, text);

    private string Path => Routes.Here(_nav);
    private bool OnPage(string url) => string.Equals(Path, url, StringComparison.OrdinalIgnoreCase);
    /// <summary>On the Metronome or the Timer, with whatever it has loaded.</summary>
    private bool OnPracticePage(PracticePage page) => Routes.ParsePractice(Path)?.Page == page;

    /// <summary>The step's intervals, pinned on the clock: the step lasts exactly that long, on the Metronome or the Timer.</summary>
    private Task PinIntervalsAsync(PlanStep s) => _clock.PinAsync(new Intervals(true, s.WorkSec, s.RestSec, s.Rounds));

    private async Task UnpinAsync()
    {
        await _clock.UnpinAsync();
        await _metro.UnpinTrainingAsync();
    }

    /// <summary>
    /// The step's log: the session's, as the plan's. A free step's is all its unlogged time (it spans pieces), on whatever
    /// is loaded, and the piece is picked in the log dialog.
    /// </summary>
    private PracticeLog StepLog(PlanStep step)
    {
        var log = _session.BuildLog();
        log.Source = LogSource.Plan;
        if (step.SectionId != null) log.SectionId = step.SectionId;
        if (step.Kind == PlanStepKind.Free) log.DurationSec = Stats.WholeSeconds(FreeUnloggedSec);
        return log;
    }

    /// <summary>Log the step, through the log dialog or saved as it is. False if backed out of the dialog.</summary>
    private async Task<bool> LogStepAsync(PlanStep step, bool ask)
    {
        var log = StepLog(step);
        if (ask) return await _settler.LogAsync(log, pieceFixed: step.Kind == PlanStepKind.Piece && log.PieceId != null);
        await _settler.SaveAsync(log, string.Format(Strings.Practice_LoggedOf, Format.Clock(log.DurationSec ?? 0), Describe(step)));
        return true;
    }

    /// <summary>
    /// The step reached its end: log it (asking, unless auto-log is on) and move on. Backing out of the dialog discards it.
    /// A free step always asks, since only you know what it was spent on.
    /// </summary>
    private async Task SettleFinishedAsync(PlanStep step)
    {
        if (UnloggedSec >= 1 && !await LogStepAsync(step, ask: !_store.Settings.AutoLogPlanSteps || step.Kind == PlanStepKind.Free))
            await _settler.DiscardAsync();
        await AdvanceAsync();
    }

    /// <summary>A log of the session made while a plan runs is the plan's.</summary>
    private void TagLog(PracticeLog log)
    {
        if (Plan is not { } plan) return;
        log.PlanId = plan.Id;
        log.PlanName = plan.Name;
    }

    /// <summary>
    /// Saves the run. A free step's time is saved as it stands, the run that's playing included: taken back after a refresh,
    /// that run has stopped, so it's all banked.
    /// </summary>
    private Task SaveRunAsync() => Plan == null ? Task.CompletedTask
        : _saved.PutAsync(new RunState(RunKey, Plan.Id, Index, Completed.ToList(), Logs, LoggedSec, EditedForSession ? Plan : null,
            Free ? FreeElapsedSec : FreeBankedSec, FreeLoggedSec));

    /// <summary>
    /// Load the current step. Rests start on their own unless restoring; a piece step only when the plan moved on by itself and the setting is on.
    /// <paramref name="restoring"/>: taking back the run after a refresh, so the step's time so far stays (a free step's own
    /// count, and the practice session, taken back just before: <see cref="PracticeSession.RestoreAsync"/>); otherwise the
    /// step starts from nothing.
    /// </summary>
    private async Task LoadStepAsync(bool navigate, bool autoStartRest, bool autoStartPiece = false, bool restoring = false)
    {
        var s = Current;
        if (s == null) { await EndAsync(true); return; }
        // a new step: whatever was playing belongs to the last one (and practice pages ask before you leave them while running)
        if (navigate && _clock.IsRunning) await _clock.StopAsync();
        State = StepState.Ready;
        Summary = null;
        if (!restoring) FreeBankedSec = FreeLoggedSec = 0;
        await SaveRunAsync();
        // Log practice: of the step's piece on a piece step, nothing in a rest, anything on a free step
        if (s.Kind == PlanStepKind.Free) _settler.UnpinLogs();
        else _settler.PinLogs(s.Kind == PlanStepKind.Rest ? LogPin.Rest : new LogPin(s.PieceId, s.SectionId));
        if (s.Kind == PlanStepKind.Free)
        {
            // only the intervals are pinned: the rest is the user's own settings, with whatever's loaded
            await UnpinAsync();
            await PinIntervalsAsync(s);
            if (navigate && Routes.ParsePractice(Path) == null) _nav.NavigateTo(StepUrl(s));
            Changed?.Invoke();
            if (autoStartPiece) await StartStepAsync();
            return;
        }
        if (s.Kind == PlanStepKind.Rest)
        {
            await UnpinAsync();
            if (navigate) _nav.NavigateTo(StepUrl(s));
            Changed?.Invoke();
            if (autoStartRest) await StartStepAsync(); // rests start straight away
            return;
        }
        var piece = _store.GetPiece(s.PieceId);
        if (piece == null) { Changed?.Invoke(); return; } // piece deleted: user can skip
        if (s.Mode == StepMode.Metronome)
        {
            await _metro.LoadPieceAsync(piece, s.SectionId);
            // a step on one section stays on it, whatever the piece usually does
            if (s.SectionId != null && _metro.PlayThrough) await _metro.SetPlaybackAsync(false, _metro.Loop, remember: false);
        }
        else await _session.LoadPieceAsync(piece, s.SectionId);
        if (!restoring) _session.Clear();
        await UnpinAsync(); // the last step's tempo isn't this one's
        await PinIntervalsAsync(s);
        if (s.Mode == StepMode.Metronome)
            await _metro.PinTrainingAsync(s.StartTempo, s.TrainerSettings());
        if (navigate) _nav.NavigateTo(StepUrl(s));
        Changed?.Invoke();
        if (autoStartPiece) await StartStepAsync();
    }

    // the clock's report can't wait for the step's end, which may ask the user something
    private void OnClockFinished(FinishReason reason) => _fire.Run(() => OnClockFinishedAsync(reason));

    private async Task OnClockFinishedAsync(FinishReason reason)
    {
        var s = Current;
        if (s == null || State != StepState.Running) return;
        if (s.Kind == PlanStepKind.Rest)
        {
            if (reason == FinishReason.Rest) await AdvanceAsync();
            return;
        }
        if (reason != FinishReason.Interval)
        {
            // only the step's own time ends it (playing through to the end holds instead: pinned intervals hold at the end, holdAtEnd in clock.js);
            // anything else, like the user's own trainer reaching its target on a free step, ended the run, not the
            // step, so it waits as after a stop (Resume or Finish step)
            State = StepState.Ready;
            Changed?.Invoke();
        }
        else
        {
            State = StepState.Finished;
            Changed?.Invoke();
            await SettleFinishedAsync(s);
        }
    }

    /// <summary>A run on a free step stopped: its practice time counts towards the step (a late event from the last step doesn't).</summary>
    private void OnClockBanked(double sec) => _fire.Run(() => OnClockBankedAsync(sec));

    private async Task OnClockBankedAsync(double sec)
    {
        if (Current is not { Kind: PlanStepKind.Free } || State != StepState.Running) return;
        FreeBankedSec += sec;
        await SaveRunAsync();
    }

    /// <summary>
    /// The one place the run counts what was logged (for the summary): the plan's logs, from its steps or with Log
    /// practice meanwhile. Anything logged during a free step is the plan's, and no longer unlogged; one made there
    /// without a session (Log practice with nothing loaded) is marked as the plan's here.
    /// </summary>
    private async Task OnLogAdded(PracticeLog log)
    {
        if (Plan is not { } plan) return;
        if (Free)
        {
            FreeLoggedSec += log.DurationSec ?? 0;
            if (log.PlanId == null)
            {
                log.PlanId = plan.Id;
                log.PlanName = plan.Name;
                await _store.SaveLogAsync(log);
            }
        }
        else if (log.PlanId != plan.Id) return; // something else, logged meanwhile (from the Library, say)
        Logs++;
        LoggedSec += log.DurationSec ?? 0;
        await SaveRunAsync();
        Changed?.Invoke();
    }

    private void OnClockChanged()
    {
        // started with Space / the play button instead of the plan bar
        if (Active && State != StepState.Running && _clock.IsRunning)
        {
            State = StepState.Running;
            Changed?.Invoke();
        }
        // a manual stop mid-step puts the step back to "ready" (time so far is kept in the session)
        // (only an explicit "stopped" event counts: the engine also reports running=false just before "finished")
        else if (Active && State == StepState.Running && !_clock.IsRunning && _clock.State.@event == ClockEvent.Stopped)
        {
            State = StepState.Ready;
            Changed?.Invoke();
        }
    }
}
