using System.Text.Json;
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
    public static string Label(this PieceType t) => t switch
    {
        PieceType.Exercise => Strings.PieceType_Exercise,
        PieceType.RiffLick => Strings.PieceType_RiffLick,
        PieceType.Song => Strings.PieceType_Song,
        _ => Strings.PieceType_Other
    };

    public static string Icon(this PieceType t) => t switch
    {
        PieceType.Exercise => MudBlazor.Icons.Material.Rounded.FitnessCenter,
        PieceType.RiffLick => MudBlazor.Icons.Material.Rounded.Bolt,
        PieceType.Song => MudBlazor.Icons.Material.Rounded.LibraryMusic,
        _ => MudBlazor.Icons.Material.Rounded.MusicNote
    };

    /// <summary>Display order: songs first.</summary>
    public static readonly PieceType[] Ordered = [PieceType.Song, PieceType.RiffLick, PieceType.Exercise, PieceType.Other];

    /// <summary>True when an piece is practised as separate parts (songs, or anything with several sections).</summary>
    public static bool HasParts(this Piece i) => i.Sections.Count > 1;

    /// <summary>What follows a tempo: " bpm" or "%".</summary>
    public static string Suffix(this TempoUnit u) => u == TempoUnit.Percent ? Strings.Unit_PercentSuffix : Strings.Unit_BpmSuffix;

    /// <summary>Common song-part names offered as quick-add chips.</summary>
    public static string[] SongParts => Strings.Section_SongParts.Split('|');
}

