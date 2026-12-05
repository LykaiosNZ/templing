namespace Templing.Services;

/// <summary>
/// One keyboard shortcut: what it does, where it's listed, and every key combo that triggers it.
/// Combos use the keys.js format: "t", "?", "Space", "Escape", "ArrowUp", "Shift+ArrowUp", "g d" (G then D).
/// </summary>
public sealed record Hotkey(HotkeyGroup Group, Func<string> Text, IReadOnlyList<string> Combos)
{
    /// <summary>What it does, in the app's language (read when shown, as the culture is set after these are made).</summary>
    public string Description => Text();
}

/// <summary>Where a hotkey is listed in the shortcuts dialog, in this order.</summary>
public enum HotkeyGroup { General, Navigation, Metronome, Plan }

/// <summary>
/// The single list of keyboard shortcuts. Handlers bind to these entries (<see cref="Shortcuts.Register(object, Hotkey, Func{Task})"/>)
/// and the shortcuts dialog is generated from <see cref="All"/>, so a key can't work without being listed.
/// Groups and rows appear in the order they're declared here.
/// </summary>
public static class Hotkeys
{
    // declared first: static fields initialise in textual order, and every entry below adds itself to it
    static readonly List<Hotkey> _all = new();

    /// <summary>Every hotkey, in display order.</summary>
    public static IReadOnlyList<Hotkey> All => _all;

    static Hotkey Add(HotkeyGroup group, Func<string> text, params string[] combos)
    {
        foreach (var c in combos)
            if (_all.FirstOrDefault(h => h.Combos.Contains(c)) is { } clash)
                throw new InvalidOperationException($"Hotkey \"{c}\" is used by both \"{clash.Description}\" and \"{text()}\".");
        var h = new Hotkey(group, text, combos);
        _all.Add(h);
        return h;
    }

    /// <summary>A group's heading in the shortcuts dialog.</summary>
    public static string GroupName(HotkeyGroup group) => group switch
    {
        HotkeyGroup.Navigation => Strings.Keys_GroupNavigation,
        HotkeyGroup.Metronome => Strings.Keys_GroupMetronome,
        HotkeyGroup.Plan => Strings.Keys_GroupPlan,
        _ => Strings.Keys_GroupGeneral,
    };

    /// <summary>Short note shown beside a group's heading in the shortcuts dialog.</summary>
    public static string? GroupNote(HotkeyGroup group) => group switch
    {
        HotkeyGroup.Metronome => Strings.Keys_NoteMetronome,
        HotkeyGroup.Plan => Strings.Keys_NotePlan,
        _ => null,
    };

    public static readonly Hotkey LogPractice = Add(HotkeyGroup.General, () => Strings.Key_LogPractice, "n");
    public static readonly Hotkey SearchLibrary = Add(HotkeyGroup.General, () => Strings.Key_SearchLibrary, "/");
    public static readonly Hotkey Help = Add(HotkeyGroup.General, () => Strings.Key_Help, "?");

    public static readonly Hotkey GoDashboard = Add(HotkeyGroup.Navigation, () => Strings.Key_GoDashboard, "g d");
    public static readonly Hotkey GoLibrary = Add(HotkeyGroup.Navigation, () => Strings.Key_GoLibrary, "g l");
    public static readonly Hotkey GoMetronome = Add(HotkeyGroup.Navigation, () => Strings.Key_GoMetronome, "g m");
    public static readonly Hotkey GoTimer = Add(HotkeyGroup.Navigation, () => Strings.Key_GoTimer, "g t");
    public static readonly Hotkey GoPlans = Add(HotkeyGroup.Navigation, () => Strings.Key_GoPlans, "g p");
    public static readonly Hotkey GoHistory = Add(HotkeyGroup.Navigation, () => Strings.Key_GoHistory, "g h");
    public static readonly Hotkey GoStats = Add(HotkeyGroup.Navigation, () => Strings.Key_GoStats, "g s");
    public static readonly Hotkey GoSettings = Add(HotkeyGroup.Navigation, () => Strings.Key_GoSettings, "g ,");

