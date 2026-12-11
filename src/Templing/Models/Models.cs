using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Templing.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PieceType { Exercise, RiffLick, Song, Other }

/// <summary>How progress on an piece is measured: absolute BPM, or percent of the original/target tempo.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TempoUnit { Bpm, Percent }

/// <summary>The tempo range, per unit: the one place it's set. Every tempo field, the slider, Set tempo and
/// <c>MetronomeService.SetValueAsync</c> take their limits from here.</summary>
public static class TempoLimits
{
    public const double MinBpm = 20, MaxBpm = 400;
    public const double MinPercent = 10, MaxPercent = 200;
    public static double Min(TempoUnit unit) => unit == TempoUnit.Percent ? MinPercent : MinBpm;
    public static double Max(TempoUnit unit) => unit == TempoUnit.Percent ? MaxPercent : MaxBpm;
}

public static class PieceTypeExt
{
    /// <summary>Display order: songs first.</summary>
    public static readonly PieceType[] Ordered = [PieceType.Song, PieceType.RiffLick, PieceType.Exercise, PieceType.Other];

    /// <summary>True when an piece is practised as separate parts (songs, or anything with several sections).</summary>
    public static bool HasParts(this Piece i) => i.Map.Sections.Count > 1;

}

/// <summary>
/// A section as something reads it: what the metronome plays is handed out as this, so it can only be changed through
/// the metronome (which sends the change on), never in place.
/// </summary>
public interface IReadOnlySection
{
    string Id { get; }
    string Name { get; }
    double Bpm { get; }
    int BeatsPerBar { get; }
    int BeatUnit { get; }
    int Subdivision { get; }
    int Bars { get; }
    IReadOnlyList<int[]>? ScoreBars { get; }
    bool FromScore { get; }
    int Length { get; }
    bool MixedMeter { get; }
    Section Clone();
}

/// <summary>A section of a piece (or a step in a custom metronome) with its own tempo and meter.</summary>
public class Section : IReadOnlySection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    /// <summary>Set by whoever creates it (a new piece's first section is "Main", in the app's language).</summary>
    public string Name { get; set; } = "";
    /// <summary>The section's reference tempo (the song tempo, or the target tempo for exercises).</summary>
    public double Bpm { get; set; } = 120;
    public int BeatsPerBar { get; set; } = 4;
    public int BeatUnit { get; set; } = 4;
    /// <summary>Clicks per beat (the division): in 4/4, 1 = 1/4, 2 = 1/8, 3 = 1/8t, 4 = 1/16. See <see cref="Division"/>.</summary>
    public int Subdivision { get; set; } = 1;
    /// <summary>Length in bars when playing through a sequence. 0 = loop until moved on.</summary>
    public int Bars { get; set; } = 0;

    /// <summary>
    /// Set when the section came from a score file: the score bars it covers, in play order
    /// (repeats expanded), each as [masterBarIndex, numerator, denominator]. The metronome follows
    /// these meters bar by bar and the tab view uses the indices to stay in sync.
    /// </summary>
    public List<int[]>? ScoreBars { get; set; }
    IReadOnlyList<int[]>? IReadOnlySection.ScoreBars => ScoreBars;

    public Section Clone() => (Section)MemberwiseClone();
    public bool FromScore => ScoreBars is { Count: > 0 };
    /// <summary>Length in bars (score-linked sections use their score bar count).</summary>
    public int Length => FromScore ? ScoreBars!.Count : Bars;
    public bool MixedMeter => FromScore && ScoreBars!.Any(b => b[1] != ScoreBars![0][1] || b[2] != ScoreBars[0][2]);

    /// <summary>
    /// Bottom numbers a time signature can have: note values. The engine would play anything (a beat is 4 ÷ unit
    /// quarter notes), but 7ths and the like aren't note values, and Guitar Pro never produces them.
    /// </summary>
    public static readonly int[] BeatUnits = [1, 2, 4, 8, 16, 32];

    // clicks per beat that make a note value: straight (1, 2, 4…) or triplet (3, 6, 12…)
    static readonly int[] AllDivisionCounts = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32];

    /// <summary>
    /// The clicks per beat a section can have on a beat of 1/<paramref name="beatUnit"/>, slowest first: straight up to
    /// 1/32, triplets up to 1/16t (the names are <c>ModelText</c>'s). <paramref name="current"/> is kept in the list even
    /// if it's outside that range (older data).
    /// </summary>
    public static IReadOnlyList<int> DivisionCounts(int beatUnit, int? current = null) =>
        AllDivisionCounts.Where(n => n == current || (n % 3 == 0 ? beatUnit * n / 3 * 2 <= 16 : beatUnit * n <= 32)).ToList();

    /// <summary>After a meter change: keep the division if it's still offered, else the nearest slower one.</summary>
    public void ClampDivision()
    {
        var options = DivisionCounts(BeatUnit);
        if (options.Contains(Subdivision)) return;
        Subdivision = options.LastOrDefault(n => n <= Subdivision) is var v and > 0 ? v : 1;
    }
}

