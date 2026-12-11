using Templing.Models;

namespace Templing.Services;

/// <summary>
/// Custom metronomes, as the Metronome page works on them: what's playing saved as a new one or into the one loaded,
/// renamed, deleted. The page asks the questions (names, confirmations) and says what happened.
/// </summary>
public class MetronomePresets(DataStore store, PracticeSession session, MetronomeService metro)
{
    /// <summary>The names in use, but <paramref name="except"/>'s (a rename may keep its own).</summary>
    public IEnumerable<string> NamesTaken(MetronomePreset? except = null) => store.Presets.Where(p => p.Id != except?.Id).Select(p => p.Name);

    /// <summary>What's set up now, as a name: "128 bpm · 4/4", or "3 sections · 128 bpm".</summary>
    public string SuggestedName()
    {
        var first = metro.Sections[0];
        var bpm = first.Bpm.ToString("0") + Strings.Unit_BpmSuffix;
        return metro.Sections.Count == 1 ? $"{bpm} · {first.Meter}" : $"{Strings.Metronome_Sections.Plural(metro.Sections.Count)} · {bpm}";
    }

    /// <summary>Keeps the tempo map that's playing (its sections and playback) in <paramref name="preset"/>, the custom metronome loaded.</summary>
    public async Task SaveChangesAsync(MetronomePreset preset)
    {
        await store.UpdatePresetAsync(preset, p =>
        {
            p.Map.Sections = metro.Sections.Select(s => s.Clone()).ToList();
            p.Map.PlayThrough = metro.PlayThrough; p.Map.Loop = metro.Loop;
        });
    }

    /// <summary>Saves the tempo map that's playing as a new custom metronome, which it carries on as: the session and the run included.</summary>
    public async Task<MetronomePreset> SaveAsAsync(string name)
    {
        var preset = new MetronomePreset
        {
            Name = name,
            Map = new() { Sections = metro.Sections.Select(s => s.Clone()).ToList(), PlayThrough = metro.PlayThrough, Loop = metro.Loop, Sound = metro.SourceSound },
        };
        await store.SavePresetAsync(preset);
        session.BecomePreset(preset);
        return preset;
    }

    public async Task RenameAsync(MetronomePreset preset, string name)
    {
        await store.UpdatePresetAsync(preset, p => p.Name = name); // the session follows it, title and all
    }

    public Task DeleteAsync(MetronomePreset preset) => store.DeletePresetAsync(preset);
}
