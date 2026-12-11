namespace Templing.Tests;

public class SectionTests
{
    [Theory]
    [InlineData(1, 4, "1/4")]
    [InlineData(2, 4, "1/8")]
    [InlineData(3, 4, "1/8t")]
    [InlineData(4, 4, "1/16")]
    [InlineData(6, 4, "1/16t")]
    [InlineData(2, 8, "1/16")]
    [InlineData(3, 8, "1/16t")]
    [InlineData(5, 4, "5 per beat")]
    [InlineData(0, 4, "1/4")]
    public void Division_reads_as_a_note_value(int subdivision, int beatUnit, string expected) =>
        Assert.Equal(expected, Section.DivisionName(subdivision, beatUnit));

    [Fact]
    public void Divisions_offered_stop_at_32nds_and_16th_triplets()
    {
        Assert.Equal(["1/4", "1/8", "1/8t", "1/16", "1/16t", "1/32"], Section.Divisions(4).Select(d => d.Label));
        Assert.Equal(["1/8", "1/16", "1/16t", "1/32"], Section.Divisions(8).Select(d => d.Label));
    }

    [Fact]
    public void Divisions_keep_an_old_value_outside_the_range() =>
        Assert.Contains(Section.Divisions(8, current: 8), d => d.Value == 8);

    [Fact]
    public void ClampDivision_keeps_an_offered_division_else_the_nearest_slower()
    {
        var s = new Section { BeatUnit = 4, Subdivision = 3 };
        s.ClampDivision();
        Assert.Equal(3, s.Subdivision);

        s = new Section { BeatUnit = 8, Subdivision = 8 }; // 1/64: not offered in x/8
        s.ClampDivision();
        Assert.Equal(4, s.Subdivision);

        s = new Section { BeatUnit = 16, Subdivision = 1 }; // the slowest is always kept
        s.ClampDivision();
        Assert.Equal(1, s.Subdivision);
    }

    [Fact]
    public void A_score_linked_section_takes_its_length_and_meter_from_the_score()
    {
        var s = new Section { Bars = 4, BeatsPerBar = 4, BeatUnit = 4, ScoreBars = [[0, 4, 4], [1, 4, 4], [2, 7, 8]] };
        Assert.True(s.FromScore);
        Assert.Equal(3, s.Length);
        Assert.True(s.MixedMeter);
        Assert.Equal("4/4 (mixed)", s.Meter);
        Assert.Equal(4, new Section { Bars = 4 }.Length);
    }
}

public class TrainingSettingsTests
{
    [Fact]
    public void Levels_spread_the_remainder_so_jumps_differ_by_at_most_one() =>
        Assert.Equal([128, 134, 139, 145, 150], new TrainingSettings { Start = 128, End = 150, Steps = 4 }.Levels());

    [Fact]
    public void Levels_can_ramp_down() =>
        Assert.Equal([120, 110, 100], new TrainingSettings { Start = 120, End = 100, Steps = 2 }.Levels());

    [Fact]
    public void Steps_are_capped_at_one_per_whole_bpm()
    {
        var t = new TrainingSettings { Start = 100, End = 103, Steps = 10 };
        Assert.Equal(3, t.StepCount);
        Assert.Equal([100, 101, 102, 103], t.Levels());
    }

    [Fact]
    public void Old_settings_without_steps_keep_what_the_trainer_used_to_do()
    {
        Assert.Equal(40, new TrainingSettings { Start = 80, End = 120, Mode = RampMode.OverTime }.StepCount);
        Assert.Equal(14, new TrainingSettings { Start = 80, End = 120, Mode = RampMode.EveryNBars, Increment = 3 }.StepCount);
    }

    [Fact]
    public void The_same_start_and_end_is_one_step_that_holds() =>
        Assert.Equal([100, 100], new TrainingSettings { Start = 100, End = 100 }.Levels());
}

public class SettingsAndPlanTests
{
    [Theory]
    [InlineData(1.5, 1)]
    [InlineData(-0.2, 0)]
    [InlineData(0.3, 0.3)]
    public void Volume_is_clamped_to_0_1(double set, double expected) =>
        Assert.Equal(expected, new AppSettings { Volume = set }.Volume);

    [Fact]
    public void Plan_step_time_includes_rests_between_rounds()
    {
        var piece = new PieceStep { WorkSec = 300, Rounds = 3, RestSec = 60 };
        PlanStep step = piece;
        Assert.Equal(17 * 60, step.TotalSec);
        Assert.Equal(15 * 60, piece.TotalWorkSec);
        Assert.Equal("3 × 5 min, 1 min rests", step.IntervalText);
        PlanStep rest = new RestStep { DurationSec = 120 };
        Assert.Equal(2 * 60, rest.TotalSec);
        Assert.Equal("2 min rest", rest.IntervalText);
        Assert.Equal(19, new PracticePlan { Steps = [step, rest] }.TotalSec / 60);
    }

