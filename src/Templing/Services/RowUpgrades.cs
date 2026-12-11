using System.Text.Json.Nodes;

namespace Templing.Services;

/// <summary>
/// Brings a stored row written by an older build up to the current shape, on the raw JSON (the models only know the
/// current shape). The same upgrades run on IndexedDB rows as they load (<see cref="DataStore"/>, which writes the
/// upgraded rows back) and on an old backup's rows (<see cref="Backup.Migrations"/>), so data in either place reads
/// the same. Each one is safe on a row that's already current, and says whether it changed anything.
/// </summary>
public static class RowUpgrades
{
    /// <summary>
    /// A plan (backup format 7): each step's speed trainer was flat fields on the step (<c>Trainer</c> a bool, then
    /// <c>TrainerStart</c>, <c>TrainerEnd</c>, <c>TrainerMode</c>, <c>TrainerSteps</c>, <c>TrainerEveryBars</c>); it's
    /// now one <c>Trainer</c> object with the trainer settings' own names. Its times (<c>Minutes</c>, <c>RestMin</c>) are
    /// whole seconds (<c>WorkSec</c>, <c>RestSec</c>).
    /// A plan (backup format 8): every step had every kind's fields. A rest's length is <c>DurationSec</c> (it was
    /// <c>WorkSec</c>), and a step keeps only its own kind's fields (<see cref="PlanStep"/>); a step's trainer has no
    /// length or stop, which come from the step.
    /// </summary>
    public static bool Plan(JsonObject plan)
    {
        var changed = plan.Remove("TotalMinutes"); // worked out, never read: written out by mistake
        if (plan["Steps"] is JsonArray steps)
            foreach (var step in steps.OfType<JsonObject>()) changed |= Step(step);
        return changed;
    }

    /// <summary>The running plan (<see cref="PlanRunner"/>, in the session store): a plan edited for this run is kept whole.</summary>
    public static bool PlanRun(JsonObject run) => run["Edited"] is JsonObject plan && Plan(plan);

    static readonly (string Old, string New)[] TrainerFields =
        [("TrainerStart", "Start"), ("TrainerEnd", "End"), ("TrainerMode", "Mode"), ("TrainerSteps", "Steps"), ("TrainerEveryBars", "EveryBars")];

    static bool Step(JsonObject step) => Fields(step) | OwnKind(step);

    // what a piece step doesn't have, and what a free step doesn't have on top of that
    static readonly string[] OldKinds = ["Piece", "Rest", "Free"];

    static readonly string[] NotFree = ["PieceId", "SectionId", "Mode", "StartTempo", "Trainer"];
    static readonly string[] NotRest = [.. NotFree, "Rounds", "RestSec"];

    /// <summary>Format 8: a step keeps only its own kind's fields; a rest's length is its <c>DurationSec</c>.</summary>
    static bool OwnKind(JsonObject step)
    {
        var changed = false;
        if (step["Kind"] is null) { step["Kind"] = "Piece"; changed = true; } // the default kind, when it went unwritten
        // the kind as the old enum's number (it read those too), as only a hand-edited file would have it
        if (step["Kind"] is JsonValue n && n.TryGetValue<int>(out var number) && number is >= 0 and < 3)
        {
            step["Kind"] = OldKinds[number];
            changed = true;
        }
        switch (step["Kind"] is JsonValue k && k.TryGetValue<string>(out var kind) ? kind : null)
        {
            case "Rest":
                if (step["WorkSec"] is { } length && !step.ContainsKey("DurationSec")) step["DurationSec"] = length.DeepClone();
                changed |= step.Remove("WorkSec");
                foreach (var f in NotRest) changed |= step.Remove(f);
                break;
            case "Free":
                foreach (var f in NotFree) changed |= step.Remove(f);
                break;
            case "Piece" when step["Trainer"] is JsonObject trainer:
                changed |= trainer.Remove("DurationSec") | trainer.Remove("StopAtEnd");
                break;
        }
        return changed;
    }