/// <summary>
/// A tempo map: the sections a metronome plays, how it moves between them and its click. A piece, a custom metronome and
/// the free metronome each keep one; the metronome plays a copy.
/// </summary>
public class TempoMap
{
    /// <summary>Never empty, except the free metronome's before its first change.</summary>
    public List<Section> Sections { get; set; } = [new Section()];
    /// <summary>Play the sections in order (false: repeat the current one). The metronome only plays through more than one.</summary>
    public bool PlayThrough { get; set; } = true;
    /// <summary>Playing through: after the last section, start again from the first (false: stop there).</summary>
    public bool Loop { get; set; }
    /// <summary>Its own click (a <c>ClickSounds</c> id); null = the default from Settings.</summary>
    public string? Sound { get; set; }

    /// <summary>A copy, sections and all.</summary>
    public TempoMap Clone() => new() { Sections = Sections.Select(s => s.Clone()).ToList(), PlayThrough = PlayThrough, Loop = Loop, Sound = Sound };
}

public class Piece
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public PieceType Type { get; set; } = PieceType.Exercise;
    public TempoUnit Unit { get; set; } = TempoUnit.Bpm;
    /// <summary>Goal tempo in <see cref="Unit"/> (BPM, or percent of original tempo).</summary>
    public double? Goal { get; set; }
    /// <summary>
    /// Where the metronome opens for this piece, in <see cref="Unit"/>. Null: the slowest tempo of the last session
    /// (the low end of a "95–155" log), else the last tempo, else the section's tempo. Also the speed trainer's start.
    /// </summary>
    public double? StartTempo { get; set; }
    /// <summary>Its sections, playback and click. Playback is remembered from the last change; new pieces play through.</summary>
    public TempoMap Map { get; set; } = new();
    public string? Notes { get; set; }
    public string? Link { get; set; }
    /// <summary>Attached score file (Guitar Pro / MusicXML) stored in IndexedDB, used for the tab view.</summary>
    public string? ScoreFileId { get; set; }
    public string? ScoreFileName { get; set; }
    public int ScoreTrack { get; set; }
    public ScoreStave ScoreStave { get; set; } = ScoreStave.Tab;
    public bool Archived { get; set; }
    /// <summary>Starred: shown under Favourites on the Dashboard.</summary>
    public bool Favourite { get; set; }
    /// <summary>The <see cref="PieceGroup"/> it's in (one at most); null = no group. A deleted group leaves it null.</summary>
    public string? GroupId { get; set; }
    public DateTime Created { get; set; } = DateTime.Now;
}

/// <summary>A named, coloured group of pieces in the library (e.g. an artist or a set list). Shown in name order.</summary>
public class PieceGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>A <see cref="GroupColours"/> key. Anything else (an old or foreign backup) reads as the default.</summary>
    public string Colour { get; set; } = GroupColours.Default;
}

/// <summary>
/// The colours a group can have: a fixed palette that reads well in light and dark mode. Groups store the key, never a
/// colour value, so a backup from elsewhere can't put anything else into a style attribute.
/// </summary>
public static class GroupColours
{
    public const string Default = "blue";

    /// <summary>A colour of the palette; its name is <c>ModelText</c>'s.</summary>
    public record Colour(string Key, string Hex);

    public static readonly IReadOnlyList<Colour> All =
    [
        new("red", "#e5484d"),
        new("orange", "#f76b15"),
        new("amber", "#e2a336"),
        new("green", "#30a46c"),
        new("teal", "#12a594"),
        new("blue", "#0090ff"),
        new("indigo", "#3e63dd"),
        new("purple", "#8e4ec6"),
        new("pink", "#d6409f"),
        new("grey", "#8b8d98"),
    ];

    /// <summary>The colour for a key, the default's for an unknown one.</summary>
    public static string Hex(string? key) => (All.FirstOrDefault(c => c.Key == key) ?? All.First(c => c.Key == Default)).Hex;
}