    [Fact]
    public void Plan_step_trainer_runs_over_the_whole_work_time()
    {
        var t = new PieceStep { WorkSec = 240, Rounds = 2, Trainer = new() { Enabled = true, Start = 90, End = 110 } }.TrainerSettings();
        Assert.True(t.Enabled);
        Assert.Equal(8 * 60, t.DurationSec);
        Assert.False(t.StopAtEnd);
    }

    [Fact]
    public void Plan_step_tempo_text()
    {
        Assert.Equal("start 90 bpm", new PieceStep { StartTempo = 90 }.TempoText(TempoUnit.Bpm));
        Assert.Equal("trainer 80 → 100%, every 4 bars",
            new PieceStep { Trainer = new() { Enabled = true, Start = 80, End = 100, Mode = RampMode.EveryNBars } }.TempoText(TempoUnit.Percent));
        Assert.Equal("", new PieceStep { Mode = StepMode.Timer, StartTempo = 90 }.TempoText(TempoUnit.Bpm));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0, null)]
    [InlineData(6, null)]
    [InlineData(3, "Just right")]
    public void Effort_levels(int? value, string? label) => Assert.Equal(label, Effort.Get(value)?.Label);
}

public class LogSourceTests
{
    [Theory]
    [InlineData(LogSource.Manual, "manual")]
    [InlineData(LogSource.Metronome, "metronome")]
    [InlineData(LogSource.Plan, "plan")]
    [InlineData(LogSource.Import, "import")]
    public void Each_source_is_saved_as_its_JSON_name(LogSource source, string name)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new PracticeLog { Source = source }, DataStore.Json);
        Assert.Contains($"\"Source\":\"{name}\"", json);
        Assert.Equal(source, System.Text.Json.JsonSerializer.Deserialize<PracticeLog>(json, DataStore.Json)!.Source);
    }

    [Theory]
    [InlineData("\"Source\":\"something-else\"")]
    [InlineData("\"Source\":null")]
    [InlineData("\"Source\":3")]
    public void A_name_it_doesnt_know_reads_as_manual(string field) =>
        Assert.Equal(LogSource.Manual, System.Text.Json.JsonSerializer.Deserialize<PracticeLog>($"{{\"Id\":\"x\",{field}}}", DataStore.Json)!.Source);
}

public class ScoreStaveTests
{
    [Theory]
    [InlineData(ScoreStave.Tab, "tab")]
    [InlineData(ScoreStave.Score, "score")]
    public void Each_stave_is_saved_as_its_JSON_name(ScoreStave stave, string name)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Piece { ScoreStave = stave }, DataStore.Json);
        Assert.Contains($"\"ScoreStave\":\"{name}\"", json);
        Assert.Equal(stave, System.Text.Json.JsonSerializer.Deserialize<Piece>(json, DataStore.Json)!.ScoreStave);
    }

    [Theory]
    [InlineData(",\"ScoreStave\":\"something-else\"")]
    [InlineData(",\"ScoreStave\":null")]
    [InlineData(",\"ScoreStave\":1")]
    [InlineData("")]
    public void A_name_it_doesnt_know_or_none_reads_as_tab(string field) =>
        Assert.Equal(ScoreStave.Tab, System.Text.Json.JsonSerializer.Deserialize<Piece>($"{{\"Id\":\"x\"{field}}}", DataStore.Json)!.ScoreStave);

    [Fact]
    public void The_score_view_is_sent_the_JSON_name() =>
        Assert.Equal("score", ScoreStave.Score.ToJsonName()); // score.js compares against 'score'
}

public class EnumJsonTests
{
    [Fact]
    public void An_enum_without_JSON_names_gives_its_member_names() =>
        Assert.Equal("Song", PieceType.Song.ToJsonName());

    [Fact]
    public void A_name_reads_back_as_its_member()
    {
        Assert.True(EnumJson.TryFromJsonName<ClockPhase>("countin", out var phase));
        Assert.Equal(ClockPhase.CountIn, phase);
        Assert.False(EnumJson.TryFromJsonName<ClockPhase>("CountIn", out _));
        Assert.False(EnumJson.TryFromJsonName<ClockPhase>(null, out _));
    }

    [Fact]
    public void A_value_that_isnt_a_member_gives_its_number() =>
        Assert.Equal("99", ((ClockPhase)99).ToJsonName());
}