    static bool Fields(JsonObject step)
    {
        var changed = ToSeconds(step, "Minutes", "WorkSec") | ToSeconds(step, "RestMin", "RestSec")
            | step.Remove("WorkMinutes") | step.Remove("TotalMinutes"); // worked out, never read: written out by mistake
        // flat: the "Trainer" bool and its fields beside it (a step with no trainer at all is a free step or a rest)
        var flat = step["Trainer"] is JsonValue || TrainerFields.Any(f => step.ContainsKey(f.Old));
        if (!flat) return ToSeconds(step["Trainer"] as JsonObject, "DurationMin", "DurationSec") | changed;
        var trainer = new JsonObject { ["Enabled"] = step["Trainer"] is JsonValue on && on.TryGetValue<bool>(out var b) && b };
        foreach (var (old, name) in TrainerFields)
        {
            if (step[old] is { } value) trainer[name] = value.DeepClone();
            step.Remove(old);
        }
        step["Trainer"] = trainer;
        return true;
    }

    static readonly string[] MapFields = ["Sections", "PlayThrough", "Loop", "Sound"];

    /// <summary>
    /// A piece or a custom metronome (backup format 7): its sections, playback and click were fields of its own
    /// (<c>Sections</c>, <c>PlayThrough</c>, <c>Loop</c>, <c>Sound</c>); they're now its <c>Map</c>. Fields it didn't
    /// have take the map's defaults, which are the ones it had.
    /// </summary>
    public static bool Mapped(JsonObject row)
    {
        if (row["Map"] is JsonObject || !MapFields.Any(row.ContainsKey)) return false;
        var map = new JsonObject();
        foreach (var name in MapFields)
        {
            if (row[name] is { } value) map[name] = value.DeepClone();
            row.Remove(name);
        }
        row["Map"] = map;
        return true;
    }

    /// <summary>
    /// The settings (backup format 7): the app volume and the Timer's countdown were kept under <c>Metronome</c>, though
    /// they aren't the metronome's; they're now <c>Volume</c> and <c>Timer</c> on the settings themselves. The free
    /// metronome's tempo map is one <c>FreeMap</c>, and the trainer's and the intervals' times are seconds.
    /// </summary>
    public static bool Settings(JsonObject settings)
    {
        var changed = FreeMap(settings);
        if (settings["Metronome"] is JsonObject metronome)
            foreach (var name in new[] { "Volume", "Timer" })
            {
                if (!metronome.ContainsKey(name)) continue;
                if (!settings.ContainsKey(name)) settings[name] = metronome[name]?.DeepClone();
                metronome.Remove(name);
                changed = true;
            }
        // times in whole seconds
        changed |= ToSeconds((settings["Metronome"] as JsonObject)?["Training"] as JsonObject, "DurationMin", "DurationSec");
        foreach (var intervals in new[] { (settings["Metronome"] as JsonObject)?["Interval"], settings["Timer"] }
            .Concat((settings["MetronomeIntervalPresets"] as JsonArray ?? []).Concat(settings["TimerIntervalPresets"] as JsonArray ?? []))
            .OfType<JsonObject>())
            changed |= ToSeconds(intervals, "WorkMin", "WorkSec") | ToSeconds(intervals, "RestMin", "RestSec");
        return changed;
    }

    /// <summary>
    /// Times were minutes, as fractions (<c>WorkMin</c>, <c>RestMin</c>, <c>DurationMin</c>, a step's <c>Minutes</c>);
    /// they're whole seconds now (backup format 7). A time it doesn't have takes the new field's default, which is the
    /// same length.
    /// </summary>
    static bool ToSeconds(JsonObject? row, string minutes, string seconds)
    {
        if (row is null || !row.ContainsKey(minutes)) return false;
        if (row[minutes] is JsonValue v && v.TryGetValue<double>(out var min) && !row.ContainsKey(seconds))
            row[seconds] = (int)Math.Round(min * 60);
        row.Remove(minutes);
        return true;
    }

    static readonly (string Old, string New)[] FreeFields = [("FreeSections", "Sections"), ("FreePlayThrough", "PlayThrough"), ("FreeSound", "Sound")];

    /// <summary>
    /// The free metronome's tempo map was <c>FreeSections</c>, <c>FreePlayThrough</c> and <c>FreeSound</c>; it's now
    /// <c>FreeMap</c>. Its sections were empty and play-through off until changed, unlike a map's defaults, so those are
    /// written out.
    /// </summary>
    static bool FreeMap(JsonObject settings)
    {
        if (settings["FreeMap"] is JsonObject || !FreeFields.Any(f => settings.ContainsKey(f.Old))) return false;
        var map = new JsonObject { ["Sections"] = new JsonArray(), ["PlayThrough"] = false };
        foreach (var (old, name) in FreeFields)
        {
            if (settings[old] is { } value) map[name] = value.DeepClone();
            settings.Remove(old);
        }
        settings["FreeMap"] = map;
        return true;
    }
}
