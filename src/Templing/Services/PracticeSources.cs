using Templing.Models;

namespace Templing.Services;

/// <summary>The tempo map as the metronome plays it.</summary>
public static class PlayableMap
{
    /// <summary>
    /// A copy of <paramref name="map"/> to play: never empty (a new section if it has none), and playing through only
    /// with more than one section.
    /// </summary>
    public static TempoMap ToPlay(this TempoMap map)
    {
        var copy = map.Clone();
        if (copy.Sections.Count == 0) copy.Sections.Add(new Section { Name = Strings.Section_DefaultName });
        copy.PlayThrough &= copy.Sections.Count > 1;
        return copy;
    }
}

/// <summary>What of a tempo map changed, for its source to keep (<see cref="IPracticeSource.SaveAsync"/>).</summary>
[Flags]
public enum MapChange
{
    /// <summary>The sections: their tempos and meters.</summary>
    Sections = 1,
    /// <summary>Play through and loop.</summary>
    Playback = 2,
    Sound = 4,
}

/// <summary>Where a source opens on its tempo map.</summary>
/// <param name="Step">The section.</param>
/// <param name="Tempo">The tempo, in the map's unit; null = every section at its own (×1).</param>
/// <param name="TrainTo">
/// With a tempo: lay a speed trainer over the user's own, from <paramref name="Tempo"/> to here, for as long as the source
/// is loaded (never saved). Null leaves the user's trainer as it is.
/// </param>
public readonly record struct Opening(int Step = 0, double? Tempo = null, double? TrainTo = null);

/// <summary>
/// What's loaded into the practice session, as the metronome sees it: a piece, a custom metronome or the free
/// metronome, each keeping its tempo map its own way. The metronome plays a copy of <see cref="Map"/>, hands back what
/// changed (<see cref="SaveAsync"/>), and never asks which it is.
/// </summary>
public interface IPracticeSource
{
    /// <summary>A copy of its tempo map, as kept, to play (<see cref="PlayableMap.ToPlay"/>).</summary>
    TempoMap Map();

    /// <summary>What its tempos are in.</summary>
    TempoUnit Unit { get; }

    /// <summary>What it's called in logs and titles: the piece's or custom metronome's name ("Metronome" for the free one).</summary>
    string Name { get; }

    /// <summary>What kind of thing it is, as a heading's overline shows it (the piece's type, "Custom metronome"…).</summary>
    string Label { get; }

    /// <summary>It, as a practice page's address opens it.</summary>
    PracticeOpens Opens { get; }

    /// <summary>Where it opens on <paramref name="map"/>: on <paramref name="step"/> if given, else where it starts.</summary>
    Opening Open(TempoMap map, int? step = null);

    /// <summary>
    /// A lone section's tempo is the tempo, so setting the tempo sets that section's (custom and free metronomes).
    /// Otherwise the tempo scales the sections, which keep their own (a piece: its tempo is in its logs).
    /// </summary>
    bool TempoInSection { get; }

    /// <summary>Its logs say which section was practised (a piece's).</summary>
    bool LogsSection { get; }

    /// <summary>Keeps what it keeps of <paramref name="change"/> to <paramref name="map"/> (the one playing): now, later or never, its own way.</summary>
    Task SaveAsync(TempoMap map, MapChange change);
}

/// <summary>
/// A piece. Its sections are edited in the piece dialog, so from here it keeps its playback and click, straight away.
/// It opens where practice picks up (<see cref="OpeningTempo"/>), with its Start at and goal laid over the trainer.
/// </summary>
public sealed class PieceSource(Piece piece, string? sectionId, DataStore store) : IPracticeSource
{
    public Piece Piece => piece;
    /// <summary>The section it was loaded on, if one was asked for (a link to it, a plan step on it).</summary>
    public string? SectionId => sectionId;

    public TempoMap Map() => piece.Map.ToPlay();
    public TempoUnit Unit => piece.Unit;
    public string Name => piece.Name;
    public string Label => piece.Type.Label();
    public PracticeOpens Opens => new OpensPiece(piece.Id, sectionId);

    public Opening Open(TempoMap map, int? step = null)
    {
        // on the section asked for (the opening tempo is relative to it)
        var at = step ?? (sectionId is { } id ? Math.Max(0, map.Sections.FindIndex(s => s.Id == id)) : 0);
        var start = OpeningTempo(map.Sections[at].Bpm);
        return new(at, start, TrainerEnd(start));
    }

