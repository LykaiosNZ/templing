using System.Text.Json;
using Microsoft.JSInterop;
using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The metronome: a click, at a tempo. Starting it starts the practice clock with its click track, which the clock plays
/// in its work phases (and its own intervals, if they're on). It plays a copy of the tempo map of what's loaded in the
/// <see cref="PracticeSession"/> (<see cref="PracticeSession.Current"/>: a piece's sections, a custom metronome's, or the
/// free metronome's one click) and hands back what changes for it to keep, never asking which it is. It holds the tempo,
/// the speed trainer, the click sound and the count-in, and it lives for the whole app.
/// Tempo is held as a factor over each section's reference BPM so tempo maps scale together.
/// Whoever controls it from outside (a plan step) can pin the trainer (<see cref="PinTrainingAsync"/>); it doesn't know who.
/// </summary>
public class MetronomeService : IAsyncDisposable
{
    private readonly IJSRuntime js;
    private readonly DataStore store;
    private readonly SettingsService settings;
    private readonly PracticeClock clock;
    private readonly PracticeSession session;
    private IJSObjectReference? _mod;
    /// <summary>The click track (metronome.js), handed to the clock to play.</summary>
    private IJSObjectReference? _track;
    private readonly TapTempo _taps = new();
    /// <summary>What plays: a copy of what's loaded's tempo map.</summary>
    private TempoMap _map;
    private IPracticeSource Source => session.Current;

    public MetronomeService(IJSRuntime js, DataStore store, SettingsService settings, PracticeClock clock, PracticeSession session)
    {
        this.js = js; this.store = store; this.settings = settings; this.clock = clock; this.session = session;
        _trainer = new TrainerChoice(settings);
        _map = Source.Map(); Unit = Source.Unit;
        session.Loaded += OnLoadedAsync;
        session.PieceEdited += AdoptAsync;
        session.Cleared += () => { SessionMax = null; SessionMin = null; };
        session.Building += DescribeLog;
        // the tempo range heard is part of the session, kept with it through a refresh
        session.Saving += row => { if (!session.TimeFromOther(this)) { row.TempoMin = SessionMin; row.TempoMax = SessionMax; } };
        session.Restored += row => { SessionMin = row.TempoMin; SessionMax = row.TempoMax; };
        clock.Updated += OnClockUpdated;
        clock.Changed += () => Changed?.Invoke();
    }

    /// <summary>The sections that play (never empty), read only: they change through the metronome (<see cref="ChangeMeterAsync"/>, <see cref="ReplaceSectionsAsync"/>).</summary>
    public IReadOnlyList<IReadOnlySection> Sections => _map.Sections;
    public bool PlayThrough => _map.PlayThrough;
    public bool Loop => _map.Loop;
    public int CurrentStep { get; private set; }
    public double Factor { get; private set; } = 1;
    /// <summary>The tempo unit: a piece's own (bpm or %), else bpm.</summary>
    public TempoUnit Unit { get; private set; }
    /// <summary>The user's metronome settings: read only, change them with <see cref="ChangeSettingsAsync"/>.</summary>
    public IMetronomeSettings Settings => settings.Current.Metronome;

    /// <summary>The loaded piece's, custom metronome's or free metronome's own click; null = the default from Settings.</summary>
    public string? SourceSound => _map.Sound;
    /// <summary>The click that plays (a <see cref="ClickSounds"/> id).</summary>
    public string Sound => ClickSounds.Resolve(SourceSound ?? Settings.Sound);
    /// <summary>What the click track reports while it plays (and where it got to, once it stops).</summary>
    public ClickState Click { get; private set; } = new();

    // ------------------------------------------------------------ the clock
    /// <summary>The interval plan the next run will use (pinned ones, or the user's settings).</summary>
    public Intervals EffectiveIntervals => clock.IntervalsFor(Own);
    private Intervals Own => Intervals.From(Settings.Interval, Settings.Interval.Enabled);
    /// <summary>How the metronome's runs of the clock go: its own intervals (when on) and cues.</summary>
    private ClockRun Run => ClockRun.Work(Own, Settings.Interval.VoiceCues);