/// <summary>A section of a piece (or a step in a custom metronome) with its own tempo and meter.</summary>
public class Section
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = Strings.Section_DefaultName;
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

    public Section Clone() => (Section)MemberwiseClone();
    public bool FromScore => ScoreBars is { Count: > 0 };
    /// <summary>Length in bars (score-linked sections use their score bar count).</summary>
    public int Length => FromScore ? ScoreBars!.Count : Bars;
    public bool MixedMeter => FromScore && ScoreBars!.Any(b => b[1] != ScoreBars![0][1] || b[2] != ScoreBars[0][2]);
    public string Meter => MixedMeter ? string.Format(Strings.Section_MeterMixed, $"{BeatsPerBar}/{BeatUnit}") : $"{BeatsPerBar}/{BeatUnit}";

    /// <summary>
    /// Bottom numbers a time signature can have: note values. The engine would play anything (a beat is 4 ÷ unit
    /// quarter notes), but 7ths and the like aren't note values, and Guitar Pro never produces them.
    /// </summary>
    public static readonly int[] BeatUnits = [1, 2, 4, 8, 16, 32];

    // clicks per beat that make a note value: straight (1, 2, 4…) or triplet (3, 6, 12…)
    static readonly int[] DivisionCounts = [1, 2, 3, 4, 6, 8, 12, 16, 24, 32];

    /// <summary>
    /// The division (what clicks) as a note value: clicks per beat on a beat of 1/<paramref name="beatUnit"/>.
    /// In 4/4: 1 → "1/4", 2 → "1/8", 3 → "1/8t", 4 → "1/16". In 6/8 the same counts read "1/8", "1/16", "1/16t"…
    /// </summary>
    public static string DivisionName(int subdivision, int beatUnit)
    {
        var sub = Math.Max(1, subdivision);
        if ((sub & (sub - 1)) == 0) return $"1/{beatUnit * sub}";
        if (sub % 3 == 0 && ((sub / 3) & (sub / 3 - 1)) == 0) return $"1/{beatUnit * sub / 3 * 2}t";
        return Strings.Section_PerBeat.Plural(sub);
    }

    /// <summary>
    /// Division options for a beat unit, slowest first: straight up to 1/32, triplets up to 1/16t.
    /// <paramref name="current"/> is kept in the list even if it's outside that range (older data).
    /// </summary>
    public static IReadOnlyList<(int Value, string Label)> Divisions(int beatUnit, int? current = null) =>
        DivisionCounts.Where(n => n == current || (n % 3 == 0 ? beatUnit * n / 3 * 2 <= 16 : beatUnit * n <= 32))
            .Select(n => (n, DivisionName(n, beatUnit))).ToList();

    /// <summary>This section's division as a note value ("1/8t").</summary>
    public string Division => DivisionName(Subdivision, BeatUnit);

    /// <summary>After a meter change: keep the division if it's still offered, else the nearest slower one.</summary>
    public void ClampDivision()
    {
        var options = Divisions(BeatUnit);
        if (options.Any(o => o.Value == Subdivision)) return;
        Subdivision = options.LastOrDefault(o => o.Value <= Subdivision).Value is var v and > 0 ? v : 1;
    }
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
    public List<Section> Sections { get; set; } = new() { new Section() };
    /// <summary>The metronome plays the sections in order (false: it loops the current one). Remembered from the last change; new pieces play through.</summary>
    public bool PlayThrough { get; set; } = true;
    /// <summary>When playing through: go back to the first section at the end (false: stop there).</summary>
    public bool Loop { get; set; }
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
    /// <summary>The metronome's click for this piece (a <c>ClickSounds</c> id); null = the default from Settings.</summary>
    public string? Sound { get; set; }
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

    public record Colour(string Key, string Hex)
    {
        /// <summary>The colour's name (a tooltip in the group editor).</summary>
        public string Label => Key switch
        {
            "red" => Strings.Colour_Red, "orange" => Strings.Colour_Orange, "amber" => Strings.Colour_Amber,
            "green" => Strings.Colour_Green, "teal" => Strings.Colour_Teal, "blue" => Strings.Colour_Blue,
            "indigo" => Strings.Colour_Indigo, "purple" => Strings.Colour_Purple, "pink" => Strings.Colour_Pink,
            _ => Strings.Colour_Grey,
        };
    }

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
    public static PracticeLog For(Piece? piece, string? sectionId = null) => new()
    {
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

    public string ValueText
    {
        get
        {
            if (Value is null) return "—";
            var suf = Unit == TempoUnit.Percent ? Strings.Unit_PercentSuffix : "";
            return ValueMin is { } min && min != Value ? $"{min:0}–{Value:0}{suf}" : $"{Value:0}{suf}";
        }
    }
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
    public record Level(int Value, string Color)
    {
        public string Label => Value switch
        {
            1 => Strings.Effort_TooEasy, 2 => Strings.Effort_Comfortable, 3 => Strings.Effort_JustRight,
            4 => Strings.Effort_Struggling, _ => Strings.Effort_TooHard,
        };
        public string Advice => Value switch
        {
            1 => Strings.Effort_TooEasyAdvice, 2 => Strings.Effort_ComfortableAdvice, 3 => Strings.Effort_JustRightAdvice,
            4 => Strings.Effort_StrugglingAdvice, _ => Strings.Effort_TooHardAdvice,
        };
    }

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
public enum PlanStepKind { Piece, Rest, Free }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StepMode { Metronome, Timer }

/// <summary>One step of a practice plan: practise a piece for a while, rest, or practise freely (anything, metronome or timer, the piece chosen when it's logged; only its intervals are set).</summary>
public class PlanStep
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public PlanStepKind Kind { get; set; } = PlanStepKind.Piece;
    public string? PieceId { get; set; }
    /// <summary>Optional part/section of the piece to practise.</summary>
    public string? SectionId { get; set; }
    public StepMode Mode { get; set; } = StepMode.Metronome;
    /// <summary>Work minutes per round (or rest length for rest steps).</summary>
    public double Minutes { get; set; } = 10;
    public int Rounds { get; set; } = 1;
    /// <summary>Rest between rounds, in minutes.</summary>
    public double RestMin { get; set; }

    // ---- tempo (metronome steps), in the piece's unit (bpm or %)
    /// <summary>Tempo to start at. Null = where the piece opens (its Start at, else the low end of the last session).</summary>
    public double? StartTempo { get; set; }
    /// <summary>
    /// Speed trainer for this step only: ramps from TrainerStart to TrainerEnd, spread over the step's work time or
    /// one jump every TrainerEveryBars bars, in TrainerSteps whole-number steps (null = one per bpm / %).
    /// </summary>
    public bool Trainer { get; set; }
    public double TrainerStart { get; set; } = 80;
    public double TrainerEnd { get; set; } = 120;
    public RampMode TrainerMode { get; set; } = RampMode.OverTime;
    public int? TrainerSteps { get; set; }
    public int TrainerEveryBars { get; set; } = 4;

    /// <summary>The step's trainer as trainer settings (Over time runs across the step's work time).</summary>
    public TrainingSettings TrainerSettings() => new()
    {
        Enabled = Trainer, Start = TrainerStart, End = TrainerEnd, Mode = TrainerMode, Steps = TrainerSteps,
        EveryBars = TrainerEveryBars, DurationMin = WorkMinutes, StopAtEnd = false,
    };

    public double WorkMinutes => Minutes * Math.Max(1, Rounds);

    public string TempoText(TempoUnit unit)
    {
        if (Kind != PlanStepKind.Piece || Mode != StepMode.Metronome) return "";
        var u = unit.Suffix();
        if (Trainer) return string.Format(Strings.PlanStep_Trainer, $"{TrainerStart:0}", $"{TrainerEnd:0}{u}")
            + (TrainerMode == RampMode.EveryNBars ? Strings.PlanStep_TrainerEveryBars.Plural(TrainerEveryBars) : "");
        return StartTempo is { } t ? string.Format(Strings.PlanStep_StartAt, $"{t:0}{u}") : "";
    }

    public double TotalMinutes => Kind == PlanStepKind.Rest ? Minutes : Minutes * Math.Max(1, Rounds) + RestMin * Math.Max(0, Rounds - 1);
    public string IntervalText => Kind == PlanStepKind.Rest ? string.Format(Strings.PlanStep_Rest, Dur(Minutes))
        : Rounds > 1 ? string.Format(Strings.PlanStep_Rounds, Rounds, Dur(Minutes)) + (RestMin > 0 ? string.Format(Strings.PlanStep_RoundRests, Dur(RestMin)) : "") : Dur(Minutes);

    static string Dur(double min) => Templing.Services.Stats.DurationMin(min);
}