    public static readonly Hotkey PlayPause = Add(HotkeyGroup.Metronome, () => Strings.Key_PlayPause, "Space");
    public static readonly Hotkey Stop = Add(HotkeyGroup.Metronome, () => Strings.Key_Stop, "Escape");
    public static readonly Hotkey SkipRest = Add(HotkeyGroup.Metronome, () => Strings.Key_SkipRest, "s");
    public static readonly Hotkey RestartSection = Add(HotkeyGroup.Metronome, () => Strings.Key_RestartSection, "r");
    public static readonly Hotkey TempoUp = Add(HotkeyGroup.Metronome, () => Strings.Key_TempoUp, "ArrowUp", "+", "=");
    public static readonly Hotkey TempoDown = Add(HotkeyGroup.Metronome, () => Strings.Key_TempoDown, "ArrowDown", "-");
    public static readonly Hotkey TempoUp5 = Add(HotkeyGroup.Metronome, () => Strings.Key_TempoUp5, "Shift+ArrowUp");
    public static readonly Hotkey TempoDown5 = Add(HotkeyGroup.Metronome, () => Strings.Key_TempoDown5, "Shift+ArrowDown");
    public static readonly Hotkey PrevSection = Add(HotkeyGroup.Metronome, () => Strings.Key_PrevSection, "ArrowLeft", "[");
    public static readonly Hotkey NextSection = Add(HotkeyGroup.Metronome, () => Strings.Key_NextSection, "ArrowRight", "]");
    public static readonly Hotkey Tap = Add(HotkeyGroup.Metronome, () => Strings.Key_Tap, "t");
    public static readonly Hotkey Mute = Add(HotkeyGroup.Metronome, () => Strings.Key_Mute, "m");
    public static readonly Hotkey CountIn = Add(HotkeyGroup.Metronome, () => Strings.Key_CountIn, "c");
    public static readonly Hotkey SpeedTrainer = Add(HotkeyGroup.Metronome, () => Strings.Key_SpeedTrainer, "x");
    public static readonly Hotkey IntervalTrainer = Add(HotkeyGroup.Metronome, () => Strings.Key_IntervalTrainer, "i");
    public static readonly Hotkey LogSession = Add(HotkeyGroup.Metronome, () => Strings.Key_LogSession, "l");

    public static readonly Hotkey PrevPlanStep = Add(HotkeyGroup.Plan, () => Strings.Key_PrevPlanStep, "Shift+ArrowLeft");
    public static readonly Hotkey NextPlanStep = Add(HotkeyGroup.Plan, () => Strings.Key_NextPlanStep, "Shift+ArrowRight");

    /// <summary>
    /// How a combo reads in the shortcuts dialog: key caps and separators,
    /// e.g. "Shift+ArrowUp" → [Shift] + [↑], "g d" → [G] then [D].
    /// </summary>
    public static IEnumerable<(string text, bool key)> Display(string combo)
    {
        var steps = combo.Split(' ');
        for (int s = 0; s < steps.Length; s++)
        {
            if (s > 0) yield return (Strings.Keys_Then, false);
            // "+" on its own is a key, not a separator
            var parts = steps[s] == "+" ? ["+"] : steps[s].Split('+');
            for (int p = 0; p < parts.Length; p++)
            {
                if (p > 0) yield return ("+", false);
                yield return (KeyName(parts[p]), true);
            }
        }
    }

    static string KeyName(string k) => k switch
    {
        "ArrowUp" => "↑",
        "ArrowDown" => "↓",
        "ArrowLeft" => "←",
        "ArrowRight" => "→",
        "Escape" => Strings.Keys_Esc,
        "Space" => Strings.Keys_Space,
        "Shift" => Strings.Keys_Shift,
        _ => k.Length == 1 ? k.ToUpperInvariant() : k,
    };
}