    /// <summary>The metronome started the clock's run, and it's under way (playing or paused).</summary>
    public bool IsRunning => clock.IsRunning && clock.StartedBy == this;
    /// <summary>Paused mid-run: <see cref="IsRunning"/> stays true, and play resumes from where it was.</summary>
    public bool IsPaused => IsRunning && clock.IsPaused;

    // the tempo range heard in this session (it's logged with it)
    public double? SessionMax { get; private set; }
    public double? SessionMin { get; private set; }

    /// <summary>The speed trainer used for the next run: a pinned one (a plan step's), a loaded piece's, or the user's (<see cref="TrainerChoice"/>).</summary>
    public ITrainingSettings Training => _trainer.Current;
    private readonly TrainerChoice _trainer;
    public bool TrainingPinned => _trainer.Pinned;

    /// <summary>Pins the tempo from outside (a plan step): an optional start tempo and a trainer of its own (on or off), until unpinned.</summary>
    public async Task PinTrainingAsync(double? startValue, TrainingSettings training)
    {
        _trainer.Pin(training);
        if (training.Enabled) Factor = ToFactor(training.Start);
        else if (startValue is { } v) Factor = ToFactor(v);
        await PushConfig();
        Changed?.Invoke();
    }

    public async Task UnpinTrainingAsync()
    {
        if (!_trainer.Unpin()) return;
        await PushConfig();
        Changed?.Invoke();
    }

    public event Action? Changed;

    public IReadOnlySection RefSection => Sections[Math.Clamp(CurrentStep, 0, Sections.Count - 1)];
    /// <summary>The section sounding now (while running, the scheduler can already be a beat into the next one).</summary>
    public int PlayingStep => Math.Clamp(IsRunning ? Click.heardStep ?? Click.step : CurrentStep, 0, Sections.Count - 1);
    public IReadOnlySection PlayingSection => Sections[PlayingStep];

    /// <summary>The tempo value shown to the user, in <see cref="Unit"/>.</summary>
    public double Value => ToValue(IsRunning ? Click.factor : Factor);
    public double PlayingBpm => PlayingSection.Bpm * (IsRunning ? Click.factor : Factor);

    public double ToValue(double factor) => Unit == TempoUnit.Percent ? Math.Round(factor * 100, 1) : Math.Round(RefSection.Bpm * factor, 1);
    public double ToFactor(double value) => Unit == TempoUnit.Percent ? value / 100.0 : value / Math.Max(1, RefSection.Bpm);
    public double Min => TempoLimits.Min(Unit);
    public double Max => TempoLimits.Max(Unit);

    public async Task InitAsync()
    {
        if (_mod != null) return;
        await store.EnsureLoadedAsync();
        await clock.InitAsync();
        _mod = await js.InvokeAsync<IJSObjectReference>("import", "./js/metronome.js");
        _track = await _mod.InvokeAsync<IJSObjectReference>("clickTrack");
        Open();
        await PushConfig();
        Changed?.Invoke(); // listeners that rendered before init show the loaded tempo
    }