/// <summary>An ordered practice routine (warm-up, exercises, songs…).</summary>
public class PracticePlan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = Strings.Plan_DefaultName;
    public List<PlanStep> Steps { get; set; } = new();
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime? LastRun { get; set; }
    /// <summary>Starred: shown under Favourites on the Dashboard.</summary>
    public bool Favourite { get; set; }
    public double TotalMinutes => Steps.Sum(s => s.TotalMinutes);
}

/// <summary>A saved custom metronome (tempo map) that isn't tied to a library piece.</summary>
public class MetronomePreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = Strings.Preset_DefaultName;
    public List<Section> Sections { get; set; } = new() { new Section() };
    public bool PlayThrough { get; set; } = true;
    /// <summary>When playing through: go back to the first section at the end (false: stop there).</summary>
    public bool Loop { get; set; }
    /// <summary>The click for this custom metronome (a <c>ClickSounds</c> id); null = the default from Settings.</summary>
    public string? Sound { get; set; }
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
    double DurationMin { get; }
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
    double WorkMin { get; }
    double RestMin { get; }
    int Rounds { get; }
    bool VoiceCues { get; }
}

/// <summary>The practice settings, read only. See <see cref="MetronomeSettings"/>.</summary>
public interface IMetronomeSettings
{
    bool CountIn { get; }
    int CountInBars { get; }
    double Volume { get; }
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
    IIntervalSettings Timer { get; }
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
    IMetronomeSettings Metronome { get; }
    /// <summary>The free metronome's tempo map, as a copy: a <see cref="Section"/> can be changed in place.</summary>
    List<Section> CopyFreeSections();
    bool FreePlayThrough { get; }
    string? FreeSound { get; }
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
    public bool Enabled { get; set; }
    public double Start { get; set; } = 80;
    public double End { get; set; } = 120;
    public RampMode Mode { get; set; } = RampMode.OverTime;
    public double DurationMin { get; set; } = 5;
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
    public double WorkMin { get; set; } = 5;
    public double RestMin { get; set; } = 1;
    public int Rounds { get; set; } = 2;
    public bool VoiceCues { get; set; } = true;
}

/// <summary>
/// A "Load preset" choice for intervals (Settings > Interval presets): work / rest minutes, rounds (0 = endless).
/// Immutable: an edit is a new preset (<c>with</c>), in a new list given to SettingsService.
/// </summary>
public record IntervalPreset
{
    public double WorkMin { get; init; } = 5;
    public double RestMin { get; init; }
    public int Rounds { get; init; } = 1;
}

/// <summary>
/// Practice settings. Most are the metronome's, but it also holds the app-wide volume (<see cref="Volume"/>, used by
/// SoundOutput) and the Timer's countdown (<see cref="Timer"/>): they were here before the Timer and the sound were
/// their own, and moving them would need a backup migration for nothing the user sees.
/// </summary>
public class MetronomeSettings : IMetronomeSettings
{
    public bool CountIn { get; set; } = true;
    public int CountInBars { get; set; } = 1;
    /// <summary>Volume, 0–1 (shown as 0–100%). The click samples peak at -1 dBFS, so this only turns them down
    /// (1 = the loudest without clipping). Older versions allowed up to 1.5, so saved settings and backups are clamped as they load.</summary>
    public double Volume { get => _volume; set => _volume = Math.Clamp(value, 0, 1); }
    double _volume = 1;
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
    /// <summary>The Timer page's countdown (always on; separate from the metronome's intervals).</summary>
    public IntervalSettings Timer { get; set; } = new() { Enabled = true, WorkMin = 10, RestMin = 0, Rounds = 1 };

    ITrainingSettings IMetronomeSettings.Training => Training;
    IIntervalSettings IMetronomeSettings.Interval => Interval;
    IIntervalSettings IMetronomeSettings.Timer => Timer;
}

public class AppSettings : IAppSettings
{
    public string Id { get; set; } = "app";
    public bool DarkMode { get; set; } = true;
    /// <summary>The sidebar folded to its rail of icons (screens md and up; phones always start with it closed).</summary>
    public bool NavFolded { get; set; }
    public MetronomeSettings Metronome { get; set; } = new();
    public List<Section> FreeSections { get; set; } = new() { new Section { Name = Strings.Metronome_FreeSectionName, Bpm = 100 } };
    public bool FreePlayThrough { get; set; }
    /// <summary>The free metronome's click (a <c>ClickSounds</c> id); null = <see cref="MetronomeSettings.Sound"/>.</summary>
    public string? FreeSound { get; set; }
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
    List<Section> IAppSettings.CopyFreeSections() => FreeSections.Select(s => s.Clone()).ToList();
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
