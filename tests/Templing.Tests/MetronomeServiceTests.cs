using System.Text.Json;

namespace Templing.Tests;

public class MetronomeServiceTests
{
    static async Task<(MetronomeService metro, FakeJs js)> Init(Piece piece, params PracticeLog[] logs)
    {
        foreach (var l in logs) l.PieceId = piece.Id;
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", piece); db.Seed("logs", logs); });
        return ((await Practice.StartAsync(js, store)).Metro, js);
    }

    /// <summary>The last config sent to metronome.js.</summary>
    static JsonElement Config(FakeJs js) =>
        JsonDocument.Parse((string)js.Modules["./js/metronome.js"].Calls.Last(c => c.fn == "configure").args[0]!).RootElement;

    [Fact]
    public async Task A_piece_opens_at_its_Start_at()
    {
        var piece = new Piece { StartTempo = 70, Map = { Sections = [new Section { Bpm = 140 }] } };
        var (metro, _) = await Init(piece, new PracticeLog { Value = 120, ValueMin = 100 });
        await metro.LoadPieceAsync(piece);
        Assert.Equal(70, metro.Value);
    }

    [Fact]
    public async Task Without_Start_at_a_piece_opens_at_the_low_end_of_the_last_range()
    {
        var piece = new Piece { Map = { Sections = [new Section { Bpm = 140 }] } };
        var (metro, _) = await Init(piece,
            new PracticeLog { Date = new(2026, 1, 1), Value = 130, ValueMin = 110 },
            new PracticeLog { Date = new(2026, 1, 2), Value = 120, ValueMin = 95 });
        await metro.LoadPieceAsync(piece);
        Assert.Equal(95, metro.Value);
    }

    [Fact]
    public async Task Then_at_the_last_tempo_then_the_section_tempo()
    {
        var piece = new Piece { Map = { Sections = [new Section { Bpm = 140 }] } };
        var (metro, _) = await Init(piece, new PracticeLog { Value = 118 });
        await metro.LoadPieceAsync(piece);
        Assert.Equal(118, metro.Value);

        var fresh = new Piece { Map = { Sections = [new Section { Bpm = 140 }] } };
        (metro, _) = await Init(fresh);
        await metro.LoadPieceAsync(fresh);
        Assert.Equal(140, metro.Value);

        var percent = new Piece { Unit = TempoUnit.Percent, Map = { Sections = [new Section { Bpm = 140 }] } };
        (metro, _) = await Init(percent);
        await metro.LoadPieceAsync(percent);
        Assert.Equal(80, metro.Value);
    }

    [Fact]
    public async Task A_pieces_trainer_ramps_from_where_it_opens_to_its_goal()
    {
        var piece = new Piece { Goal = 130, StartTempo = 90, Map = { Sections = [new Section { Bpm = 100 }] } };
        var (metro, _) = await Init(piece);
        await metro.LoadPieceAsync(piece);
        Assert.Equal(90, metro.Training.Start);
        Assert.Equal(130, metro.Training.End);
    }

    [Fact]
    public async Task The_engine_gets_tempos_as_factors_of_the_section_tempo()
    {
        var piece = new Piece
        {
            StartTempo = 80,
            Map = { Sections = [new Section { Bpm = 100, BeatsPerBar = 7, BeatUnit = 8, Subdivision = 2, Bars = 4 }, new Section { Bpm = 160 }], PlayThrough = true },
        };
        var (metro, js) = await Init(piece);
        await metro.LoadPieceAsync(piece);

        var cfg = Config(js);
        Assert.Equal(0.8, cfg.GetProperty("factor").GetDouble(), 9);
        Assert.True(cfg.GetProperty("playThrough").GetBoolean());
        var step = cfg.GetProperty("steps")[0];
        Assert.Equal(100, step.GetProperty("bpm").GetDouble());
        Assert.Equal(7, step.GetProperty("beatsPerBar").GetInt32());
        Assert.Equal(8, step.GetProperty("beatUnit").GetInt32());
        Assert.Equal(2, step.GetProperty("subdivision").GetInt32());
        Assert.Equal(4, step.GetProperty("bars").GetInt32());
        Assert.Equal(ClickSounds.Default, cfg.GetProperty("sound").GetString());
        var tr = cfg.GetProperty("training");
        Assert.Equal("time", tr.GetProperty("mode").GetString());
        var levels = tr.GetProperty("levels").EnumerateArray().Select(e => e.GetDouble()).ToList();
        Assert.Equal(0.8, levels[0], 9);
        Assert.Equal(tr.GetProperty("endFactor").GetDouble(), levels[^1], 9);
    }

