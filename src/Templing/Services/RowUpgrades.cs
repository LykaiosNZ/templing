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
    /// now one <c>Trainer</c> object with the trainer settings' own names.
    /// </summary>
    public static bool Plan(JsonObject plan)
    {
        var changed = false;
        if (plan["Steps"] is JsonArray steps)
            foreach (var step in steps.OfType<JsonObject>()) changed |= Step(step);
        return changed;
    }

    /// <summary>The running plan (<see cref="PlanRunner"/>, in the session store): a plan edited for this run is kept whole.</summary>
    public static bool PlanRun(JsonObject run) => run["Edited"] is JsonObject plan && Plan(plan);

    static readonly (string Old, string New)[] TrainerFields =
        [("TrainerStart", "Start"), ("TrainerEnd", "End"), ("TrainerMode", "Mode"), ("TrainerSteps", "Steps"), ("TrainerEveryBars", "EveryBars")];

    static bool Step(JsonObject step)
    {
        var flat = step["Trainer"] is not JsonObject || TrainerFields.Any(f => step.ContainsKey(f.Old));
        if (!flat) return false;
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
    /// they aren't the metronome's; they're now <c>Volume</c> and <c>Timer</c> on the settings themselves. And the free
    /// metronome's tempo map is one <c>FreeMap</c>.
    /// </summary>
    public static bool Settings(JsonObject settings)
    {
        var changed = FreeMap(settings);
        if (settings["Metronome"] is not JsonObject metronome) return changed;
        foreach (var name in new[] { "Volume", "Timer" })
        {
            if (!metronome.ContainsKey(name)) continue;
            if (!settings.ContainsKey(name)) settings[name] = metronome[name]?.DeepClone();
            metronome.Remove(name);
            changed = true;
        }
        return changed;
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