    public bool TempoInSection => false;
    public bool LogsSection => true;

    public async Task SaveAsync(TempoMap map, MapChange change)
    {
        if ((change & (MapChange.Playback | MapChange.Sound)) == 0) return;
        // a copy, saved: the session then loads it in place of this one (PracticeSession follows an edited piece)
        await store.UpdatePieceAsync(piece, p =>
        {
            if (change.HasFlag(MapChange.Playback)) { p.Map.PlayThrough = map.PlayThrough; p.Map.Loop = map.Loop; }
            if (change.HasFlag(MapChange.Sound)) p.Map.Sound = map.Sound;
        });
    }

    /// <summary>
    /// Where it opens: its Start at, else the slowest tempo of the last session (the low end of "95–155"), else the last
    /// tempo, else the section's tempo (80% for % pieces). Never the last tempo by default, since practice usually builds
    /// back up to it.
    /// </summary>
    double OpeningTempo(double sectionBpm)
    {
        var st = store.StatsFor(piece);
        return piece.StartTempo ?? st.LastMin ?? st.Last ?? (piece.Unit == TempoUnit.Percent ? 80 : sectionBpm);
    }

    /// <summary>
    /// Where its trainer ramps to: the goal, else the latest tempo, else the best, whichever is first above the start (a
    /// trainer only ramps up). Past the goal already? It ramps to the latest tempo; nothing above? It holds.
    /// </summary>
    double TrainerEnd(double start)
    {
        var st = store.StatsFor(piece);
        return new[] { piece.Goal, st.Last, st.Best }.FirstOrDefault(v => v > start) ?? start;
    }
}

/// <summary>A custom metronome: its click is kept straight away, its tempo map when it's saved (Save changes).</summary>
public sealed class PresetSource(MetronomePreset preset, DataStore store) : IPracticeSource
{
    public MetronomePreset Preset => preset;

    public TempoMap Map() => preset.Map.ToPlay();
    public TempoUnit Unit => TempoUnit.Bpm;
    public string Name => preset.Name;
    public string Label => Strings.Metronome_SourceCustom;
    public PracticeOpens Opens => new OpensPreset(preset.Id);
    public Opening Open(TempoMap map, int? step = null) => new(step ?? 0);
    public bool TempoInSection => true;
    public bool LogsSection => false;

    public async Task SaveAsync(TempoMap map, MapChange change)
    {
        if (!change.HasFlag(MapChange.Sound)) return;
        await store.UpdatePresetAsync(preset, p => p.Map.Sound = map.Sound);
    }
}

/// <summary>
/// The free metronome: a single click (tempo maps belong to custom metronomes and pieces), kept in settings as it
/// changes.
/// </summary>
public sealed class FreeSource(SettingsService settings) : IPracticeSource
{
    public TempoMap Map()
    {
        var map = settings.Current.CopyFreeMap();
        map.Sections = [map.Sections.FirstOrDefault() ?? new Section { Name = Strings.Metronome_FreeSectionName, Bpm = 100 }];
        map.PlayThrough = false;
        map.Loop = true;
        return map;
    }

    public TempoUnit Unit => TempoUnit.Bpm;
    public string Name => Strings.Nav_Metronome; // free practice, on either page, as logs have always named it
    public string Label => Strings.Metronome_SourceFree;
    public PracticeOpens Opens => new OpensFree();

    public Opening Open(TempoMap map, int? step = null) => new(step ?? 0);
    public bool TempoInSection => true;
    public bool LogsSection => false;

    public async Task SaveAsync(TempoMap map, MapChange change)
    {
        if ((change & (MapChange.Sections | MapChange.Playback)) != 0)
        {
            // a copy: the one playing keeps changing. Soon: +/− and sliders change it many times a second
            var sections = map.Sections.Select(s => s.Clone()).ToList();
            var playThrough = map.PlayThrough;
            settings.ChangeSoon(s => { s.FreeMap.Sections = sections; s.FreeMap.PlayThrough = playThrough; });
        }
        if (change.HasFlag(MapChange.Sound)) await settings.ChangeAsync(s => s.FreeMap.Sound = map.Sound);
    }
}