    [Fact]
    public async Task Muting_sends_zero_volume_and_a_new_volume_unmutes()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var sound = new SoundOutput(js, store, new SettingsService(store, TestFire.Throw));
        await sound.InitAsync();
        await sound.SetMutedAsync(true);
        Assert.Equal(0.0, js.Modules["./js/audio.js"].Calls.Last(c => c.fn == "setVolume").args[0]);
        await sound.SetVolumeAsync(0.5);
        Assert.False(sound.Muted);
        Assert.Equal(0.5, js.Modules["./js/audio.js"].Calls.Last(c => c.fn == "setVolume").args[0]);
        Assert.Equal(0.5, store.Settings.Volume);
    }

    /// <summary>An edited copy, as the piece dialog saves it.</summary>
    static Piece Copy(Piece p) => JsonSerializer.Deserialize<Piece>(JsonSerializer.Serialize(p, DataStore.Json), DataStore.Json)!;

    static async Task<(MetronomeService metro, DataStore store, FakeJs js, Piece loaded)> LoadStored(Piece piece)
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("pieces", piece));
        var metro = (await Practice.StartAsync(js, store)).Metro;
        var loaded = store.GetPiece(piece.Id)!;
        await metro.LoadPieceAsync(loaded);
        return (metro, store, js, loaded);
    }

    [Fact]
    public async Task Editing_the_loaded_piece_reaches_the_metronome()
    {
        var piece = new Piece { StartTempo = 95, Map = { Sections = [new Section { Id = "a", Bpm = 100 }, new Section { Id = "b", Bpm = 100 }] } };
        var (metro, store, js, loaded) = await LoadStored(piece);
        await metro.SetStepAsync(1);

        var edit = Copy(loaded);
        edit.Map.Sections[1].Bpm = 120; edit.Map.Sections[1].Bars = 2; edit.Map.Sections[1].Subdivision = 2;
        edit.Map.PlayThrough = true;
        await store.SavePieceAsync(edit);

        Assert.Equal(1, metro.CurrentStep);
        Assert.Equal(95, metro.Value); // the tempo shown stays where it was
        var cfg = Config(js);
        Assert.True(cfg.GetProperty("playThrough").GetBoolean());
        var step = cfg.GetProperty("steps")[1];
        Assert.Equal(120, step.GetProperty("bpm").GetDouble());
        Assert.Equal(2, step.GetProperty("bars").GetInt32());
        Assert.Equal(2, step.GetProperty("subdivision").GetInt32());
    }

    [Fact]
    public async Task Changing_playback_after_an_edit_keeps_the_edit()
    {
        var piece = new Piece { Map = { Sections = [new Section { Bpm = 100 }, new Section { Bpm = 100 }] } };
        var (metro, store, js, loaded) = await LoadStored(piece);

        var edit = Copy(loaded);
        edit.Map.Sections[0].Bpm = 60;
        await store.SavePieceAsync(edit);
        await metro.SetPlaybackAsync(true, true);

        Assert.Equal(60, store.GetPiece(piece.Id)!.Map.Sections[0].Bpm);
        Assert.Equal(60, js.Db.Row<Piece>("pieces", piece.Id)!.Map.Sections[0].Bpm);
    }

    [Fact]
    public async Task A_new_unit_opens_the_piece_again()
    {
        var piece = new Piece { StartTempo = 90, Map = { Sections = [new Section { Bpm = 120 }] } };
        var (metro, store, _, loaded) = await LoadStored(piece);

        var edit = Copy(loaded);
        edit.Unit = TempoUnit.Percent; edit.StartTempo = 75;
        await store.SavePieceAsync(edit);

        Assert.Equal(TempoUnit.Percent, metro.Unit);
        Assert.Equal(75, metro.Value);
        Assert.Equal(75, metro.Training.Start);
    }

    [Fact]
    public async Task Play_as_written_plays_every_section_at_its_own_tempo()
    {
        var piece = new Piece { StartTempo = 96, Map = { Sections = [new Section { Bpm = 120 }, new Section { Bpm = 90 }], PlayThrough = true } };
        var (metro, js) = await Init(piece);
        await metro.LoadPieceAsync(piece);
        Assert.Equal(0.8, Config(js).GetProperty("factor").GetDouble(), 9);

        await metro.ResetFactorAsync();
        Assert.Equal(1, Config(js).GetProperty("factor").GetDouble(), 9);
        Assert.Equal(120, metro.Value);
        await metro.SetStepAsync(1);
        Assert.Equal(90, metro.Value);
    }

    [Fact]
    public async Task The_free_metronome_remembers_its_tempo_in_settings()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var p = await Practice.StartAsync(js, store);
        await p.Metro.LoadFreeAsync();

        var changed = 0;
        p.Settings.Changed += () => changed++;
        await p.Metro.SetValueAsync(133);
        Assert.Equal(133, p.Settings.Current.CopyFreeMap().Sections[0].Bpm);
        await p.Settings.FlushAsync();
        Assert.Equal(133, js.Db.Row<AppSettings>("settings", "app")!.FreeMap.Sections[0].Bpm);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task A_pieces_trainer_changes_arent_saved_but_switching_it_sets_the_users_own()
    {
        var piece = new Piece { StartTempo = 80, Goal = 120, Map = { Sections = [new Section { Bpm = 120 }] } };
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("pieces", piece));
        var p = await Practice.StartAsync(js, store);
        var own = p.Settings.Current.Metronome.Training;
        var ownEnd = own.End;
        await p.Metro.LoadPieceAsync(piece);

        await p.Metro.ChangeTrainingAsync(t => t.End = 150);
        Assert.Equal(150, p.Metro.Training.End);
        Assert.Equal(ownEnd, own.End);

        await p.Metro.SetTrainingEnabledAsync(!own.Enabled);
        Assert.Equal(p.Metro.Training.Enabled, own.Enabled);
    }

    [Fact]
    public async Task Without_a_piece_the_trainer_changed_is_the_users_own()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var p = await Practice.StartAsync(js, store);
        await p.Metro.LoadFreeAsync();
        await p.Metro.ChangeTrainingAsync(t => t.End = 175);
        Assert.Equal(175, p.Settings.Current.Metronome.Training.End);
    }
}
