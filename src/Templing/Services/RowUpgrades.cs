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

    /// <summary>
    /// The settings (backup format 7): the app volume and the Timer's countdown were kept under <c>Metronome</c>, though
    /// they aren't the metronome's; they're now <c>Volume</c> and <c>Timer</c> on the settings themselves.
    /// </summary>
    public static bool Settings(JsonObject settings)
    {
        if (settings["Metronome"] is not JsonObject metronome) return false;
        var changed = false;
        foreach (var name in new[] { "Volume", "Timer" })
        {
            if (!metronome.ContainsKey(name)) continue;
            if (!settings.ContainsKey(name)) settings[name] = metronome[name]?.DeepClone();
            metronome.Remove(name);
            changed = true;
        }
        return changed;
    }
}
