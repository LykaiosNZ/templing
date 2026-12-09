using Templing.Models;

namespace Templing.Services;

/// <summary>
/// Which speed trainer the metronome uses, of three: a pinned one (a plan step's), else the user's with what's loaded's
/// Start and End laid over it (a piece's: <see cref="Opening.TrainTo"/>), else the user's own. Changes go to the one in
/// use, and only the user's own is ever saved. It holds no tempo: <see cref="MetronomeService"/> plays what it says.
/// </summary>
public sealed class TrainerChoice(SettingsService settings)
{
    private TrainingSettings? _pinned;
    /// <summary>
    /// While a source that opens with a trainer of its own is loaded: the user's trainer with its Start and End. Edits to
    /// it last until another source is loaded and are never saved, so a piece never rewrites the trainer you set up
    /// yourself. Switching it on or off still follows (and saves) yours.
    /// </summary>
    private TrainingSettings? _source;

    private ITrainingSettings Own => settings.Current.Metronome.Training;

    /// <summary>The trainer in use.</summary>
    public ITrainingSettings Current => _pinned ?? _source ?? Own;
    public bool Pinned => _pinned != null;

    /// <summary>Pins a trainer from outside (a plan step's), until <see cref="Unpin"/>.</summary>
    public void Pin(TrainingSettings training) => _pinned = training;

    /// <summary>Drops the pinned trainer: false when none was pinned.</summary>
    public bool Unpin()
    {
        if (_pinned == null) return false;
        _pinned = null;
        return true;
    }

    /// <summary>Something new is loaded, opening <paramref name="at"/>: its Start / goal over the user's trainer, if it has them.</summary>
    public void Opened(Opening at)
    {
        var own = Own;
        _source = at is { Tempo: { } from, TrainTo: { } to }
            ? new TrainingSettings
            {
                Enabled = own.Enabled, Mode = own.Mode, DurationSec = own.DurationSec, EveryBars = own.EveryBars, StopAtEnd = own.StopAtEnd,
                Start = Math.Round(from), End = Math.Round(to),
            }
            : null;
    }

    /// <summary>What's loaded opens again (an edit changed its tempo unit): a trainer it laid over the user's moves with it.</summary>
    public void Reopened(Opening at)
    {
        if (_source != null && at.Tempo is { } s) { _source.Start = Math.Round(s); _source.End = Math.Round(at.TrainTo ?? s); }
    }

    /// <summary>
    /// Changes the trainer in use: a pinned one, else a loaded piece's (never saved), else the user's own (saved).
    /// Switching it on or off also sets the user's own switch under a piece's.
    /// </summary>
    public void Change(Action<TrainingSettings> change)
    {
        if (_pinned != null) { change(_pinned); return; }
        if (_source == null) { settings.ChangeSoon(s => change(s.Metronome.Training)); return; }
        var wasOn = _source.Enabled;
        change(_source);
        if (_source.Enabled != wasOn) settings.ChangeSoon(s => s.Metronome.Training.Enabled = _source.Enabled);
    }

    /// <summary>A manual tempo change ends a ramp: the trainer in use is switched off.</summary>
    public void EndRamp()
    {
        if (!Current.Enabled) return;
        if (_pinned != null) _pinned.Enabled = false;
        else if (_source != null) _source.Enabled = false;
        else settings.ChangeSoon(s => s.Metronome.Training.Enabled = false);
    }
}
