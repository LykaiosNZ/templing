using System.Text.Json;
using Microsoft.JSInterop;
using Templing.Models;

namespace Templing.Services;

/// <summary>What the metronome's click track reports with each clock state (metronome.js: the track's snapshot).</summary>
public class ClickState
{
    /// <summary>The section the scheduler is on (it runs ahead of what's heard): the one the app keeps as current.</summary>
    public int step { get; set; }
    /// <summary>The section sounding now, for display. <see cref="bar"/>, <see cref="beats"/> and <see cref="unit"/> are what's sounding too.</summary>
    public int? heardStep { get; set; }
    public int bar { get; set; }
    public double factor { get; set; } = 1;
    /// <summary>The count-in's countdown, while it plays.</summary>
    public int? count { get; set; }
    public int beats { get; set; } = 4;
    public int unit { get; set; } = 4;
    public int barInPart { get; set; }
    public double? trainingProgress { get; set; }
    public TrainingNext? trainingNext { get; set; }
}

public class TrainingNext
{
    public int? bars { get; set; }
    public int? beats { get; set; }
    public double? sec { get; set; }
    /// <summary>The level the change lands on: an index into <see cref="TrainingSettings.Levels"/>. Over time, it can skip levels when they're shorter than a bar.</summary>
    public int? level { get; set; }

