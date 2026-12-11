using Templing.Models;

namespace Templing.Services;

/// <summary>
/// How the models read on screen: labels, icons and text. The models (Models/Models.cs) know nothing of the UI, so their
/// words and icons live here, as extension members that read like the models' own (<c>section.Meter</c>,
/// <c>type.Label()</c>). Names a new thing starts with ("Main", "My routine") are set by whatever creates it.
/// </summary>
public static class ModelText
{
    extension(PieceType t)
    {
        public string Label() => t switch
        {
            PieceType.Exercise => Strings.PieceType_Exercise,
            PieceType.RiffLick => Strings.PieceType_RiffLick,
            PieceType.Song => Strings.PieceType_Song,
            _ => Strings.PieceType_Other
        };

        public string Icon() => t switch
        {
            PieceType.Exercise => MudBlazor.Icons.Material.Rounded.FitnessCenter,
            PieceType.RiffLick => MudBlazor.Icons.Material.Rounded.Bolt,
            PieceType.Song => MudBlazor.Icons.Material.Rounded.LibraryMusic,
            _ => MudBlazor.Icons.Material.Rounded.MusicNote
        };
    }

    extension(TempoUnit u)
    {
        /// <summary>What follows a tempo: " bpm" or "%".</summary>
        public string Suffix() => u == TempoUnit.Percent ? Strings.Unit_PercentSuffix : Strings.Unit_BpmSuffix;
    }

    /// <summary>Common song-part names offered as quick-add chips.</summary>
    public static string[] SongParts => Strings.Section_SongParts.Split('|');

    extension(IReadOnlySection s)
    {
        /// <summary>The meter: "4/4", or "4/4 (mixed)" for a score-linked section whose bars change meter.</summary>
        public string Meter => s.MixedMeter ? string.Format(Strings.Section_MeterMixed, $"{s.BeatsPerBar}/{s.BeatUnit}") : $"{s.BeatsPerBar}/{s.BeatUnit}";

        /// <summary>This section's division as a note value ("1/8t").</summary>
        public string Division => Section.DivisionName(s.Subdivision, s.BeatUnit);
    }

    extension(Section)
    {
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

        /// <summary>The divisions offered for a beat unit (<see cref="Section.DivisionCounts"/>), each with its name.</summary>
        public static IReadOnlyList<(int Value, string Label)> Divisions(int beatUnit, int? current = null) =>
            Section.DivisionCounts(beatUnit, current).Select(n => (n, Section.DivisionName(n, beatUnit))).ToList();
    }

    extension(GroupColours.Colour c)
    {
        /// <summary>The colour's name (a tooltip in the group editor).</summary>
        public string Label => c.Key switch
        {
            "red" => Strings.Colour_Red, "orange" => Strings.Colour_Orange, "amber" => Strings.Colour_Amber,
            "green" => Strings.Colour_Green, "teal" => Strings.Colour_Teal, "blue" => Strings.Colour_Blue,
            "indigo" => Strings.Colour_Indigo, "purple" => Strings.Colour_Purple, "pink" => Strings.Colour_Pink,
            _ => Strings.Colour_Grey,
        };
    }

    extension(PracticeLog l)
    {
        /// <summary>The tempo logged: "120", "95–155", "80%", or "—" for none.</summary>
        public string ValueText
        {
            get
            {
                if (l.Value is null) return "—";
                var suf = l.Unit == TempoUnit.Percent ? Strings.Unit_PercentSuffix : "";
                return l.ValueMin is { } min && min != l.Value ? $"{min:0}–{l.Value:0}{suf}" : $"{l.Value:0}{suf}";
            }
        }
    }

    extension(Effort.Level e)
    {
        public string Label => e.Value switch
        {
            1 => Strings.Effort_TooEasy, 2 => Strings.Effort_Comfortable, 3 => Strings.Effort_JustRight,
            4 => Strings.Effort_Struggling, _ => Strings.Effort_TooHard,
        };

        public string Advice => e.Value switch
        {
            1 => Strings.Effort_TooEasyAdvice, 2 => Strings.Effort_ComfortableAdvice, 3 => Strings.Effort_JustRightAdvice,
            4 => Strings.Effort_StrugglingAdvice, _ => Strings.Effort_TooHardAdvice,
        };
    }

    extension(PieceStep s)
    {
        /// <summary>A metronome step's tempo: its trainer's range, or the tempo it starts at.</summary>
        public string TempoText(TempoUnit unit)
        {
            if (s.Mode != StepMode.Metronome) return "";
            var u = unit.Suffix();
            var t = s.Trainer;
            if (t.Enabled) return string.Format(Strings.PlanStep_Trainer, $"{t.Start:0}", $"{t.End:0}{u}")
                + (t.Mode == RampMode.EveryNBars ? Strings.PlanStep_TrainerEveryBars.Plural(t.EveryBars) : "");
            return s.StartTempo is { } start ? string.Format(Strings.PlanStep_StartAt, $"{start:0}{u}") : "";
        }

        /// <summary>What it's practised with: "Metronome" or "Timer".</summary>
        public string ModeText => s.Mode == StepMode.Timer ? Strings.PlanStep_ModeTimer : Strings.PlanStep_ModeMetronome;
    }

    extension(PlanStep s)
    {
        /// <summary>How long it lasts: "10 min", "3 × 5 min, 1 min rests", "Rest 2 min".</summary>
        public string IntervalText => s.Work is { } w
            ? w.Rounds > 1 ? string.Format(Strings.PlanStep_Rounds, w.Rounds, Format.SetLength(w.WorkSec))
                + (w.RestSec > 0 ? string.Format(Strings.PlanStep_RoundRests, Format.SetLength(w.RestSec)) : "")
              : Format.SetLength(w.WorkSec)
            : string.Format(Strings.PlanStep_Rest, Format.SetLength(s.TotalSec));
    }
}
