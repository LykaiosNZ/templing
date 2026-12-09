using System.Text.Json;
using System.Text.Json.Serialization;
using Templing.Models;

namespace Templing.Services;

// What .NET and the practice engine (wwwroot/js/clock.js and metronome.js) say to each other: the words in the clock's
// reports, and the settings each module is configured with. The JS side has the same words in js/contract.js.
//
// tests/contracts/engine.json holds both sides' copy of the contract, and both test suites check it:
//   - EngineContractTests (C#): these enums, the report classes (ClockState, ClickState, TrainingNext) and the
//     config records below, serialised, match it;
//   - engine-contract.test.js (JS): js/contract.js matches it, what the clock reports has exactly those fields, and
//     metronome.test.js plays its sample configs.
// Changing a word or a field here means changing the fixture, which the JS tests then hold the JS to (and the reverse).

// Each set of words is an enum, written as its JSON name ([JsonStringEnumMemberName]), so only those words can be held,
// and a report with any other word fails as it's read rather than quietly matching nothing.

/// <summary>The clock's phase (<see cref="ClockState.phase"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClockPhase>))]
public enum ClockPhase
{
    [JsonStringEnumMemberName("stopped")] Stopped,
    [JsonStringEnumMemberName("work")] Work,
    [JsonStringEnumMemberName("rest")] Rest,
    /// <summary>The track's lead-in (the metronome's count-in): not practice time.</summary>
    [JsonStringEnumMemberName("countin")] CountIn,
}

/// <summary>Why the clock reported (<see cref="ClockState.event"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ClockEvent>))]
public enum ClockEvent
{
    [JsonStringEnumMemberName("started")] Started,
    /// <summary>Something changed mid-run (and every half second or so while it plays).</summary>
    [JsonStringEnumMemberName("state")] State,
    /// <summary>Stopped by hand. The only event that means a manual stop: the clock reports running = false just before <see cref="Finished"/> too.</summary>
    [JsonStringEnumMemberName("stopped")] Stopped,
    /// <summary>The run ended on its own, for a <see cref="FinishReason"/>.</summary>
    [JsonStringEnumMemberName("finished")] Finished,
}

/// <summary>Why a run finished on its own (<see cref="ClockState.reason"/>, <see cref="PracticeClock.Finished"/>).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<FinishReason>))]
public enum FinishReason
{
    /// <summary>Its intervals ran out (the last work block ended).</summary>
    [JsonStringEnumMemberName("interval")] Interval,
    /// <summary>The metronome's speed trainer reached its goal, with Stop at end on.</summary>
    [JsonStringEnumMemberName("training")] Training,
    /// <summary>The track played through to its end (the last section of a play-through without loop).</summary>
    [JsonStringEnumMemberName("end")] End,
    /// <summary>A rest-only run's rest was up.</summary>
    [JsonStringEnumMemberName("rest")] Rest,
}

/// <summary>How the speed trainer steps (<see cref="TrainingConfig.Mode"/>), as metronome.js reads it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TrainingMode>))]
public enum TrainingMode
{
    [JsonStringEnumMemberName("time")] Time,
    [JsonStringEnumMemberName("bars")] Bars,
}

/// <summary>clock.js's <c>configure</c>: how the run goes.</summary>
public sealed record ClockConfig(double RestFirstSec, bool RestOnly, bool HoldAtEnd, IntervalConfig Interval);

/// <summary>The run's work / rest blocks (<see cref="Intervals"/>) and whether it sounds cues.</summary>
public sealed record IntervalConfig(bool Enabled, double WorkSec, double RestSec, int Rounds, bool Cues);

/// <summary>metronome.js's <c>configure</c>: the click track's tempo map, tempo, count-in, sound and trainer.</summary>
public sealed record MetronomeConfig(
    IReadOnlyList<StepConfig> Steps, bool PlayThrough, bool Loop, int Step, double Factor,
    CountInConfig CountIn, string Sound, bool AccentFirst, TrainingConfig Training);

/// <summary>One section of the tempo map. <see cref="Bars"/> is its length (score-linked: its score bar count).</summary>
public sealed record StepConfig(double Bpm, int BeatsPerBar, int BeatUnit, int Subdivision, int Bars, List<int[]>? ScoreBars);

public sealed record CountInConfig(bool Enabled, int Bars);

/// <summary>The speed trainer, in tempo factors. <see cref="Levels"/>: the factors it plays in turn, start first and end last.</summary>
public sealed record TrainingConfig(
    bool Enabled, double StartFactor, double EndFactor, TrainingMode Mode, double DurationSec, int EveryBars,
    IReadOnlyList<double> Levels, bool StopAtEnd);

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
                 : Format.Clock(Math.Ceiling(sec ?? 0));
        return string.Format(Strings.Trainer_Next, step, when);
    }
}

public static class EngineContract
{
    /// <summary>How configs are written for JS: camelCase names, nulls kept.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Serialize<T>(T config) => JsonSerializer.Serialize(config, Json);

    /// <summary>The trainer mode the engine plays for a <see cref="RampMode"/>.</summary>
    public static TrainingMode ToEngine(this RampMode mode) => mode == RampMode.EveryNBars ? TrainingMode.Bars : TrainingMode.Time;
}
