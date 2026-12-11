using System.Text.Json.Serialization;
using Templing.Models;

namespace Templing.Services;

/// <summary>What's being practised: a piece, a custom metronome, or the free metronome.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PracticeSource>))]
public enum PracticeSource
{
    [JsonStringEnumMemberName("free")] Free,
    [JsonStringEnumMemberName("piece")] Piece,
    [JsonStringEnumMemberName("preset")] Preset,
}

/// <summary>
/// The practice session as it's kept in the session store (<see cref="SessionStore"/>), so a refresh, or a phone
/// browser dropping the tab, doesn't lose practice time that wasn't logged yet. Not backed up.
/// </summary>
public sealed class SavedPractice
{
    public string Id { get; set; } = PracticeSession.SavedKey;
    public PracticeSource Source { get; set; }
    /// <summary>The piece's or custom metronome's id (null for the free metronome).</summary>
    public string? SourceId { get; set; }
    public string? SectionId { get; set; }
    /// <summary>The practice time (seconds), counting the run that was playing when it was saved.</summary>
    public double Sec { get; set; }
    /// <summary>Who started the runs the time came from (<see cref="PracticeSession.TimeFrom"/>), by type name.</summary>
    public string? From { get; set; }
    /// <summary>The tempo range heard, which the metronome adds as it's saved (<see cref="PracticeSession.Saving"/>).</summary>
    public double? TempoMin { get; set; }
    public double? TempoMax { get; set; }
}

/// <summary>
/// The practice session: what's loaded (on the Metronome and the Timer alike) and the practice time on it since it was
/// loaded, logged or discarded, across runs of the clock. It builds the log for it; others add what they know as it's
/// built (<see cref="Building"/>: the metronome its tempo, a running plan itself). It knows nothing about either.
/// Its time is saved in the session store as it grows (<see cref="SavedPractice"/>), and taken back at start
/// (<see cref="RestoreAsync"/>), so a refresh or a dropped tab keeps it.
/// </summary>
public class PracticeSession
{
    private readonly PracticeClock _clock;
    private readonly DataStore _store;
    private readonly SettingsService _settings;
    private readonly SessionStore _saved;
    private readonly FireAndForget _fire;
    /// <summary>The session store's key for the saved session.</summary>
    public const string SavedKey = "practice";
    /// <summary>While the clock plays, the session is saved again once its time has grown this much (seconds): what a dropped tab can lose.</summary>
    public const double SaveEverySec = 10;

    public PracticeSession(PracticeClock clock, DataStore store, SettingsService settings, SessionStore saved, FireAndForget fire)
    {
        _clock = clock; _store = store; _settings = settings; _saved = saved; _fire = fire;
        Current = new FreeSource(settings);
        _clock.Banked += sec => { BankedSec += sec; _timeFrom = _clock.StartedBy; };
        _clock.Changed += SaveIfGrown; // after Banked, and after the metronome has heard the report (its tempo range)
        _store.Changed += OnStoreChanged;
    }

    public PracticeSource Source { get; private set; } = PracticeSource.Free;
    public Piece? Piece { get; private set; }
    /// <summary>The section of <see cref="Piece"/> it was loaded on, if one was asked for (a link to it, a plan step on it).</summary>
    public string? SectionId { get; private set; }
    public MetronomePreset? Preset { get; private set; }
    /// <summary>What's loaded, as the metronome plays it: its tempo map and how it keeps it.</summary>
    public IPracticeSource Current { get; private set; }

    public string Title => Source switch
    {
        PracticeSource.Piece => Piece?.Name ?? Strings.Common_Piece,
        PracticeSource.Preset => Preset?.Name ?? Strings.Metronome_Preset,
        _ => Strings.Nav_Metronome // free practice, on either page, as logs have always named it
    };

    /// <summary>Practice time banked from runs that have ended (seconds).</summary>
    public double BankedSec { get; private set; }
    /// <summary>Practice time so far (seconds), counting the run that's playing (a rest countdown isn't practice).</summary>
    public double ActiveSec => BankedSec + (_clock.IsRunning && !_clock.RestOnly ? _clock.State.active : 0);

    /// <summary>
    /// Who started the runs this session's practice time came from (as they told the clock), or null before any.
    /// Only one does, outside a plan: leaving the Metronome or the Timer page with practice not yet logged asks to log
    /// or discard it first (<c>PracticeGuard</c>). Lets each describe its own practice in the log, and leave others'
    /// alone. (A plan's free step can span both: the last to bank time is the one.)
    /// </summary>
    public object? TimeFrom => _timeFrom ?? (_clock.IsRunning && !_clock.RestOnly ? _clock.StartedBy : null);
    private object? _timeFrom;