    /// <summary>
    /// Takes in an edited copy of what's loaded (a piece, saved from the piece dialog), even mid-run: its sections,
    /// playback and click. It stays on the same section (by id) and tempo; a new tempo unit opens it again where it would
    /// open (the old tempo means nothing in it).
    /// </summary>
    async Task AdoptAsync()
    {
        var oldUnit = Unit;
        var shown = ToValue(Factor);
        var stepId = Sections[Math.Clamp(IsRunning ? Click.step : CurrentStep, 0, Sections.Count - 1)].Id;
        _map = Source.Map(); Unit = Source.Unit;
        CurrentStep = Math.Max(0, _map.Sections.FindIndex(s => s.Id == stepId));
        if (Unit == oldUnit) Factor = ToFactor(shown);
        else
        {
            var at = Source.Open(_map, CurrentStep);
            Factor = at.Tempo is { } start ? ToFactor(start) : 1;
            _trainer.Reopened(at);
        }
        if (IsRunning && !Training.Enabled) Click.factor = Factor;
        await PushConfig();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ loading
    /// <summary>Sets up what's loaded: a copy of its tempo map, opened where it opens.</summary>
    private void Open()
    {
        _map = Source.Map(); Unit = Source.Unit;
        var at = Source.Open(_map);
        CurrentStep = Math.Clamp(at.Step, 0, _map.Sections.Count - 1);
        Factor = at.Tempo is { } start ? ToFactor(start) : 1;
        _trainer.Opened(at);
    }

    /// <summary>The session loaded something new.</summary>
    private async Task OnLoadedAsync()
    {
        Open();
        await PushConfig();
        Changed?.Invoke();
    }

    /// <summary>Switches the speed trainer on or off. With a piece loaded this also sets (and saves) the user's own switch.</summary>
    public Task SetTrainingEnabledAsync(bool on) => ChangeTrainingAsync(t => t.Enabled = on);

    /// <summary>
    /// Changes the trainer in use (<see cref="TrainerChoice.Change"/>): a pinned one (a plan step's), else a loaded piece's
    /// (never saved: the piece only lays its Start at / goal over the user's own), else the user's own, saved.
    /// </summary>
    public async Task ChangeTrainingAsync(Action<TrainingSettings> change)
    {
        _trainer.Change(change);
        await ApplyAsync();
    }

    /// <summary>Changes the user's metronome settings (saved) and sends them on.</summary>
    public async Task ChangeSettingsAsync(Action<MetronomeSettings> change)
    {
        settings.ChangeSoon(s => change(s.Metronome));
        await ApplyAsync();
    }

    /// <summary>
    /// Changes the meter and division of a lone section (the free metronome's): the division is kept valid for the beat,
    /// the change is sent on (and to the clock mid-run) and what's loaded keeps it.
    /// </summary>
    public Task ChangeMeterAsync(int beatsPerBar, int beatUnit, int subdivision)
    {
        if (_map.Sections is not [var section]) throw new InvalidOperationException("Only a lone section's meter is changed here: sections are changed with ReplaceSectionsAsync.");
        if (section.BeatsPerBar == beatsPerBar && section.BeatUnit == beatUnit && section.Subdivision == subdivision) return Task.CompletedTask;
        section.BeatsPerBar = beatsPerBar; section.BeatUnit = beatUnit; section.Subdivision = subdivision;
        section.ClampDivision();
        return ApplyAsync(sectionsChanged: true);
    }

    /// <summary>A manual tempo change mid-run ends a speed-trainer ramp.</summary>
    private void EndRamp()
    {
        if (IsRunning) _trainer.EndRamp();
    }

    /// <summary>
    /// Loads what a Metronome address opens (<see cref="PracticeSession.OpenAsync"/>), moving to the section it asks for
    /// on a piece that's loaded already. False if what it names has been deleted.
    /// </summary>
    public async Task<bool> OpenAsync(PracticeOpens? opens)
    {
        if (opens is OpensPiece { SectionId: { } sectionId } open && !session.WouldReplace(open)
            && store.GetPiece(open.PieceId) != null) // deleted while loaded: as any deleted piece's address
        {
            await SetStepAsync(Math.Max(0, _map.Sections.FindIndex(s => s.Id == sectionId)));
            return true;
        }
        return await session.OpenAsync(opens);
    }

    public Task LoadFreeAsync() => session.LoadFreeAsync();
    public Task LoadPresetAsync(MetronomePreset p) => session.LoadPresetAsync(p);

    /// <summary>
    /// Loads a piece into the session (the metronome sets itself up for it, <see cref="OnLoadedAsync"/>), on
    /// <paramref name="sectionId"/> if given; already loaded, it moves to that section.
    /// </summary>
    public async Task LoadPieceAsync(Piece piece, string? sectionId = null)
    {
        if (await session.LoadPieceAsync(piece, sectionId)) return;
        if (sectionId != null) await SetStepAsync(Math.Max(0, _map.Sections.FindIndex(s => s.Id == sectionId)));
    }

    /// <summary>Replace the tempo map of a custom metronome (persisted by saving the preset).</summary>
    public async Task ReplaceSectionsAsync(List<Section> sections, bool playThrough, bool loop)
    {
        await StopAsync();
        _map = new TempoMap { Sections = sections.Select(s => s.Clone()).ToList(), PlayThrough = playThrough, Loop = loop, Sound = _map.Sound }.ToPlay();
        if (CurrentStep >= Sections.Count) CurrentStep = Sections.Count - 1;
        await PushConfig();
        Changed?.Invoke();
    }

    /// <summary>
    /// How sections play: loop the current one, or play through in order (then stop, or <paramref name="loop"/> back to
    /// the first). Takes effect straight away, even mid-run. What's loaded keeps it its own way (a piece straight away, a
    /// custom metronome when saved), unless <paramref name="remember"/> is false (a plan step on one section).
    /// </summary>
    public async Task SetPlaybackAsync(bool playThrough, bool loop, bool remember = true)
    {
        _map.PlayThrough = playThrough && Sections.Count > 1; _map.Loop = loop;
        await PushConfig();
        if (remember) await Source.SaveAsync(_map, MapChange.Playback);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ transport
    /// <summary>Starts the click: the clock starts with the click track (and the metronome's intervals, unless they're pinned).</summary>
    public async Task StartAsync()
    {
        await PushConfig();
        await clock.StartAsync(Run, this, _track);
    }

    public Task StopAsync() => IsRunning ? clock.StopAsync() : Task.CompletedTask;

    /// <summary>The play button: starts, pauses, or resumes.</summary>
    public Task PlayPauseAsync() => clock.PlayPauseAsync(StartAsync);

    public async Task RestartSectionAsync()
    {
        if (_mod == null) return;
        if (!IsRunning) { await StartAsync(); return; }
        await _mod.InvokeVoidAsync("restartSection");
    }

    public async Task SetStepAsync(int i)
    {
        if (Sections.Count == 0) return;
        i = (i % Sections.Count + Sections.Count) % Sections.Count;
        // in BPM mode keep the *displayed* tempo relative to the new reference section's own tempo
        CurrentStep = i;
        await PushConfig();
        if (_mod != null) await _mod.InvokeVoidAsync("setStep", i);
        Changed?.Invoke();
    }

    public Task NextStepAsync() => SetStepAsync((IsRunning ? Click.step : CurrentStep) + 1);
    public Task PrevStepAsync() => SetStepAsync((IsRunning ? Click.step : CurrentStep) - 1);

    // ------------------------------------------------------------ tempo
    public async Task SetValueAsync(double value)
    {
        value = Math.Clamp(Math.Round(value), Min, Max);
        if (Source.TempoInSection && Sections.Count == 1)
        {
            // a single click (the free metronome, a one-section custom one): the tempo *is* the section's
            _map.Sections[0].Bpm = value; Factor = 1;
            await Source.SaveAsync(_map, MapChange.Sections);
        }
        else Factor = ToFactor(value);
        EndRamp();
        // the engine plays the new tempo straight away: show it now, not the old one until its next update
        // (which also made + and - step from a stale value when pressed quickly)
        if (IsRunning) Click.factor = Factor;
        await PushConfig();
        Changed?.Invoke();
    }

    public Task NudgeAsync(double delta) => SetValueAsync(Value + delta);

    /// <summary>A tap of the tap-tempo button: from the second, the tempo follows the taps.</summary>
    public async Task TapAsync()
    {
        if (_taps.Tap(DateTime.UtcNow) is not { } bpm) { Changed?.Invoke(); return; }
        // in bpm: the current section plays at the taps' tempo
        await SetValueAsync(Unit == TempoUnit.Percent ? bpm / RefSection.Bpm * 100 : bpm);
    }


    /// <summary>Every section at its own written tempo (×1). Mid-run it's a manual tempo change, so it ends a speed-trainer ramp.</summary>
    public async Task ResetFactorAsync()
    {
        Factor = 1;
        EndRamp();
        if (IsRunning) Click.factor = Factor;
        await PushConfig(); Changed?.Invoke();
    }

    // ------------------------------------------------------------ config
    /// <summary>
    /// What plays changed (the settings, the trainer, a lone section's meter): send it on, and with
    /// <paramref name="sectionsChanged"/> hand the sections to what's loaded to keep (the free metronome does).
    /// </summary>
    private async Task ApplyAsync(bool sectionsChanged = false)
    {
        if (CurrentStep >= Sections.Count) CurrentStep = Math.Max(0, Sections.Count - 1);
        await PushConfig();
        if (IsRunning) await clock.UpdateAsync(Run);
        if (sectionsChanged) await Source.SaveAsync(_map, MapChange.Sections);
        Changed?.Invoke();
    }

    private async Task PushConfig()
    {
        if (_mod == null) return;
        await _mod.InvokeVoidAsync("configure", EngineContract.Serialize(Config()));
    }

    /// <summary>What metronome.js is configured with, as things stand.</summary>
    private MetronomeConfig Config()
    {
        var s = Settings;
        var tr = Training;
        return new MetronomeConfig(
            Steps: _map.Sections.Select(x => new StepConfig(x.Bpm, x.BeatsPerBar, x.BeatUnit, x.Subdivision, x.Length, x.ScoreBars)).ToList(),
            PlayThrough: PlayThrough && Sections.Count > 1,
            Loop: Loop,
            Step: CurrentStep,
            Factor: Factor,
            CountIn: new CountInConfig(s.CountIn, s.CountInBars),
            Sound: Sound,
            AccentFirst: s.AccentFirst,
            Training: new TrainingConfig(
                Enabled: tr.Enabled,
                StartFactor: ToFactor(tr.Start),
                EndFactor: ToFactor(tr.End),
                Mode: tr.Mode.ToEngine(),
                DurationSec: tr.DurationSec,
                EveryBars: tr.EveryBars,
                Levels: tr.Levels().Select(ToFactor).ToList(),
                StopAtEnd: tr.StopAtEnd));
    }

    /// <summary>
    /// The click for what's loaded, saved with it straight away: the piece, the custom metronome or the free metronome.
    /// Null goes back to the default from Settings. A running metronome changes sound on its next click.
    /// </summary>
    public async Task SetSoundAsync(string? id)
    {
        _map.Sound = id;
        await Source.SaveAsync(_map, MapChange.Sound);
        await PushConfig();
        Changed?.Invoke();
    }

    /// <summary>Plays a bar of a click (hi, then three lo), <paramref name="id"/> or the one that plays now.</summary>
    public async Task PreviewSoundAsync(string? id = null)
    {
        if (_mod == null) return;
        await _mod.InvokeVoidAsync("previewSound", ClickSounds.Resolve(id ?? Sound));
    }

    // ------------------------------------------------------------ the clock's reports
    /// <summary>A state from the clock: when the metronome started the run, the click track's part of it.</summary>
    private void OnClockUpdated(ClockState s)
    {
        if (clock.StartedBy != this) return;
        if (s.track is { ValueKind: JsonValueKind.Object } t && t.Deserialize<ClickState>() is { } click) Click = click;
        if (s.running && s.phase == ClockPhase.Work)
        {
            var v = ToValue(Click.factor);
            SessionMax = SessionMax is null ? v : Math.Max(SessionMax.Value, v);
            SessionMin = SessionMin is null ? v : Math.Min(SessionMin.Value, v);
        }
        if (s.running) CurrentStep = Click.step;
        // keep showing where the ramp got to, as a factor only: the free metronome's saved tempo stays as you set it
        if (s.@event is ClockEvent.Stopped or ClockEvent.Finished && Training.Enabled) Factor = Click.factor;
        if (s.@event == ClockEvent.Finished && s.reason == FinishReason.End) CurrentStep = 0; // played through to the end: the next run starts from the top
    }

    /// <summary>
    /// A log of the session is being built: the tempo (the range heard, else the tempo it's set to) and the section.
    /// Not when the session's time came from someone else's runs (the Timer: no click, so no tempo to record).
    /// </summary>
    private void DescribeLog(PracticeLog log)
    {
        if (session.TimeFromOther(this)) return;
        var max = SessionMax ?? Value;
        var min = SessionMin;
        log.Unit = Unit;
        log.SectionId = Source.LogsSection && Sections.Count > 1 && !PlayThrough ? RefSection.Id : null;
        log.Value = Math.Round(max);
        log.ValueMin = min.HasValue && Math.Round(min.Value) < Math.Round(max) - 0.5 ? Math.Round(min.Value) : null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_track != null) await _track.DisposeAsync();
            if (_mod != null) await _mod.DisposeAsync();
        }
        catch (JSDisconnectedException) { }   // the page is going
    }
}
