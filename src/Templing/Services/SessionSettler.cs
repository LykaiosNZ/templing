using Templing.Models;

namespace Templing.Services;

/// <summary>How a question about unlogged practice ended.</summary>
public enum Settled
{
    /// <summary>Logged: the session starts again from nothing.</summary>
    Logged,
    /// <summary>Discarded: the session starts again from nothing.</summary>
    Discarded,
    /// <summary>Keep going: carrying on as it was.</summary>
    KeptGoing,
    /// <summary>Log, then backed out of the log dialog: the run stays paused, nothing else changes.</summary>
    LogCancelled,
}

/// <summary>
/// What Log practice logs while it's pinned from outside (a plan's step, <see cref="SessionSettler.PinLogs"/>): a log
/// keeps the step's piece (<paramref name="PieceId"/>, on <paramref name="SectionId"/>), or, in a rest, there's nothing
/// to log (<paramref name="Nothing"/>).
/// </summary>
public sealed record LogPin(string? PieceId, string? SectionId = null, bool Nothing = false)
{
    public static readonly LogPin Rest = new(null, Nothing: true);
}

/// <summary>
/// The questions settling practice asks, answered by the UI (<c>PracticePrompts</c>, in MainLayout). Services never open
/// a dialog themselves: they ask through this, so they can be tested with a stand-in.
/// </summary>
public interface IPracticePrompts
{
    /// <summary>The log dialog for a new log, which saves it. False if backed out. <paramref name="pieceFixed"/>: its piece can't be changed.</summary>
    Task<bool> LogAsync(PracticeLog log, bool pieceFixed = false);
    /// <summary>Log (true), discard (false) or keep going (null)? <paramref name="log"/> is the log button's text.</summary>
    Task<bool?> LogOrDiscardAsync(string title, string text, string log);
    /// <summary>Go ahead (<paramref name="yes"/>, true) or keep going (false)?</summary>
    Task<bool> ConfirmAsync(string title, string text, string yes);
    /// <summary>A short note that something was done.</summary>
    void Done(string message);
}

/// <summary>
/// Logs or discards the practice session, the one way everything does it (the session panel, the log key, leaving a
/// practice page, a plan's steps), so they all pause, stop and start the session again alike: asking pauses the clock
/// while it's open and Keep going carries on; a log saved stops the run and clears the session; a log backed out of
/// stays paused. What goes in the log is the caller's (a plan's step builds its own).
/// </summary>
public class SessionSettler
{
    private readonly PracticeClock _clock;
    private readonly PracticeSession _session;
    private readonly DataStore _store;

    public SessionSettler(PracticeClock clock, PracticeSession session, DataStore store)
    {
        _clock = clock; _session = session; _store = store;
    }

    /// <summary>Who answers the questions: set by <c>PracticePrompts</c> while it's on the page.</summary>
    public IPracticePrompts? Prompts { get; set; }

    private IPracticePrompts Ask => Prompts ?? throw new InvalidOperationException("Nothing answers practice questions: PracticePrompts isn't in the layout.");

    /// <summary>Says what was done, if anything can (a note isn't a question, so a step logged by itself never throws for want of one).</summary>
    private void Say(string message) => Prompts?.Done(message);

    /// <summary>
    /// Log through the log dialog: the session's log, unless given one. Pauses while it's open and stops once it's saved,
    /// the session starting again. Backed out, the run stays paused and nothing else changes. <paramref name="pieceFixed"/>:
    /// the dialog keeps the log's piece (a plan's piece step).
    /// </summary>
    public async Task<bool> LogAsync(PracticeLog? log = null, bool pieceFixed = false)
    {
        await _clock.PauseAsync();
        if (!await Ask.LogAsync(log ?? _session.BuildLog(), pieceFixed)) return false;
        await EndAsync(); // banks the run's time, which the log has: cleared next
        Say(Strings.Session_Logged);
        return true;
    }

    /// <summary>
    /// Log practice (its key): the session's log, if it has practice time (which starts it again), else a new log of the
    /// loaded piece. Pinned (<see cref="PinLogs"/>, a plan's step), a log keeps the step's piece, and a rest has nothing to log.
    /// </summary>
    public async Task LogPracticeAsync()
    {
        if (_pin is { Nothing: true }) return;
        var pinned = _store.GetPiece(_pin?.PieceId); // null if its piece was deleted: logged as if nothing were pinned
        if (_session.ActiveSec >= 1) { await LogAsync(pieceFixed: pinned != null); return; }
        var log = pinned != null ? PracticeLog.For(pinned, _store.Time.Today, _pin!.SectionId) : PracticeLog.For(_session.Piece, _store.Time.Today);
        if (await Ask.LogAsync(log, pieceFixed: pinned != null)) Say(Strings.Log_Logged);
    }

    private LogPin? _pin;
    /// <summary>Log practice has nothing to log (pinned to a rest).</summary>
    public bool NothingToLog => _pin is { Nothing: true };
    /// <summary>Pins what Log practice logs (<see cref="LogPin"/>), until unpinned or pinned again.</summary>
    public void PinLogs(LogPin pin) => _pin = pin;
    public void UnpinLogs() => _pin = null;

    /// <summary>Save a log as it is, without asking (a plan step that logs itself), and say <paramref name="message"/>.</summary>
    public async Task SaveAsync(PracticeLog log, string message)
    {
        await _store.SaveLogAsync(log);
        await EndAsync();
        Say(message);
    }

    /// <summary>Stop and throw the session's practice time away.</summary>
    public Task DiscardAsync() => EndAsync();

    /// <summary>
    /// Before something that would lose the session's practice time: log it, discard it or keep going. Pauses while
    /// asking (<paramref name="wasPlaying"/>: the caller paused it already), and Keep going carries on.
    /// <paramref name="build"/> makes the log (the session's by default). With <paramref name="cancel"/> cancelled while
    /// asking, nothing is done (as Keep going, but still paused): whoever cancelled has taken over.
    /// </summary>
    public async Task<Settled> AskAsync(string title, string text, string log, Func<PracticeLog>? build = null,
        bool wasPlaying = false, CancellationToken cancel = default)
    {
        var playing = await PauseAsync() || wasPlaying;
        var answer = await Ask.LogOrDiscardAsync(title, text, log);
        if (cancel.IsCancellationRequested) return Settled.KeptGoing;
        switch (answer)
        {
            case true:
                return await LogAsync(build?.Invoke()) ? Settled.Logged : Settled.LogCancelled;
            case false:
                await DiscardAsync();
                return Settled.Discarded;
            default:
                if (playing) await _clock.ResumeAsync();
                return Settled.KeptGoing;
        }
    }

    /// <summary>
    /// Practice running with nothing to log: stop it (true) or keep going. Pauses while asking, as <see cref="AskAsync"/>.
    /// </summary>
    public async Task<bool> ConfirmStopAsync(string title, string text, string yes, bool wasPlaying = false, CancellationToken cancel = default)
    {
        var playing = await PauseAsync() || wasPlaying;
        var ok = await Ask.ConfirmAsync(title, text, yes);
        if (cancel.IsCancellationRequested) return false;
        if (ok) { await _clock.StopAsync(); return true; }
        if (playing) await _clock.ResumeAsync();
        return false;
    }

    /// <summary>Pauses a run that's playing. True if it was playing (to carry on after).</summary>
    public async Task<bool> PauseAsync()
    {
        var playing = _clock.IsRunning && !_clock.IsPaused;
        if (playing) await _clock.PauseAsync();
        return playing;
    }

    private async Task EndAsync()
    {
        await _clock.StopAsync();
        _session.Clear();
    }
}