public class PracticeLog
{
    /// <summary>A new log of <paramref name="piece"/> (on <paramref name="sectionId"/>), or of nothing yet, to fill in by hand.</summary>
    public static PracticeLog For(Piece? piece, DateTime today, string? sectionId = null) => new()
    {
        Date = today,
        PieceId = piece?.Id,
        PieceName = piece?.Name ?? "",
        Unit = piece?.Unit ?? TempoUnit.Bpm,
        SectionId = piece != null ? sectionId : null,
    };

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Date { get; set; } = DateTime.Today;
    public string? PieceId { get; set; }
    /// <summary>Name snapshot (also used for free-metronome sessions with no piece).</summary>
    public string PieceName { get; set; } = "";
    public string? SectionId { get; set; }
    public TempoUnit Unit { get; set; } = TempoUnit.Bpm;
    /// <summary>Lowest tempo for ranged sessions (e.g. a 65 - 145 warmup). Null for single values.</summary>
    public double? ValueMin { get; set; }
    /// <summary>Top tempo reached (bpm or %).</summary>
    public double? Value { get; set; }
    /// <summary>Active practice time in seconds (rests excluded). Null if not recorded.</summary>
    public int? DurationSec { get; set; }
    public string? Notes { get; set; }
    /// <summary>How the session felt, 1 (too easy, push the tempo) … 5 (too hard, slow down). Null = not rated.</summary>
    public int? Effort { get; set; }
    /// <summary>When the entry was first saved; orders entries within a day. Null for entries saved before this existed.</summary>
    public DateTime? Logged { get; set; }
    /// <summary>How it was logged: a <see cref="LogSource"/>. Saved in logs and backups, so the words never change.</summary>
    public LogSource Source { get; set; } = LogSource.Manual;
    /// <summary>The plan this was practised in: a session logged while the plan ran. Null outside a plan.</summary>
    public string? PlanId { get; set; }
    /// <summary>The plan's name when this was logged, shown once the plan is gone.</summary>
    public string? PlanName { get; set; }
}

/// <summary>
/// How a log was made (<see cref="PracticeLog.Source"/>). Saved in logs and backups as its JSON name ("manual"), so never
/// rename one, and a new one needs a backup format bump (older builds can't read it). Any other name reads as
/// <see cref="Manual"/> (<see cref="LogSourceConverter"/>), so a backup can never fail to restore over it.
/// </summary>
[JsonConverter(typeof(LogSourceConverter))]
public enum LogSource
{
    /// <summary>Typed in (the log dialog, from a piece, History or Stats).</summary>
    [JsonStringEnumMemberName("manual")] Manual,
    /// <summary>
    /// A practice session, the Metronome's or the Timer's: the name is older than the Timer, and it's saved in logs and
    /// backups, so it stays.
    /// </summary>
    [JsonStringEnumMemberName("metronome")] Metronome,
    /// <summary>A plan step's session.</summary>
    [JsonStringEnumMemberName("plan")] Plan,
    /// <summary>Imported by older versions (nothing writes it now, but old logs have it).</summary>
    [JsonStringEnumMemberName("import")] Import,
}

/// <summary>Reads and writes <see cref="LogSource"/> as its JSON name; a name it doesn't know (or none) reads as <see cref="LogSource.Manual"/>.</summary>
public sealed class LogSourceConverter() : TolerantEnumConverter<LogSource>(LogSource.Manual);

/// <summary>
/// How a piece's score is drawn (<see cref="Piece.ScoreStave"/>). Saved in pieces and backups as its JSON name ("tab"), so
/// never rename one, and a new one needs a backup format bump. Any other name reads as <see cref="Tab"/>.
/// </summary>
[JsonConverter(typeof(ScoreStaveConverter))]
public enum ScoreStave
{
    /// <summary>Tab only.</summary>
    [JsonStringEnumMemberName("tab")] Tab,
    /// <summary>Standard notation over tab.</summary>
    [JsonStringEnumMemberName("score")] Score,
}

/// <summary>Reads and writes <see cref="ScoreStave"/> as its JSON name; a name it doesn't know (or none) reads as <see cref="ScoreStave.Tab"/>.</summary>
public sealed class ScoreStaveConverter() : TolerantEnumConverter<ScoreStave>(ScoreStave.Tab);

/// <summary>
/// For a persisted enum: writes its JSON name, and reads a name it doesn't know (from a newer build or someone else's
/// backup), a null or a number as <paramref name="fallback"/>, so a backup never fails to restore over one value.
/// </summary>
public abstract class TolerantEnumConverter<T>(T fallback) : JsonConverter<T> where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) { reader.Skip(); return fallback; }
        return EnumJson.TryFromJsonName<T>(reader.GetString(), out var value) ? value : fallback;
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToJsonName());
}

public static class EnumJson
{
    /// <summary>
    /// The name JSON writes for <paramref name="value"/>: its [JsonStringEnumMemberName] ("countin"), else the member name.
    /// For CSS classes, tests and converters; never <c>ToString()</c>, which gives the member name ("CountIn").
    /// </summary>
    public static string ToJsonName<T>(this T value) where T : struct, Enum =>
        Names<T>.ByValue.TryGetValue(value, out var name) ? name : Serialize(value);

