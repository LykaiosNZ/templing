namespace Templing.Tests;

public class DataStoreTests
{
    [Fact]
    public async Task Loads_every_store_with_pieces_sorted_by_name()
    {
        var (store, _) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", new Piece { Name = "beta" }, new Piece { Name = "Alpha" });
            db.Seed("logs", new PracticeLog());
            db.Seed("presets", new MetronomePreset());
            db.Seed("plans", new PracticePlan());
            db.Seed("settings", new AppSettings { WeeklyGoalMin = 42 });
        });
        Assert.True(store.Loaded);
        Assert.Equal(["Alpha", "beta"], store.Pieces.Select(p => p.Name));
        Assert.Single(store.Logs);
        Assert.Single(store.Presets);
        Assert.Single(store.Plans);
        Assert.Equal(42, store.Settings.WeeklyGoalMin);
    }

    [Fact]
    public async Task Groups_load_and_stay_in_name_order()
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("groups", new PieceGroup { Name = "warm-ups" }, new PieceGroup { Name = "Bach" }));
        Assert.Equal(["Bach", "warm-ups"], store.Groups.Select(g => g.Name));

        await store.SaveGroupAsync(new PieceGroup { Name = "Metallica" });
        Assert.Equal(["Bach", "Metallica", "warm-ups"], store.Groups.Select(g => g.Name));
        Assert.Equal(3, js.Db.Count("groups"));
        Assert.Same(store.Groups[0], store.FindGroupByName(" bach "));
    }

    [Fact]
    public async Task Deleting_a_group_keeps_its_pieces_in_no_group()
    {
        var group = new PieceGroup { Name = "Set list" };
        var other = new PieceGroup { Name = "Other" };
        var (store, js) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("groups", group, other);
            db.Seed("pieces", new Piece { Id = "a", Name = "A", GroupId = group.Id }, new Piece { Id = "b", Name = "B", GroupId = other.Id });
        });

        await store.DeleteGroupAsync(group);

        Assert.Equal([other.Id], store.Groups.Select(g => g.Id));
        Assert.Equal(1, js.Db.Count("groups"));
        Assert.Null(store.GetPiece("a")!.GroupId);
        Assert.Null(js.Db.Row<Piece>("pieces", "a")!.GroupId);
        Assert.Equal(other.Id, store.GetPiece("b")!.GroupId);
    }

    [Fact]
    public async Task An_empty_database_gets_default_settings()
    {
        var (store, js) = await FakeJs.StoreAsync();
        Assert.Equal(new AppSettings().WeeklyGoalMin, store.Settings.WeeklyGoalMin);
        Assert.Empty(store.Pieces);
        await store.ChangeSettingsAsync(s => s.DarkMode = false);
        Assert.NotNull(js.Db.Row<AppSettings>("settings", "app")); // saved as the one settings row
    }

    [Fact]
    public async Task Old_settings_load_with_the_volume_clamped()
    {
        var (store, _) = await FakeJs.StoreAsync(db => db.Seed("settings", new { Id = "app", Metronome = new { Volume = 1.5 } }));
        Assert.Equal(1, store.Settings.Volume);
    }

    [Fact]
    public async Task Renaming_a_piece_renames_its_logs_in_the_database()
    {
        var piece = new Piece { Name = "Old" };
        var log = new PracticeLog { PieceId = piece.Id, PieceName = "Old" };
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", piece); db.Seed("logs", log); });
        var changed = 0;
        store.Changed += () => changed++;

        var renamed = store.GetPiece(piece.Id)!;
        renamed.Name = "New";
        await store.SavePieceAsync(renamed);

        Assert.Equal("New", js.Db.Row<PracticeLog>("logs", log.Id)!.PieceName);
        Assert.Equal("New", js.Db.Row<Piece>("pieces", piece.Id)!.Name);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Deleting_a_piece_can_keep_its_logs_unlinked()
    {
        var piece = new Piece { Name = "P" };
        var log = new PracticeLog { PieceId = piece.Id, PieceName = "P" };
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", piece); db.Seed("logs", log); });

        await store.DeletePieceAsync(store.Pieces[0], deleteLogs: false);

        Assert.Empty(store.Pieces);
        Assert.Equal(0, js.Db.Count("pieces"));
        var kept = js.Db.Row<PracticeLog>("logs", log.Id)!;
        Assert.Null(kept.PieceId);
        Assert.Equal("P", kept.PieceName);
    }

    [Fact]
    public async Task Deleting_a_piece_can_delete_its_logs()
    {
        var piece = new Piece();
        var (store, js) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", piece);
            db.Seed("logs", new PracticeLog { PieceId = piece.Id }, new PracticeLog { PieceId = "other" });
        });
        await store.DeletePieceAsync(store.Pieces[0], deleteLogs: true);
        Assert.Single(store.Logs);
        Assert.Equal(1, js.Db.Count("logs"));
    }

    [Fact]
    public async Task A_score_file_is_deleted_with_the_last_piece_using_it()
    {
        var a = new Piece { ScoreFileId = "f1" };
        var b = new Piece { ScoreFileId = "f1" };
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", a, b); db.Seed("files", new { Id = "f1" }); });

        await store.DeletePieceAsync(store.GetPiece(a.Id)!, deleteLogs: true);
        Assert.Equal(1, js.Db.Count("files"));
        await store.DeletePieceAsync(store.GetPiece(b.Id)!, deleteLogs: true);
        Assert.Equal(0, js.Db.Count("files"));
    }

    [Fact]
    public async Task Editing_a_log_keeps_when_it_was_first_logged()
    {
        var first = new DateTime(2026, 1, 1, 9, 0, 0);
        var log = new PracticeLog { Logged = first };
        var (store, _) = await FakeJs.StoreAsync(db => db.Seed("logs", log));

        await store.SaveLogAsync(new PracticeLog { Id = log.Id, Value = 100 });
        Assert.Equal(first, store.Logs.Single().Logged);

        var fresh = new PracticeLog();
        await store.SaveLogAsync(fresh);
        Assert.NotNull(fresh.Logged);
    }

    [Fact]
    public async Task Import_replaces_by_id_and_adds_the_rest()
    {
        var piece = new Piece { Name = "Mine" };
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("pieces", piece));

        await store.ImportAsync([new Piece { Id = piece.Id, Name = "Theirs" }, new Piece { Name = "Another" }], [new PracticeLog()],
            [new MetronomePreset()], [new PracticePlan()]);

        Assert.Equal(["Another", "Theirs"], store.Pieces.Select(p => p.Name));
        Assert.Equal(2, js.Db.Count("pieces"));
        Assert.Equal(1, js.Db.Count("logs"));
        Assert.Equal(1, js.Db.Count("presets"));
        Assert.Equal(1, js.Db.Count("plans"));
    }

    [Fact]
    public async Task Delete_all_clears_every_store_but_settings()
    {
        var (store, js) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", new Piece());
            db.Seed("logs", new PracticeLog());
            db.Seed("presets", new MetronomePreset());
            db.Seed("plans", new PracticePlan());
            db.Seed("groups", new PieceGroup());
            db.Seed("files", new { Id = "f" });
            db.Seed("session", new { Id = "planrun" });
            db.Seed("devices", new { Id = "this" });
            db.Seed("settings", new AppSettings());
        });
        await store.ClearAllAsync();
        Assert.Empty(store.Pieces); Assert.Empty(store.Logs); Assert.Empty(store.Presets); Assert.Empty(store.Plans); Assert.Empty(store.Groups);
        foreach (var s in new[] { "pieces", "logs", "presets", "plans", "groups", "files", "session", "devices" }) Assert.Equal(0, js.Db.Count(s));
        Assert.Equal(1, js.Db.Count("settings"));
    }

    [Fact]
    public void The_stores_are_the_ones_db_js_creates()
    {
        // DbStore is what load, save and "Delete all data" go by; db.js's STORES is what the browser creates
        var js = File.ReadAllText(Path.Combine(Repo.Root, "src", "Templing", "wwwroot", "js", "db.js"));
        var list = System.Text.RegularExpressions.Regex.Match(js, @"const STORES = \[([^\]]*)\]").Groups[1].Value;
        var stores = System.Text.RegularExpressions.Regex.Matches(list, "'([a-z]+)'").Select(m => m.Groups[1].Value).Order();
        Assert.Equal(stores, Enum.GetValues<DbStore>().Select(s => s.ToJsonName()).Order());
    }

    [Fact]
    public async Task Pickers_list_recently_logged_pieces_first()
    {
        var never = new Piece { Name = "A never" };
        var old = new Piece { Name = "B old" };
        var recent = new Piece { Name = "C recent" };
        var archived = new Piece { Name = "D archived", Archived = true };
        var (store, _) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", never, old, recent, archived);
            db.Seed("logs",
                new PracticeLog { PieceId = old.Id, Date = new(2026, 1, 1) },
                new PracticeLog { PieceId = recent.Id, Date = new(2026, 2, 1) },
                new PracticeLog { PieceId = archived.Id, Date = new(2026, 3, 1) });
        });
        Assert.Equal(["C recent", "B old", "A never"], store.PiecesByRecent().Select(p => p.Name));
        Assert.Equal("D archived", store.PiecesByRecent(keepId: archived.Id)[0].Name);
    }

    [Fact]
    public async Task FindPieceByName_ignores_case_and_spaces()
    {
        var (store, _) = await FakeJs.StoreAsync(db => db.Seed("pieces", new Piece { Name = "Spain " }));
        Assert.NotNull(store.FindPieceByName("  spain"));
        Assert.Null(store.FindPieceByName("Spai"));
    }

    [Fact]
    public async Task LogsFor_follows_saves_and_deletes_oldest_first()
    {
        var piece = new Piece { Name = "P" };
        var (store, _) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", piece);
            db.Seed("logs", new PracticeLog { PieceId = piece.Id, Date = new DateTime(2026, 3, 2) },
                new PracticeLog { PieceId = piece.Id, Date = new DateTime(2026, 3, 1) }, new PracticeLog { Date = new DateTime(2026, 3, 3) });
        });
        Assert.Equal([1, 2], store.LogsFor(piece.Id).Select(l => l.Date.Day));
        Assert.Empty(store.LogsFor(null));
        Assert.Equal("P", store.GetPiece(piece.Id)!.Name);

        var added = new PracticeLog { PieceId = piece.Id, Date = new DateTime(2026, 3, 5) };
        await store.SaveLogAsync(added);
        Assert.Equal([1, 2, 5], store.LogsFor(piece.Id).Select(l => l.Date.Day));

        await store.DeleteLogAsync(added);
        Assert.Equal(2, store.LogsFor(piece.Id).Count);

        await store.DeletePieceAsync(piece, deleteLogs: false);
        Assert.Empty(store.LogsFor(piece.Id));
        Assert.Null(store.GetPiece(piece.Id));
    }

    [Fact]
    public async Task Importing_replaces_rows_with_the_same_id_and_adds_the_rest()
    {
        var piece = new Piece { Name = "P" };
        var kept = new PracticeLog { PieceId = piece.Id, Notes = "kept" };
        var replaced = new PracticeLog { PieceId = piece.Id, Notes = "old" };
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", piece); db.Seed("logs", kept, replaced); });

        var incoming = Enumerable.Range(0, 2000).Select(_ => new PracticeLog { PieceId = piece.Id })
            .Append(new PracticeLog { Id = replaced.Id, PieceId = piece.Id, Notes = "new" }).ToList();
        await store.ImportAsync([], incoming);

        Assert.Equal(2002, store.Logs.Count);
        Assert.Equal(2002, store.LogsFor(piece.Id).Count);
        Assert.Equal("new", store.Logs.Single(l => l.Id == replaced.Id).Notes);
        Assert.Equal("new", js.Db.Row<PracticeLog>("logs", replaced.Id)!.Notes);
        Assert.Equal(2002, js.Db.Count("logs"));
    }

    [Fact]
    public async Task Piece_stats_are_kept_until_the_data_changes()
    {
        var piece = new Piece { Name = "P", Goal = 100 };
        var (store, _) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", piece);
            db.Seed("logs", new PracticeLog { PieceId = piece.Id, Value = 80, Effort = 3, Date = new DateTime(2026, 3, 1) });
        });
        var p = store.GetPiece(piece.Id)!;
        var first = store.StatsFor(p);
        Assert.Same(first, store.StatsFor(p));
        Assert.Equal(0.8, first.Progress);
        Assert.Equal(3, store.LastRatedFor(p)!.Effort);

        await store.SaveLogAsync(new PracticeLog { PieceId = piece.Id, Value = 90, Effort = 5, Date = new DateTime(2026, 3, 2) });
        Assert.Equal(0.9, store.StatsFor(p).Progress);
        Assert.Equal(5, store.LastRatedFor(p)!.Effort);

        var editing = new Piece { Id = piece.Id, Name = "P", Goal = 200 }; // an unsaved copy with another goal
        Assert.Equal(0.45, store.StatsFor(editing).Progress);
        Assert.Equal(0.9, store.StatsFor(p).Progress);
    }

    sealed record Saved(string Id, int Count);

    [Fact]
    public async Task A_session_row_reads_back_and_one_that_cant_be_read_is_none()
    {
        var (_, js) = await FakeJs.StoreAsync(db => db.Seed("session", new { Id = "old", Count = "many" }));
        var saved = new SessionStore(new IndexedDb(js));
        await saved.PutAsync(new Saved("run", 3));
        Assert.Equal(3, (await saved.GetAsync<Saved>("run"))!.Count);
        Assert.Null(await saved.GetAsync<Saved>("old"));
        Assert.Null(await saved.GetAsync<Saved>("none"));
        await saved.RemoveAsync("run");
        Assert.Null(await saved.GetAsync<Saved>("run"));
    }

    [Fact]
    public async Task Plans_saved_by_an_older_build_load_with_their_trainer_and_are_saved_upgraded()
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("plans", new
        {
            Id = "p", Name = "Old",
            Steps = new object[]
            {
                new { Id = "a", Trainer = true, TrainerStart = 90.0, TrainerEnd = 110.0, TrainerMode = "EveryNBars", TrainerSteps = (int?)4, TrainerEveryBars = 2 },
                new { Id = "b", Trainer = false, TrainerStart = 80.0, TrainerEnd = 120.0, TrainerMode = "OverTime", TrainerSteps = (int?)null, TrainerEveryBars = 4 },
            },
        }));
        var steps = Assert.Single(store.Plans).Steps;
        Assert.Equal((true, 90, 110, RampMode.EveryNBars, 4, 2),
            (steps[0].Piece().Trainer.Enabled, steps[0].Piece().Trainer.Start, steps[0].Piece().Trainer.End, steps[0].Piece().Trainer.Mode, steps[0].Piece().Trainer.Steps, steps[0].Piece().Trainer.EveryBars));
        Assert.False(steps[1].Piece().Trainer.Enabled);

        var row = js.Db.Stores["plans"]["p"]["Steps"]![0]!.AsObject();
        Assert.False(row.ContainsKey("TrainerStart"));
        Assert.Equal(90, row["Trainer"]!["Start"]!.GetValue<double>());
    }

    [Fact]
    public async Task Settings_saved_by_an_older_build_keep_their_volume_and_timer()
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("settings", new
        {
            Id = "app", WeeklyGoalMin = 99,
            Metronome = new { CountIn = false, Volume = 0.4, Timer = new { Enabled = true, WorkMin = 25.0, Rounds = 1 } },
        }));
        Assert.Equal((0.4, 1500, false, 99), (store.Settings.Volume, store.Settings.Timer.WorkSec, store.Settings.Metronome.CountIn, store.Settings.WeeklyGoalMin));
        var row = js.Db.Stores["settings"]["app"];
        Assert.False(row["Metronome"]!.AsObject().ContainsKey("Volume"));
        Assert.Equal(0.4, row["Volume"]!.GetValue<double>());
    }

    [Fact]
    public async Task Pieces_and_custom_metronomes_saved_by_an_older_build_keep_their_tempo_map()
    {
        var (store, js) = await FakeJs.StoreAsync(db =>
        {
            db.Seed("pieces", new { Id = "p", Name = "Old", Sections = new[] { new { Id = "a", Name = "Intro", Bpm = 90.0 } }, PlayThrough = false, Loop = true, Sound = "wood" });
            db.Seed("pieces", new { Id = "bare", Name = "Older" });
            db.Seed("presets", new { Id = "m", Name = "Odd", Sections = new[] { new { Id = "b", Name = "7/8", Bpm = 140.0 } }, Sound = "beep" });
        });
        var piece = store.GetPiece("p")!;
        Assert.Equal(("Intro", 90, false, true, "wood"), (Assert.Single(piece.Map.Sections).Name, piece.Map.Sections[0].Bpm, piece.Map.PlayThrough, piece.Map.Loop, piece.Map.Sound));
        var bare = store.GetPiece("bare")!; // the defaults it had: one section, playing through, no loop
        Assert.Equal((1, true, false), (bare.Map.Sections.Count, bare.Map.PlayThrough, bare.Map.Loop));
        var preset = Assert.Single(store.Presets);
        Assert.Equal(("7/8", true, "beep"), (Assert.Single(preset.Map.Sections).Name, preset.Map.PlayThrough, preset.Map.Sound));

        var row = js.Db.Stores["pieces"]["p"];
        Assert.False(row.ContainsKey("Sections"));
        Assert.Equal("wood", row["Map"]!["Sound"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_free_metronome_saved_by_an_older_build_keeps_its_tempo_map()
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("settings", new { Id = "app", FreeSections = new[] { new { Id = "f", Name = "Free", Bpm = 133.0 } }, FreeSound = "wood" }));
        var free = store.Settings.CopyFreeMap();
        Assert.Equal((133, false, "wood"), (Assert.Single(free.Sections).Bpm, free.PlayThrough, free.Sound));
        Assert.False(js.Db.Stores["settings"]["app"].ContainsKey("FreeSections"));

        var (fresh, _) = await FakeJs.StoreAsync(db => db.Seed("settings", new { Id = "app", FreeSound = "wood" }));
        Assert.Empty(fresh.Settings.CopyFreeMap().Sections); // never changed: FreeSource starts it
    }

    [Fact]
    public async Task Times_saved_in_minutes_by_an_older_build_load_as_whole_seconds()
    {
        var (store, js) = await FakeJs.StoreAsync(db =>
        {
            // 2.05 min is 123 s: a fraction that comes back just under the second when multiplied out
            db.Seed("plans", new { Id = "p", Name = "Old", TotalMinutes = 9.0, Steps = new[] { new { Id = "a", Minutes = 2.05, Rounds = 3, RestMin = 0.5, WorkMinutes = 6.15, TotalMinutes = 7.15 } } });
            db.Seed("settings", new
            {
                Id = "app",
                Metronome = new { Interval = new { Enabled = true, WorkMin = 2.05, RestMin = 1.0, Rounds = 2 }, Training = new { DurationMin = 7.5 } },
                Timer = new { Enabled = true, WorkMin = 25.0, Rounds = 1 },
                TimerIntervalPresets = new[] { new { WorkMin = 0.5, RestMin = 0.25, Rounds = 8 } },
            });
        });
        var step = Assert.Single(Assert.Single(store.Plans).Steps).Work();
        Assert.Equal((123, 30, 3), (step.WorkSec, step.RestSec, step.Rounds));
        var s = store.Settings;
        Assert.Equal((123, 60), (s.Metronome.Interval.WorkSec, s.Metronome.Interval.RestSec));
        Assert.Equal(450, s.Metronome.Training.DurationSec);
        Assert.Equal(1500, s.Timer.WorkSec);
        Assert.Equal((30, 15, 8), (s.TimerIntervalPresets![0].WorkSec, s.TimerIntervalPresets[0].RestSec, s.TimerIntervalPresets[0].Rounds));

        var row = js.Db.Stores["plans"]["p"];
        Assert.False(row.ContainsKey("TotalMinutes"));
        var saved = row["Steps"]![0]!.AsObject();
        Assert.DoesNotContain(saved, kv => kv.Key is "Minutes" or "RestMin" or "WorkMinutes" or "TotalMinutes");
        Assert.Equal(123, saved["WorkSec"]!.GetValue<int>());
    }

    // ---- rows are never changed in place ----

    [Fact]
    public async Task An_update_saves_a_copy_and_leaves_the_row_it_was_given_alone()
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("pieces", new Piece { Id = "a", Name = "A" }));
        var before = store.GetPiece("a")!;
        var changes = 0;
        store.Changed += () => changes++;

        var saved = await store.UpdatePieceAsync(before, p => p.Favourite = true);

        Assert.False(before.Favourite);
        Assert.True(saved.Favourite);
        Assert.Same(saved, store.GetPiece("a"));
        Assert.True(js.Db.Row<Piece>("pieces", "a")!.Favourite);
        Assert.Equal(1, changes);
        // from an old copy, the stored row is what's changed: nothing saved since is undone
        var again = await store.UpdatePieceAsync(before, p => p.Archived = true);
        Assert.True(again.Favourite && again.Archived);
    }

    [Fact]
    public async Task An_update_never_brings_back_a_deleted_row()
    {
        var (store, js) = await FakeJs.StoreAsync(db => db.Seed("pieces", new Piece { Id = "a", Name = "A" }));
        var held = store.GetPiece("a")!;
        await store.DeletePieceAsync(held, deleteLogs: true);

        Assert.Same(held, await store.UpdatePieceAsync(held, p => p.Favourite = true));
        Assert.Empty(store.Pieces);
        Assert.Null(js.Db.Row<Piece>("pieces", "a"));
    }

    [Fact]
    public async Task A_write_that_fails_leaves_the_store_as_it_was()
    {
        var log = new PracticeLog { Id = "l", PieceId = "a", PieceName = "A" };
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", new Piece { Id = "a", Name = "A" }); db.Seed("logs", log); });
        js.Db.FailWrites = true;

        await Assert.ThrowsAsync<Microsoft.JSInterop.JSException>(() => store.UpdatePieceAsync(store.GetPiece("a")!, p => p.Name = "B"));
        await Assert.ThrowsAsync<Microsoft.JSInterop.JSException>(() => store.DeletePieceAsync(store.GetPiece("a")!, deleteLogs: true));

        Assert.Equal("A", store.GetPiece("a")!.Name);
        Assert.Equal("A", Assert.Single(store.Logs).PieceName);
    }

    [Fact]
    public async Task A_piece_s_logs_go_with_it_in_one_write_or_stay_as_free_practice()
    {
        var logs = Enumerable.Range(0, 50).Select(i => new PracticeLog { Id = $"l{i}", PieceId = i < 40 ? "a" : "b", PieceName = "A" }).ToArray();
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", new Piece { Id = "a", Name = "A" }, new Piece { Id = "b", Name = "B" }); db.Seed("logs", logs); });

        await store.DeletePieceAsync(store.GetPiece("a")!, deleteLogs: true);
        Assert.Equal(10, store.Logs.Count);
        Assert.Single(js.Db.Calls, c => c.fn == "removeMany");
        Assert.DoesNotContain(js.Db.Calls, c => c.fn == "remove" && (string)c.args[0]! == "logs");

        await store.DeletePieceAsync(store.GetPiece("b")!, deleteLogs: false);
        Assert.All(store.Logs, l => Assert.Null(l.PieceId));
        Assert.All(store.Logs, l => Assert.Equal("A", l.PieceName));
        Assert.Null(js.Db.Row<PracticeLog>("logs", "l45")!.PieceId);
    }
}