    /// <summary>
    /// The session's practice time came from runs someone other than <paramref name="starter"/> started (as it told the
    /// clock). Also after a refresh, when the time came back from the session store (<see cref="RestoreAsync"/>).
    /// </summary>
    public bool TimeFromOther(object starter) =>
        TimeFrom is { } from && from != starter && !(from is RestoredFrom r && r.Name == starter.GetType().Name);

    /// <summary>Who the time came from, after a refresh: the starter's type name, as it was saved.</summary>
    private sealed record RestoredFrom(string Name);

    public event Action? Changed;
    /// <summary>Something new was loaded (the session has started again). Handlers set themselves up for it.</summary>
    public event Func<Task>? Loaded;
    /// <summary>The loaded piece was edited (a new copy, as the piece dialog saves it): <see cref="Piece"/> and <see cref="Current"/> are the new one.</summary>
    public event Func<Task>? PieceEdited;
    /// <summary>The session was logged or discarded: practice time starts again from nothing.</summary>
    public event Action? Cleared;
    /// <summary>A log of the session is being built: add what you know to it.</summary>
    public event Action<PracticeLog>? Building;
    /// <summary>The session is being saved (<see cref="SavedPractice"/>): add what you know to it.</summary>
    public event Action<SavedPractice>? Saving;
    /// <summary>A saved session was taken back after a refresh (<see cref="RestoreAsync"/>): take back what you added to it.</summary>
    public event Action<SavedPractice>? Restored;

    /// <summary>The loaded preset or piece was renamed: tell listeners (page title) to redraw.</summary>
    public void NotifyTitleChanged() => Changed?.Invoke();

    // ------------------------------------------------------------ loading
    /// <summary>
    /// Loading this (a piece's or custom metronome's id, or null for free) would start a new session, the time so far
    /// gone. False for what's loaded already (a piece's other section included).
    /// </summary>
    public bool WouldReplace(PracticeSource source, string? id) => source switch
    {
        PracticeSource.Piece => !(Source == PracticeSource.Piece && Piece?.Id == id),
        PracticeSource.Preset => !(Source == PracticeSource.Preset && Preset?.Id == id),
        _ => Source != PracticeSource.Free,
    };

    /// <summary>Opening an address that loads <paramref name="opens"/> would start a new session (the page as it is, null, doesn't).</summary>
    public bool WouldReplace(PracticeOpens? opens) => opens switch
    {
        null => false,
        OpensPiece p => WouldReplace(PracticeSource.Piece, p.PieceId),
        OpensPreset p => WouldReplace(PracticeSource.Preset, p.PresetId),
        OpensFree => WouldReplace(PracticeSource.Free, null),
    };

    /// <summary>What's loaded, as a practice page's address opens it.</summary>
    public PracticeOpens Opens => Source switch
    {
        PracticeSource.Piece when Piece != null => new OpensPiece(Piece.Id, SectionId),
        PracticeSource.Preset when Preset != null => new OpensPreset(Preset.Id),
        _ => new OpensFree(),
    };

    public Task<bool> LoadFreeAsync() =>
        Source == PracticeSource.Free ? Task.FromResult(false) : LoadAsync(PracticeSource.Free, null, null, null, new FreeSource(_settings));

    /// <summary>
    /// Loads a piece (stopping whatever plays), on <paramref name="sectionId"/> if given. False if it was loaded already:
    /// nothing changes, the section included (whoever's showing it moves to the section if they want to).
    /// </summary>
    public Task<bool> LoadPieceAsync(Piece piece, string? sectionId = null) =>
        Source == PracticeSource.Piece && Piece?.Id == piece.Id ? Task.FromResult(false)
            : LoadAsync(PracticeSource.Piece, piece, sectionId, null, new PieceSource(piece, sectionId, _store));

    /// <summary>
    /// What's loaded was just saved as a custom metronome (Save as): it carries on as that, the session's time and the
    /// run included, rather than loading it again.
    /// </summary>
    public void BecomePreset(MetronomePreset preset)
    {
        Source = PracticeSource.Preset; Piece = null; SectionId = null; Preset = preset;
        Current = new PresetSource(preset, _store);
        if (_savedSec > 0) Save(); // the time is the custom metronome's now
        Changed?.Invoke();
    }

    /// <summary>Loads a custom metronome (stopping whatever plays), even the one loaded already: it starts again as saved.</summary>
    public Task<bool> LoadPresetAsync(MetronomePreset preset) => LoadAsync(PracticeSource.Preset, null, null, preset, new PresetSource(preset, _store));