    /// <summary>The member whose JSON name is <paramref name="name"/>, if there is one.</summary>
    public static bool TryFromJsonName<T>(string? name, out T value) where T : struct, Enum =>
        Names<T>.ByName.TryGetValue(name ?? "", out value);

    // A converter in the options comes before one on the type, so TolerantEnumConverter can use this without recursing.
    static readonly JsonSerializerOptions Plain = new() { Converters = { new JsonStringEnumConverter() } };
    static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Plain).Trim('"');

    // Worked out once per enum: converters call these for every log read on start-up.
    static class Names<T> where T : struct, Enum
    {
        public static readonly Dictionary<T, string> ByValue = Enum.GetValues<T>().Distinct().ToDictionary(v => v, Serialize);
        public static readonly Dictionary<string, T> ByName = ByValue.ToDictionary(p => p.Value, p => p.Key);
    }
}

public static class Effort
{
    /// <summary>A level of the scale; its words are <c>ModelText</c>'s.</summary>
    public record Level(int Value, string Color);

    /// <summary>Green (too easy) → red (too hard). Mid-scale is the sweet spot.</summary>
    public static readonly Level[] Levels =
    [
        new(1, "#0ca30c"),
        new(2, "#7cb518"),
        new(3, "#eda100"),
        new(4, "#ec835a"),
        new(5, "#d03b3b"),
    ];

    public static Level? Get(int? v) => v is >= 1 and <= 5 ? Levels[v.Value - 1] : null;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StepMode { Metronome, Timer }

/// <summary>
/// One step of a practice plan, one of three kinds, each with only its own fields: practise a piece
/// (<see cref="PieceStep"/>), practise freely (<see cref="FreeStep"/>), or rest (<see cref="RestStep"/>). Stored with
/// its kind as <c>"Kind"</c> (<see cref="PlanStepConverter"/>). Read one with a <c>switch</c> over the three.
/// </summary>
[JsonConverter(typeof(PlanStepConverter))]
public union PlanStep(PieceStep, FreeStep, RestStep)
{
    public string Id => this switch { PieceStep s => s.Id, FreeStep s => s.Id, RestStep s => s.Id };

    /// <summary>How long the step takes, rests between rounds included, in seconds.</summary>
    public int TotalSec => this switch { PieceStep s => s.TotalSec, FreeStep s => s.TotalSec, RestStep s => s.DurationSec };

    /// <summary>A piece or free step's work intervals; null for a rest.</summary>
    public WorkStep? Work => this switch { PieceStep s => s, FreeStep s => s, RestStep => null };

    public bool IsRest => this is RestStep;
}

/// <summary>What a piece step and a free step share: rounds of work, with a rest between them.</summary>
public abstract class WorkStep
{
    public string Id { get; set; } = PlanSteps.NewId();
    /// <summary>Work seconds per round.</summary>
    public int WorkSec { get; set; } = 600;
    public int Rounds { get; set; } = 1;
    /// <summary>Rest between rounds, in seconds.</summary>
    public int RestSec { get; set; }

    /// <summary>The work time over every round, in seconds.</summary>
    [JsonIgnore]
    public int TotalWorkSec => WorkSec * Math.Max(1, Rounds);

    /// <summary>How long the step takes, rests between rounds included, in seconds.</summary>
    [JsonIgnore]
    public int TotalSec => TotalWorkSec + RestSec * Math.Max(0, Rounds - 1);
}

/// <summary>Practise a piece (or one of its sections) for a while, on the Metronome or the Timer.</summary>
public sealed class PieceStep : WorkStep
{
    /// <summary>The piece. Null only in plans from before a step had to have one: the plan can't be saved until it's picked.</summary>
    public string? PieceId { get; set; }
    /// <summary>Optional part/section of the piece to practise.</summary>
    public string? SectionId { get; set; }
    public StepMode Mode { get; set; } = StepMode.Metronome;

    // ---- tempo (metronome steps), in the piece's unit (bpm or %)
    /// <summary>Tempo to start at. Null = where the piece opens (its Start at, else the low end of the last session).</summary>
    public double? StartTempo { get; set; }
    /// <summary>Speed trainer for this step only (when <see cref="StepTrainer.Enabled"/>).</summary>
    public StepTrainer Trainer { get; set; } = new();