    /// <summary>The speed trainer's next step, as the Metronome shows it while it ramps: "+5 bpm in 4 bars".</summary>
    /// <param name="training">The trainer that's ramping.</param>
    /// <param name="unit">The tempo unit (a % piece's steps are in %).</param>
    /// <param name="current">The tempo now, in <paramref name="unit"/>.</param>
    public string Describe(ITrainingSettings training, TempoUnit unit, double current)
    {
        var u = unit == TempoUnit.Percent ? Strings.Unit_PercentSuffix : "";
        var up = training.End >= training.Start;
        // steps are whole numbers but not all the same size (+5, +6, +5…), and over time a bar line can take several at
        // once when they're shorter than a bar: the engine says which level comes next
        var cur = Math.Round(current);
        var levels = training.Levels();
        var next = level is int li && li >= 0 && li < levels.Count ? levels[li]
                 : levels.FirstOrDefault(l => up ? l > cur : l < cur, cur);
        var step = $"{(up ? "+" : "−")}{Math.Abs(next - cur):0}{u}";
        var when = bars is int b && b > 1 ? Strings.Common_Bars.Plural(b)
                 : beats is int bt ? Strings.Trainer_Beats.Plural(bt)
                 : Stats.Clock(Math.Ceiling(sec ?? 0));
        return string.Format(Strings.Trainer_Next, step, when);
    }
}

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
        _map = Source.Map();
        session.Loaded += OnLoadedAsync;
        session.PieceEdited += AdoptAsync;
        session.Cleared += () => { SessionMax = null; SessionMin = null; };
        session.Building += DescribeLog;
        clock.Updated += OnClockUpdated;
        clock.Changed += () => Changed?.Invoke();
    }

    /// <summary>The sections that play (never empty). The free metronome's one is edited in place (then <see cref="ApplyAsync"/>).</summary>
    public IReadOnlyList<Section> Sections => _map.Sections;
    public bool PlayThrough => _map.PlayThrough;
    public bool Loop => _map.Loop;
    public int CurrentStep { get; private set; }
    public double Factor { get; private set; } = 1;
    /// <summary>The tempo unit: a piece's own (bpm or %), else bpm.</summary>
    public TempoUnit Unit => _map.Unit;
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

    /// <summary>
    /// Speed trainer used for the next run: a pinned one (a plan step's), else the user's with what's loaded's Start/End
    /// laid over them (a piece's: <see cref="_sourceTraining"/>), else the user's.
    /// </summary>
    public ITrainingSettings Training => _pinnedTraining ?? _sourceTraining ?? Settings.Training;
    private TrainingSettings? _pinnedTraining;
    /// <summary>
    /// While a source that opens with a trainer of its own is loaded (<see cref="Opening.TrainTo"/>: a piece): the user's
    /// trainer settings with its Start and End. Edits to it last until another source is loaded and are never saved, so
    /// a piece never rewrites the trainer you set up yourself. Switching it on or off still follows (and saves) yours.
    /// </summary>
    private TrainingSettings? _sourceTraining;
    public bool TrainingPinned => _pinnedTraining != null;

    /// <summary>Pins the tempo from outside (a plan step): an optional start tempo and a trainer of its own (on or off), until unpinned.</summary>
    public async Task PinTrainingAsync(double? startValue, TrainingSettings training)
    {
        _pinnedTraining = training;
        if (training.Enabled) Factor = ToFactor(training.Start);
        else if (startValue is { } v) Factor = ToFactor(v);
        await PushConfig();
        Changed?.Invoke();
    }

    public async Task UnpinTrainingAsync()
    {
        if (_pinnedTraining == null) return;
        _pinnedTraining = null;
        await PushConfig();
        Changed?.Invoke();
    }

    public event Action? Changed;

    public Section RefSection => Sections[Math.Clamp(CurrentStep, 0, Sections.Count - 1)];
    /// <summary>The section sounding now (while running, the scheduler can already be a beat into the next one).</summary>
    public int PlayingStep => Math.Clamp(IsRunning ? Click.heardStep ?? Click.step : CurrentStep, 0, Sections.Count - 1);
    public Section PlayingSection => Sections[PlayingStep];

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
        _map = Source.Map();
        CurrentStep = Math.Max(0, _map.Sections.FindIndex(s => s.Id == stepId));
        if (Unit == oldUnit) Factor = ToFactor(shown);
        else
        {
            var at = Source.Open(_map, CurrentStep);
            Factor = at.Tempo is { } start ? ToFactor(start) : 1;
            if (_sourceTraining != null && at.Tempo is { } s) { _sourceTraining.Start = Math.Round(s); _sourceTraining.End = Math.Round(at.TrainTo ?? s); }
        }
        if (IsRunning && !Training.Enabled) Click.factor = Factor;
        await PushConfig();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------ loading
    /// <summary>Sets up what's loaded: a copy of its tempo map, opened where it opens.</summary>
    private void Open()
    {
        _map = Source.Map();
        var at = Source.Open(_map);
        CurrentStep = Math.Clamp(at.Step, 0, _map.Sections.Count - 1);
        Factor = at.Tempo is { } start ? ToFactor(start) : 1;
        var own = Settings.Training;
        _sourceTraining = at is { Tempo: { } from, TrainTo: { } to }
            ? new TrainingSettings
            {
                Enabled = own.Enabled, Mode = own.Mode, DurationMin = own.DurationMin, EveryBars = own.EveryBars, StopAtEnd = own.StopAtEnd,
                Start = Math.Round(from), End = Math.Round(to),
            }
            : null;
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
    /// Changes the trainer in use: a pinned one (a plan step's), else a loaded piece's (never saved: the piece only
    /// lays its Start at / goal over the user's own), else the user's own, saved. Switching it on or off also sets the
    /// user's own switch under a piece's.
    /// </summary>
    public async Task ChangeTrainingAsync(Action<TrainingSettings> change)
    {
        if (_pinnedTraining != null) change(_pinnedTraining);
        else
        {
            var wasOn = Training.Enabled;
            if (_sourceTraining != null) change(_sourceTraining);
            if (_sourceTraining == null) settings.ChangeSoon(s => change(s.Metronome.Training));
            else if (_sourceTraining.Enabled != wasOn) settings.ChangeSoon(s => s.Metronome.Training.Enabled = _sourceTraining.Enabled);
        }
        await ApplyAsync();
    }

    /// <summary>Changes the user's metronome settings (saved) and sends them on.</summary>
    public async Task ChangeSettingsAsync(Action<MetronomeSettings> change)
    {
        settings.ChangeSoon(s => change(s.Metronome));
        await ApplyAsync();
    }

    /// <summary>A manual tempo change mid-run ends a speed-trainer ramp.</summary>
    private void EndRamp()
    {
        if (!Training.Enabled || !IsRunning) return;
        if (_pinnedTraining != null) _pinnedTraining.Enabled = false;
        else if (_sourceTraining != null) _sourceTraining.Enabled = false;
        else settings.ChangeSoon(s => s.Metronome.Training.Enabled = false);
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
        _map = TempoMap.Of(sections, playThrough, loop, _map.Sound, _map.Unit);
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
            Sections[0].Bpm = value; Factor = 1;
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
    /// What plays changed (the settings, the trainer, the free metronome's meter): send it on, and hand the sections to
    /// what's loaded to keep (the free metronome does) unless <paramref name="persist"/> is false.
    /// </summary>
    public async Task ApplyAsync(bool persist = true)
    {
        if (CurrentStep >= Sections.Count) CurrentStep = Math.Max(0, Sections.Count - 1);
        await PushConfig();
        if (IsRunning) await clock.UpdateAsync(Run);
        if (persist) await Source.SaveAsync(_map, MapChange.Sections);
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
            Steps: Sections.Select(x => new StepConfig(x.Bpm, x.BeatsPerBar, x.BeatUnit, x.Subdivision, x.Length, x.ScoreBars)).ToList(),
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
                DurationSec: tr.DurationMin * 60,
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
        if (session.TimeFrom is { } from && from != this) return;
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
        catch { }
    }
}
