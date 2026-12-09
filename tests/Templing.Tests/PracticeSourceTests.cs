namespace Templing.Tests;

/// <summary>Each source keeps its tempo map its own way (<see cref="IPracticeSource"/>), whatever the metronome does with it.</summary>
public class PracticeSourceTests
{
    static async Task<(Practice p, DataStore store, FakeJs js)> Start(Action<FakeDb>? seed = null)
    {
        var (store, js) = await FakeJs.StoreAsync(seed);
        return (await Practice.StartAsync(js, store), store, js);
    }

    [Fact]
    public async Task A_custom_metronome_keeps_its_click_straight_away_and_its_tempo_map_when_saved()
    {
        var preset = new MetronomePreset { Name = "Drill", Map = { Sections = [new Section { Bpm = 100 }] } };
        var (p, store, js) = await Start(db => db.Seed("presets", preset));
        var loaded = store.Presets[0];
        await p.Metro.LoadPresetAsync(loaded);
        Assert.IsType<PresetSource>(p.Session.Current);

        await p.Metro.SetValueAsync(130);
        await p.Metro.SetSoundAsync("wood");
        Assert.Equal(130, p.Metro.Sections[0].Bpm); // a lone section's tempo is the tempo
        var row = js.Db.Row<MetronomePreset>("presets", preset.Id)!;
        Assert.Equal("wood", row.Map.Sound);
        Assert.Equal(100, row.Map.Sections[0].Bpm);

        await new MetronomePresets(store, p.Session, p.Metro).SaveChangesAsync(loaded);
        Assert.Equal(130, js.Db.Row<MetronomePreset>("presets", preset.Id)!.Map.Sections[0].Bpm);
    }

    [Fact]
    public async Task A_pieces_tempo_scales_its_sections_and_is_never_written_to_it()
    {
        var piece = new Piece { StartTempo = 100, Map = { Sections = [new Section { Bpm = 100 }, new Section { Bpm = 80 }] } };
        var (p, store, js) = await Start(db => db.Seed("pieces", piece));
        await p.Metro.LoadPieceAsync(store.GetPiece(piece.Id)!);

        await p.Metro.SetValueAsync(120);
        Assert.Equal(1.2, p.Metro.Factor, 9);
        Assert.Equal(100, p.Metro.Sections[0].Bpm);
        await p.Metro.ApplyAsync();
        Assert.Equal(100, js.Db.Row<Piece>("pieces", piece.Id)!.Map.Sections[0].Bpm);
    }

    [Fact]
    public async Task A_plan_steps_playback_isnt_kept()
    {
        var piece = new Piece { Map = { Sections = [new Section(), new Section()], PlayThrough = true } };
        var (p, store, js) = await Start(db => db.Seed("pieces", piece));
        await p.Metro.LoadPieceAsync(store.GetPiece(piece.Id)!);

        await p.Metro.SetPlaybackAsync(false, true, remember: false);
        Assert.False(p.Metro.PlayThrough);
        Assert.True(js.Db.Row<Piece>("pieces", piece.Id)!.Map.PlayThrough);
    }

    [Fact]
    public async Task Saved_as_a_custom_metronome_it_carries_on_as_that()
    {
        var (p, store, _) = await Start();
        await p.Metro.SetValueAsync(128);
        var presets = new MetronomePresets(store, p.Session, p.Metro);
        Assert.Equal($"128{Strings.Unit_BpmSuffix} · 4/4", presets.SuggestedName());

        var saved = await presets.SaveAsAsync("Mine");
        Assert.Equal(PracticeSource.Preset, p.Session.Source);
        Assert.Same(saved, Assert.IsType<PresetSource>(p.Session.Current).Preset);
        Assert.Equal(128, store.Presets.Single().Map.Sections[0].Bpm);
        Assert.Equal(["Mine"], presets.NamesTaken());
        Assert.Empty(presets.NamesTaken(except: saved));
    }
}

public class TapTempoTests
{
    static readonly DateTime T0 = new(2026, 1, 1);

    [Fact]
    public void Two_taps_make_a_tempo()
    {
        var taps = new TapTempo();
        Assert.Null(taps.Tap(T0));
        Assert.Equal(120, taps.Tap(T0.AddSeconds(0.5))!.Value, 6);
    }

    [Fact]
    public void A_long_pause_starts_again()
    {
        var taps = new TapTempo();
        taps.Tap(T0);
        taps.Tap(T0.AddSeconds(1));
        Assert.Null(taps.Tap(T0.AddSeconds(3.5)));
        Assert.Equal(1, taps.Count);
    }

    [Fact]
    public void Only_the_last_six_count()
    {
        var taps = new TapTempo();
        var t = T0;
        for (var i = 0; i < 6; i++) { taps.Tap(t); t = t.AddSeconds(1); } // 60 bpm
        double? bpm = null;
        for (var i = 0; i < 6; i++) { bpm = taps.Tap(t); t = t.AddSeconds(0.5); } // then six at 120
        Assert.Equal(6, taps.Count);
        Assert.Equal(120, bpm!.Value, 6);
    }
}

public class TrainerTextTests
{
    static readonly TrainingSettings Ramp = new() { Start = 100, End = 120, Steps = 4 }; // 100, 105, 110, 115, 120

    [Fact]
    public void Says_how_far_the_next_level_is_and_when()
    {
        var text = new TrainingNext { bars = 4, level = 2 }.Describe(Ramp, TempoUnit.Bpm, 105);
        Assert.Equal(string.Format(Strings.Trainer_Next, "+5", Strings.Common_Bars.Plural(4)), text);
    }

    [Fact]
    public void Over_time_it_says_the_time_and_can_skip_levels()
    {
        var text = new TrainingNext { sec = 29.2, level = 3 }.Describe(Ramp, TempoUnit.Percent, 105);
        Assert.Equal(string.Format(Strings.Trainer_Next, "+10" + Strings.Unit_PercentSuffix, "0:30"), text);
    }
}