    /// <summary>The trainer as it plays in this step: Over time runs across the step's work time, and the step's end is what stops it.</summary>
    public TrainingSettings TrainerSettings() => new()
    {
        Enabled = Trainer.Enabled, Start = Trainer.Start, End = Trainer.End, Mode = Trainer.Mode, Steps = Trainer.Steps,
        EveryBars = Trainer.EveryBars, Increment = Trainer.Increment, DurationSec = TotalWorkSec, StopAtEnd = false,
    };
}

/// <summary>
/// Free practice: anything, on the Metronome or the Timer, with the step's intervals; the piece is chosen when it's
/// logged.
/// </summary>
public sealed class FreeStep : WorkStep;

/// <summary>A rest: a countdown on the Timer, never practice time.</summary>
public sealed class RestStep
{
    public string Id { get; set; } = PlanSteps.NewId();
    /// <summary>The rest's length, in seconds.</summary>
    public int DurationSec { get; set; } = 120;
}

/// <summary>
/// A piece step's speed trainer: the trainer settings it keeps (<see cref="TrainingSettings"/> without a length or a
/// stop, which come from the step: <see cref="PieceStep.TrainerSettings"/>).
/// </summary>
public class StepTrainer
{
    public StepTrainer Clone() => (StepTrainer)MemberwiseClone();
    public bool Enabled { get; set; }
    public double Start { get; set; } = 80;
    public double End { get; set; } = 120;
    public RampMode Mode { get; set; } = RampMode.OverTime;
    public int EveryBars { get; set; } = 4;
    /// <summary>Before Steps existed: "Change by" for Every N bars (see <see cref="TrainingSettings.Increment"/>).</summary>
    public double Increment { get; set; } = 2;
    /// <summary>How many equal jumps from Start to End. Null (old plans): derived, see <see cref="TrainingSettings.StepCount"/>.</summary>
    public int? Steps { get; set; }
}

public static class PlanSteps
{
    public static string NewId() => Guid.NewGuid().ToString("N")[..8];
}

/// <summary>
/// Reads and writes a <see cref="PlanStep"/> as its case's fields plus <c>"Kind"</c> ("Piece", "Free" or "Rest"),
/// which says which case it is. A row an older build wrote is brought to this shape first (<c>RowUpgrades.Plan</c>).
/// </summary>
public sealed class PlanStepConverter : JsonConverter<PlanStep>
{
    public override PlanStep Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (JsonNode.Parse(ref reader) is not JsonObject step) throw new JsonException("A plan step is an object.");
        var kind = step["Kind"] is JsonValue k && k.TryGetValue<string>(out var name) ? name : null;
        step.Remove("Kind");
        return kind switch
        {
            "Piece" => step.Deserialize<PieceStep>(options)!,
            "Free" => step.Deserialize<FreeStep>(options)!,
            "Rest" => step.Deserialize<RestStep>(options)!,
            _ => throw new JsonException($"Unknown plan step kind: {kind}"),
        };
    }

    public override void Write(Utf8JsonWriter writer, PlanStep value, JsonSerializerOptions options)
    {
        var (kind, fields) = value switch
        {
            PieceStep s => ("Piece", JsonSerializer.SerializeToElement(s, options)),
            FreeStep s => ("Free", JsonSerializer.SerializeToElement(s, options)),
            RestStep s => ("Rest", JsonSerializer.SerializeToElement(s, options)),
        };
        writer.WriteStartObject();
        writer.WriteString("Kind", kind);
        // the kind and id first, as people read it
        foreach (var field in fields.EnumerateObject().OrderBy(f => f.NameEquals("Id") ? 0 : 1)) field.WriteTo(writer);
        writer.WriteEndObject();
    }
}

/// <summary>An ordered practice routine (warm-up, exercises, songs…).</summary>
public class PracticePlan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<PlanStep> Steps { get; set; } = new();
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime? LastRun { get; set; }
    /// <summary>Starred: shown under Favourites on the Dashboard.</summary>
    public bool Favourite { get; set; }
    /// <summary>How long the plan takes, in seconds.</summary>
    [JsonIgnore]
    public int TotalSec => Steps.Sum(s => s.TotalSec);
}