    private async Task<bool> LoadAsync(PracticeSource source, Piece? piece, string? sectionId, MetronomePreset? preset, IPracticeSource current)
    {
        await _clock.StopAsync();
        Source = source; Piece = piece; SectionId = sectionId; Preset = preset; Current = current;
        Clear();
        await Loaded.RaiseAsync();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Editing a piece saves a new copy (the piece dialog works on one), so the loaded piece would be the old one, and
    /// saving the playback or click from here would write the old copy back over the edit.
    /// </summary>
    private void OnStoreChanged() => _fire.Run(AdoptEditedPieceAsync);

    private async Task AdoptEditedPieceAsync()
    {
        if (Source != PracticeSource.Piece || Piece == null || _store.GetPiece(Piece.Id) is not { } fresh || ReferenceEquals(fresh, Piece)) return;
        Piece = fresh;
        Current = new PieceSource(fresh, SectionId, _store);
        await PieceEdited.RaiseAsync();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ the session
    /// <summary>Logged or discarded: the practice time starts again from nothing.</summary>
    public void Clear()
    {
        BankedSec = 0;
        _timeFrom = null;
        if (_savedSec > 0) Save();
        Cleared?.Invoke();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ kept through a refresh
    /// <summary>The practice time the saved session holds (0: none saved).</summary>
    private double _savedSec;

    /// <summary>
    /// On each report of the clock: save the session once its time has grown by <see cref="SaveEverySec"/> while the clock
    /// plays, and as soon as it has grown at all otherwise (a pause). Only growth: the time only drops when the session is
    /// cleared, which saves itself, and a run that finishes reports itself stopped a moment before it banks its time
    /// (clock.js waits for its last sound), which would save a dip.
    /// </summary>
    private void SaveIfGrown()
    {
        var playing = _clock.IsRunning && !_clock.IsPaused && !_clock.RestOnly;
        if (ActiveSec - _savedSec >= (playing ? SaveEverySec : 0.5)) Save();
    }

    /// <summary>
    /// Writes the session as it is now to the session store, or removes it once there's no practice time. Writes go out in
    /// the order they're made, and IndexedDB runs them in that order, so the last one made is what's kept.
    /// </summary>
    private void Save()
    {
        var sec = ActiveSec;
        if (sec < 1)
        {
            _savedSec = 0;
            _fire.Run(() => _saved.RemoveAsync(SavedKey));
            return;
        }
        _savedSec = sec;
        var row = new SavedPractice
        {
            Source = Source,
            SourceId = Piece?.Id ?? Preset?.Id,
            SectionId = SectionId,
            Sec = sec,
            From = TimeFrom switch { RestoredFrom r => r.Name, { } from => from.GetType().Name, null => null },
        };
        Saving?.Invoke(row);
        _fire.Run(() => _saved.PutAsync(row));
    }

    /// <summary>
    /// At start, before a running plan is taken back (which carries on with this): takes back the session saved before a
    /// refresh or a dropped tab, loaded as it was and with its practice time (the run that was playing is stopped, its
    /// time as last saved). Nothing if what it was on has been deleted since.
    /// </summary>
    public async Task RestoreAsync()
    {
        var row = await _saved.GetAsync<SavedPractice>(SavedKey);
        if (row is not { Sec: >= 1 }) return;
        var load = row.Source switch
        {
            PracticeSource.Piece => _store.GetPiece(row.SourceId) is { } piece ? LoadPieceAsync(piece, row.SectionId) : null,
            PracticeSource.Preset => _store.Presets.FirstOrDefault(p => p.Id == row.SourceId) is { } preset ? LoadPresetAsync(preset) : null,
            _ => LoadFreeAsync(),
        };
        if (load == null) { await _saved.RemoveAsync(SavedKey); return; }
        await load;
        BankedSec = _savedSec = row.Sec;
        _timeFrom = row.From is { } from ? new RestoredFrom(from) : null;
        Restored?.Invoke(row);
        Changed?.Invoke();
    }

    /// <summary>A log of the session so far, for the log dialog (or saved as it is).</summary>
    public PracticeLog BuildLog()
    {
        var piece = Source == PracticeSource.Piece ? Piece : null;
        var log = new PracticeLog
        {
            Date = DateTime.Today,
            PieceId = piece?.Id,
            PieceName = piece?.Name ?? Preset?.Name ?? Strings.Nav_Metronome,
            Unit = piece?.Unit ?? TempoUnit.Bpm,
            DurationSec = Stats.WholeSeconds(ActiveSec), // as the app bar's clock shows it
            Source = LogSource.Metronome,
        };
        Building?.Invoke(log);
        return log;
    }
}
