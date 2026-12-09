using Templing.Models;
using Templing.Services;

namespace Templing.Components;

/// <summary>
/// Note-value icons for divisions (what clicks): a note for the value, plus a small "3" for triplets
/// (see <see cref="DivisionIcon"/>). Whole to sixteenth notes come from Pictogrammers MDI (<see cref="Mdi"/>).
/// </summary>
public static class NoteIcons
{
    /// <summary>
    /// A thirty-second note, which MDI lacks: its sixteenth note (same head and stem) with three flags in the space
    /// where that has two. Hand-made, so it lives here rather than in the generated Mdi.g.cs.
    /// </summary>
    public const string ThirtySecond = "<path d=\"M18 5.6V3H12V13.55C11.41 13.21 10.73 13 10 13C7.79 13 6 14.79 6 17S7.79 21 10 21 14 19.21 14 17V13H18V10.4H14V9.3H18V6.7H14V5.6H18Z\"/>";

    static readonly Dictionary<int, string> Notes = new()
    {
        [1] = Mdi.MusicNoteWhole,
        [2] = Mdi.MusicNoteHalf,
        [4] = Mdi.MusicNoteQuarter,
        [8] = Mdi.MusicNoteEighth,
        [16] = Mdi.MusicNoteSixteenth,
        [32] = ThirtySecond,
    };

    /// <summary>"Eighth notes" / "Eighth-note triplets".</summary>
    static string NoteName(int value, bool triplet) => (value, triplet) switch
    {
        (1, false) => Strings.Note_Whole, (1, true) => Strings.Note_WholeTriplets,
        (2, false) => Strings.Note_Half, (2, true) => Strings.Note_HalfTriplets,
        (4, false) => Strings.Note_Quarter, (4, true) => Strings.Note_QuarterTriplets,
        (8, false) => Strings.Note_Eighth, (8, true) => Strings.Note_EighthTriplets,
        (16, false) => Strings.Note_Sixteenth, (16, true) => Strings.Note_SixteenthTriplets,
        (_, false) => Strings.Note_ThirtySecond, (_, true) => Strings.Note_ThirtySecondTriplets,
    };

    /// <summary>
    /// What a division looks like and is called: the note icon (null if there's none, e.g. 1/64), whether it's a
    /// triplet, and a name for tooltips and screen readers ("Eighth notes (1/8)", "Eighth-note triplets (1/8t)").
    /// </summary>
    public static (string? Icon, bool Triplet, string Name) ForDivision(int subdivision, int beatUnit)
    {
        var label = Section.DivisionName(subdivision, beatUnit); // "1/8t"
        var triplet = label.EndsWith('t');
        if (!label.StartsWith("1/") || !int.TryParse(label[2..].TrimEnd('t'), out var value) || !Notes.TryGetValue(value, out var icon))
            return (null, false, label);
        return (icon, triplet, string.Format(Strings.Note_WithValue, NoteName(value, triplet), label));
    }
}