/// <summary>A saved custom metronome (tempo map) that isn't tied to a library piece.</summary>
public class MetronomePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public TempoMap Map { get; set; } = new();
    public DateTime Created { get; set; } = DateTime.Now;
    /// <summary>Starred: listed under Favourites in the Metronome's source picker.</summary>
    public bool Favourite { get; set; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RampMode { OverTime, EveryNBars }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BeatDisplayStyle { Strip, Ring, Both }

/// <summary>How a segment fills: all at once on its click, or sweeping across until the next one.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BeatFill { OnClick, Sweep }

/// <summary>What the filled segments do when a bar starts: clear, fade out over the first beat, or (every other bar) empty as it plays.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NewBarStyle { Clear, Fade, EmptyOut }

/// <summary>How bold the pulse on each new bar is (<see cref="MetronomeSettings.BarPulse"/>): Strong is the original pulse.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PulseIntensity { Subtle, Medium, Strong }

// ---- Settings, and the read-only views of them that everything but SettingsService's changes gets.
// The classes are what's stored and backed up (with setters, for JSON); SettingsService.Current hands out the views, so
// a write that doesn't go through the service doesn't compile.

/// <summary>A speed trainer, read only (the user's own is in settings; a piece's or a plan step's is the metronome's).</summary>
public interface ITrainingSettings
{
    bool Enabled { get; }
    double Start { get; }
    double End { get; }
    RampMode Mode { get; }
    int DurationSec { get; }
    int EveryBars { get; }
    double Increment { get; }
    int? Steps { get; }
    int StepCount { get; }
    int MaxSteps { get; }
    IReadOnlyList<double> Levels();
    bool StopAtEnd { get; }
}

/// <summary>Work / rest intervals, read only.</summary>
public interface IIntervalSettings
{
    bool Enabled { get; }
    int WorkSec { get; }
    int RestSec { get; }
    int Rounds { get; }
    bool VoiceCues { get; }
}

/// <summary>The practice settings, read only. See <see cref="MetronomeSettings"/>.</summary>
public interface IMetronomeSettings
{
    bool CountIn { get; }
    int CountInBars { get; }
    string Sound { get; }
    bool AccentFirst { get; }
    bool Flash { get; }
    bool TempoSlider { get; }
    BeatDisplayStyle BeatDisplay { get; }
    BeatFill BeatFill { get; }
    NewBarStyle NewBar { get; }
    bool BarPulse { get; }
    PulseIntensity BarPulseIntensity { get; }
    bool MarkFirstBeat { get; }
    bool ShowSubdivisions { get; }
    bool ThinSubdivisions { get; }
    ITrainingSettings Training { get; }
    IIntervalSettings Interval { get; }
}

/// <summary>Custom theme colours, read only. See <see cref="CustomColours"/>.</summary>
public interface ICustomColours
{
    IReadOnlyDictionary<string, string> Light { get; }
    IReadOnlyDictionary<string, string> Dark { get; }
    IReadOnlyDictionary<string, string> For(bool dark);
}

/// <summary>The app's settings, read only (<c>SettingsService.Current</c>). See <see cref="AppSettings"/>.</summary>
public interface IAppSettings
{
    bool DarkMode { get; }
    bool NavFolded { get; }
    /// <summary>Volume for everything that sounds, 0–1.</summary>
    double Volume { get; }
    IMetronomeSettings Metronome { get; }
    /// <summary>The Timer page's countdown.</summary>
    IIntervalSettings Timer { get; }
    /// <summary>The free metronome's tempo map, as a copy: a <see cref="Section"/> can be changed in place.</summary>
    TempoMap CopyFreeMap();
    int WeeklyGoalMin { get; }
    bool LibraryList { get; }
    bool PlansList { get; }
    IReadOnlyList<IntervalPreset>? MetronomeIntervalPresets { get; }
    IReadOnlyList<IntervalPreset>? TimerIntervalPresets { get; }
    bool AutoLogPlanSteps { get; }
    bool AutoStartPlanSteps { get; }
    bool AutoStartPlanStepsOnSkip { get; }
    bool CompressBackups { get; }
    ICustomColours? Colours { get; }
    bool Analytics { get; }
    string? Language { get; }
}

public class TrainingSettings : ITrainingSettings
{
    public TrainingSettings Clone() => (TrainingSettings)MemberwiseClone();
    public bool Enabled { get; set; }
    public double Start { get; set; } = 80;
    public double End { get; set; } = 120;
    public RampMode Mode { get; set; } = RampMode.OverTime;
    /// <summary>Over time: how long the ramp takes, in seconds.</summary>
    public int DurationSec { get; set; } = 300;
    public int EveryBars { get; set; } = 4;
    /// <summary>Before Steps existed: "Change by" for Every N bars. Only used to derive <see cref="StepCount"/> for old settings.</summary>
    public double Increment { get; set; } = 2;
    /// <summary>How many equal jumps from Start to End. Null (old settings): derived, see <see cref="StepCount"/>.</summary>
    public int? Steps { get; set; }

    /// <summary>
    /// The number of jumps from Start to End. Unset, it's what the trainer did before Steps existed:
    /// Start–End ÷ Change by every N bars, or one bpm (or %) at a time over time.
    /// </summary>
    [JsonIgnore]
    public int StepCount => Math.Clamp(Steps ?? (Mode == RampMode.EveryNBars
        ? (int)Math.Ceiling(Math.Abs(End - Start) / Math.Max(0.5, Increment))
        : (int)Math.Round(Math.Abs(End - Start))), 1, MaxSteps);

    /// <summary>At most one step per whole bpm (or %), so no step is +0.</summary>
    [JsonIgnore]
    public int MaxSteps => Math.Max(1, (int)Math.Round(Math.Abs(End - Start)));

    /// <summary>
    /// The tempos played, Start first and End last (bpm or %), each a whole number. Rounding spreads the remainder,
    /// so the jumps differ by at most one: 128 → 150 in 4 steps is 128, 134, 139, 145, 150 (+6 +5 +6 +5).
    /// </summary>
    public IReadOnlyList<double> Levels()
    {
        var n = StepCount;
        return Enumerable.Range(0, n + 1)
            .Select(k => Math.Round(Start + (End - Start) * k / n, MidpointRounding.AwayFromZero))
            .ToList();
    }
    public bool StopAtEnd { get; set; }
}

public class IntervalSettings : IIntervalSettings
{
    public bool Enabled { get; set; }
    /// <summary>Seconds.</summary>
    public int WorkSec { get; set; } = 300;
    /// <summary>Seconds.</summary>
    public int RestSec { get; set; } = 60;
    public int Rounds { get; set; } = 2;
    public bool VoiceCues { get; set; } = true;
}

/// <summary>
/// A "Load preset" choice for intervals (Settings > Interval presets): work / rest seconds, rounds (0 = endless).
/// Immutable: an edit is a new preset (<c>with</c>), in a new list given to SettingsService.
/// </summary>
public record IntervalPreset
{
    public int WorkSec { get; init; } = 300;
    public int RestSec { get; init; }
    public int Rounds { get; init; } = 1;
}

/// <summary>The Metronome page's settings: count-in, click, accents, the beat display, its intervals and the speed trainer.</summary>
public class MetronomeSettings : IMetronomeSettings
{
    public bool CountIn { get; set; } = true;
    public int CountInBars { get; set; } = 1;
    /// <summary>The default click (a <c>ClickSounds</c> id); pieces and custom metronomes can pick their own. Unknown ids
    /// (the old synthesised "click", "wood", "beep") play <c>ClickSounds.Default</c>.</summary>
    public string Sound { get; set; } = "";
    /// <summary>A higher click on the first beat of each bar. Sound only: the beat display has <see cref="MarkFirstBeat"/>.</summary>
    public bool AccentFirst { get; set; } = true;
    /// <summary>The glow behind the tempo on each beat (stronger on beat 1 while <see cref="MarkFirstBeat"/> is on).</summary>
    public bool Flash { get; set; } = true;
    /// <summary>A slider under the tempo on the Metronome page (off: the buttons, Set tempo and the keys are enough).</summary>
    public bool TempoSlider { get; set; }

    // ---- beat display (Metronome page; js/beatdisplay.js)
    public BeatDisplayStyle BeatDisplay { get; set; } = BeatDisplayStyle.Strip;
    public BeatFill BeatFill { get; set; } = BeatFill.OnClick;
    public NewBarStyle NewBar { get; set; } = NewBarStyle.Clear;
    /// <summary>A ripple out from the strip or ring as each bar starts.</summary>
    public bool BarPulse { get; set; } = true;
    /// <summary>How bold the pulse is: brightness, line width and how far it spreads.</summary>
    public PulseIntensity BarPulseIntensity { get; set; } = PulseIntensity.Medium;
    /// <summary>Beat 1's empty segments are tinted, so you can see where the bar starts.</summary>
    public bool MarkFirstBeat { get; set; } = true;
    /// <summary>A segment per click; off, a segment per beat.</summary>
    public bool ShowSubdivisions { get; set; } = true;
    /// <summary>Segments between beats are drawn thinner (only while <see cref="ShowSubdivisions"/>).</summary>
    public bool ThinSubdivisions { get; set; }
    public TrainingSettings Training { get; set; } = new();
    public IntervalSettings Interval { get; set; } = new();

    ITrainingSettings IMetronomeSettings.Training => Training;
    IIntervalSettings IMetronomeSettings.Interval => Interval;
}

public class AppSettings : IAppSettings
{
    public string Id { get; set; } = "app";
    public bool DarkMode { get; set; } = true;
    /// <summary>The sidebar folded to its rail of icons (screens md and up; phones always start with it closed).</summary>
    public bool NavFolded { get; set; }
    /// <summary>Volume for everything that sounds, 0–1 (shown as 0–100%). The click samples peak at -1 dBFS, so this only turns
    /// them down (1 = the loudest without clipping). Older versions allowed up to 1.5, so it's clamped as it loads.</summary>
    public double Volume { get => _volume; set => _volume = Math.Clamp(value, 0, 1); }
    double _volume = 1;
    public MetronomeSettings Metronome { get; set; } = new();
    /// <summary>The Timer page's countdown (always on; separate from the metronome's intervals).</summary>
    public IntervalSettings Timer { get; set; } = new() { Enabled = true, WorkSec = 600, RestSec = 0, Rounds = 1 };
    /// <summary>
    /// The free metronome's tempo map: one section, empty until it's first changed (FreeSource starts it). Its click:
    /// null = <see cref="MetronomeSettings.Sound"/>.
    /// </summary>
    public TempoMap FreeMap { get; set; } = new() { Sections = [], PlayThrough = false };
    public int WeeklyGoalMin { get; set; } = 150;
    /// <summary>Library shows pieces as a list (rows) instead of cards.</summary>
    public bool LibraryList { get; set; }
    /// <summary>Plans shows plans as a list (rows) instead of cards.</summary>
    public bool PlansList { get; set; }
    /// <summary>The Metronome's interval presets; null = the built-in ones (IntervalPresets.Metronome).</summary>
    public List<IntervalPreset>? MetronomeIntervalPresets { get; set; }
    /// <summary>The Timer's countdown presets; null = the built-in ones (IntervalPresets.Timer).</summary>
    public List<IntervalPreset>? TimerIntervalPresets { get; set; }
    /// <summary>Plans: save each step's log automatically when it finishes instead of asking.</summary>
    public bool AutoLogPlanSteps { get; set; }
    /// <summary>Plans: start the next piece step as soon as the last step (or rest) is done, as rests always do.</summary>
    public bool AutoStartPlanSteps { get; set; }
    /// <summary>Plans: start a piece step straight away when Skip or Back moves to it.</summary>
    public bool AutoStartPlanStepsOnSkip { get; set; }
    /// <summary>Settings > Backup: export as gzip (.json.gz) instead of plain JSON. Restore reads either.</summary>
    public bool CompressBackups { get; set; }
    /// <summary>Custom theme colours; null = the built-in ones. See <c>Layout.ThemeColours</c> for the keys.</summary>
    public CustomColours? Colours { get; set; }
    /// <summary>Settings > Data: send anonymous usage stats (Umami page views and a few events, see <c>Services.Analytics</c>).</summary>
    public bool Analytics { get; set; } = true;
    /// <summary>
    /// Settings > Language: the language's code (<c>Languages.All</c>), or null for the device's. Read by the boot script
    /// in index.html, which starts Blazor in it; changing it reloads the app.
    /// </summary>
    public string? Language { get; set; }

    IMetronomeSettings IAppSettings.Metronome => Metronome;
    IIntervalSettings IAppSettings.Timer => Timer;
    TempoMap IAppSettings.CopyFreeMap() => FreeMap.Clone();
    IReadOnlyList<IntervalPreset>? IAppSettings.MetronomeIntervalPresets => MetronomeIntervalPresets;
    IReadOnlyList<IntervalPreset>? IAppSettings.TimerIntervalPresets => TimerIntervalPresets;
    ICustomColours? IAppSettings.Colours => Colours;
}

/// <summary>Colours the user picked, per mode: slot key (ThemeColours.Slots) → "#rrggbb". Slots not listed use the built-in colour.</summary>
public class CustomColours : ICustomColours
{
    public Dictionary<string, string> Light { get; set; } = new();
    public Dictionary<string, string> Dark { get; set; } = new();
    public Dictionary<string, string> For(bool dark) => dark ? Dark : Light;

    IReadOnlyDictionary<string, string> ICustomColours.Light => Light;
    IReadOnlyDictionary<string, string> ICustomColours.Dark => Dark;
    IReadOnlyDictionary<string, string> ICustomColours.For(bool dark) => For(dark);

    /// <summary>
    /// "#rrggbb" (or "#rrggbbaa"), the only form a colour may take. Colours are written into a style sheet
    /// (ThemeColours.Css), so anything else, from an old row or a restored backup, could break out of it.
    /// </summary>
    public static bool IsColour(string? value) => value != null && System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?$");

    /// <summary>Drops anything that isn't a colour (see <see cref="IsColour"/>). Run on every settings object that comes in.</summary>
    public void Clean()
    {
        foreach (var map in new[] { Light ??= new(), Dark ??= new() })
            foreach (var key in map.Where(kv => !IsColour(kv.Value)).Select(kv => kv.Key).ToList()) map.Remove(key);
    }
}
