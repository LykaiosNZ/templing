using Microsoft.AspNetCore.Components;

namespace Templing.Tests;

public class PlanRunnerTests
{
    sealed class FakeNav : NavigationManager
    {
        public FakeNav() => Initialize("http://localhost/", "http://localhost/");
        protected override void NavigateToCore(string uri, bool forceLoad) => Uri = ToAbsoluteUri(uri).ToString();
    }

    static readonly Piece PieceA = new() { Id = "a", Name = "A" }, PieceB = new() { Id = "b", Name = "B" };

    static PracticePlan NewPlan() => new()
    {
        Id = "p", Name = "Routine",
        Steps =
        [
            new PieceStep { Id = "s1", PieceId = "a", WorkSec = 300 },
            new RestStep { Id = "s2", DurationSec = 120 },
            new PieceStep { Id = "s3", PieceId = "b", WorkSec = 600 },
        ],
    };

    static async Task<(PlanRunner runner, DataStore store, FakeJs js, FakeNav nav)> Init()
    {
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", PieceA, PieceB); db.Seed("plans", NewPlan()); });
        var nav = new FakeNav();
        var runner = (await Practice.StartAsync(js, store)).Runner(store, nav);
        await runner.StartAsync(store.GetPlan("p")!);
        return (runner, store, js, nav);
    }

    /// <summary>A copy of the run's plan, as the plan dialog edits it.</summary>
    static PracticePlan Copy(PracticePlan p) =>
        System.Text.Json.JsonSerializer.Deserialize<PracticePlan>(System.Text.Json.JsonSerializer.Serialize(p, DataStore.Json), DataStore.Json)!;

    [Fact]
    public async Task A_session_only_edit_changes_the_run_but_not_the_saved_plan()
    {
        var (runner, store, js, _) = await Init();
        var edited = Copy(runner.Plan!);
        edited.Steps[2].Work().WorkSec = 1200;

        Assert.False(runner.ChangesCurrentStep(edited));
        await runner.ApplyEditAsync(edited, savePlan: false);

        Assert.True(runner.EditedForSession);
        Assert.Equal(1200, runner.Plan!.Steps[2].Work().WorkSec);
        Assert.Equal(600, store.GetPlan("p")!.Steps[2].Work().WorkSec);
        Assert.Equal(600, js.Db.Row<PracticePlan>("plans", "p")!.Steps[2].Work().WorkSec);
    }

    [Fact]
    public async Task A_session_only_edit_survives_a_refresh()
    {
        var (runner, store, js, _) = await Init();
        var edited = Copy(runner.Plan!);
        edited.Steps.RemoveAt(1);
        await runner.ApplyEditAsync(edited, savePlan: false);

        var restored = (await Practice.StartAsync(js, store)).Runner(store, new FakeNav());
        await restored.RestoreAsync();

        Assert.True(restored.EditedForSession);
        Assert.Equal(["s1", "s3"], restored.Plan!.Steps.Select(s => s.Id));
        Assert.Equal(3, store.GetPlan("p")!.Steps.Count);
    }

    [Fact]
    public async Task A_session_only_edit_saved_by_an_older_build_survives_the_update()
    {
        var (runner, store, js, _) = await Init();
        var edited = Copy(runner.Plan!);
        edited.Steps.RemoveAt(1);
        await runner.ApplyEditAsync(edited, savePlan: false);
        // as builds before backup format 7 saved a step's trainer
        var step = js.Db.Stores["session"]["planrun"]["Edited"]!["Steps"]![0]!.AsObject();
        step["Trainer"] = true; step["TrainerStart"] = 95.0; step["TrainerEnd"] = 115.0;

        var restored = (await Practice.StartAsync(js, store)).Runner(store, new FakeNav());
        await restored.RestoreAsync();

        Assert.True(restored.EditedForSession);
        Assert.Equal(["s1", "s3"], restored.Plan!.Steps.Select(s => s.Id));
        var trainer = restored.Plan.Steps[0].Piece().Trainer;
        Assert.Equal((true, 95, 115), (trainer.Enabled, trainer.Start, trainer.End));
    }

    [Fact]
    public async Task Saving_to_the_plan_keeps_its_star()
    {
        var (runner, store, js, _) = await Init();
        var edited = Copy(runner.Plan!);
        store.GetPlan("p")!.Favourite = true; // starred on the Plans page while the dialog was open
        edited.Name = "Morning";

        await runner.ApplyEditAsync(edited, savePlan: true);

        Assert.False(runner.EditedForSession);
        Assert.Equal("Morning", js.Db.Row<PracticePlan>("plans", "p")!.Name);
        Assert.True(store.GetPlan("p")!.Favourite);
    }

    [Fact]
    public async Task The_run_follows_the_current_step_when_steps_move()
    {
        var (runner, _, _, _) = await Init();
        await runner.GoToAsync(1); // the rest
        var edited = Copy(runner.Plan!);
        edited.Steps.Insert(0, new PieceStep { Id = "s0", PieceId = "b" });

        await runner.ApplyEditAsync(edited, savePlan: false);

        Assert.Equal(2, runner.Index);
        Assert.Equal("s2", runner.Current?.Id);
    }

    [Fact]
    public async Task Removing_the_current_step_moves_on_to_the_next_one_left()
    {
        var (runner, _, _, nav) = await Init();
        var edited = Copy(runner.Plan!);
        edited.Steps.RemoveAt(0);

        Assert.True(runner.ChangesCurrentStep(edited));
        await runner.ApplyEditAsync(edited, savePlan: false);

        Assert.Equal("s2", runner.Current?.Id);
        Assert.Equal(0, runner.Index);
        Assert.Equal("http://localhost/timer", nav.Uri); // was on the removed step's page: goes to the new one
    }

    [Fact]
    public async Task Changing_the_current_step_counts_as_a_change_to_it()
    {
        var (runner, _, _, _) = await Init();
        var edited = Copy(runner.Plan!);
        Assert.False(runner.ChangesCurrentStep(edited));
        edited.Steps[0].Piece().StartTempo = 90;
        Assert.True(runner.ChangesCurrentStep(edited));
    }

    [Theory]
    [InlineData(false, StepState.Ready)]
    [InlineData(true, StepState.Running)]
    public async Task The_next_piece_step_starts_by_itself_only_with_the_setting_on(bool autoStart, StepState expected)
    {
        var (runner, store, _, nav) = await Init();
        await store.ChangeSettingsAsync(s => s.AutoStartPlanSteps = autoStart);
        await runner.GoToAsync(1); // the rest, which starts by itself either way
        Assert.Equal(StepState.Running, runner.State);

        await runner.AdvanceAsync(); // the rest ran out

        Assert.Equal("s3", runner.Current?.Id);
        Assert.Equal(expected, runner.State);
        Assert.Equal("http://localhost/metronome/piece/b", nav.Uri);
    }

    [Fact]
    public async Task Skipping_to_a_piece_step_waits_for_start_even_with_auto_start_on()
    {
        var (runner, store, _, _) = await Init();
        await store.ChangeSettingsAsync(s => s.AutoStartPlanSteps = true);
        await runner.GoToAsync(1);
        await runner.SkipAsync();
        Assert.Equal("s3", runner.Current?.Id);
        Assert.Equal(StepState.Ready, runner.State);
    }

    [Theory]
    [InlineData(false, StepState.Ready)]
    [InlineData(true, StepState.Running)]
    public async Task Skip_and_Back_start_a_piece_step_only_with_their_setting_on(bool onSkip, StepState expected)
    {
        var (runner, store, _, _) = await Init();
        await store.ChangeSettingsAsync(s => s.AutoStartPlanStepsOnSkip = onSkip);
        await runner.GoToAsync(1);

        await runner.SkipAsync();
        Assert.Equal("s3", runner.Current?.Id);
        Assert.Equal(expected, runner.State);

        await runner.GoToAsync(1);
        await runner.BackAsync();
        Assert.Equal("s1", runner.Current?.Id);
        Assert.Equal(expected, runner.State);
    }

    [Fact]
    public async Task Jumping_to_a_step_waits_for_start_with_the_Skip_setting_on()
    {
        var (runner, store, _, _) = await Init();
        await store.ChangeSettingsAsync(s => s.AutoStartPlanStepsOnSkip = true);
        await runner.GoToAsync(2);
        Assert.Equal(StepState.Ready, runner.State);
    }

    // ---- free practice ----

    /// <summary>A run on a plan whose second step is free practice (2 × 5 min, 1 min rest), with that step loaded.</summary>
    static async Task<(PlanRunner runner, Practice p, DataStore store, FakeJs js, FakeNav nav)> InitFree()
    {
        var plan = new PracticePlan
        {
            Id = "f", Name = "Free",
            Steps =
            [
                new PieceStep { Id = "s1", PieceId = "a", WorkSec = 300, Trainer = new() { Enabled = true } },
                new FreeStep { Id = "free", WorkSec = 300, Rounds = 2, RestSec = 60 },
            ],
        };
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", PieceA, PieceB); db.Seed("plans", plan); });
        var p = await Practice.StartAsync(js, store);
        var nav = new FakeNav();
        var runner = p.Runner(store, nav);
        await runner.StartAsync(store.GetPlan("f")!);
        await runner.GoToAsync(1); // from a piece step with a trainer: the free step must let go of it
        return (runner, p, store, js, nav);
    }

    [Fact]
    public async Task A_free_step_pins_its_intervals_and_nothing_else()
    {
        var (runner, p, _, _, nav) = await InitFree();
        Assert.Equal("Free practice", runner.Describe(runner.Current));
        Assert.True(p.Clock.IntervalsPinned);
        Assert.Equal(new Intervals(true, 300, 60, 2), p.Metro.EffectiveIntervals);
        Assert.Equal(new Intervals(true, 300, 60, 2), p.Timer.EffectiveIntervals); // on the Timer too
        Assert.False(p.Metro.TrainingPinned);
        Assert.Equal("http://localhost/metronome/piece/a", nav.Uri); // already on a practice page: stays
    }

    [Fact]
    public async Task A_free_step_counts_time_across_pieces()
    {
        var (runner, p, _, _, _) = await InitFree();
        p.Playing(60);
        Assert.Equal(StepState.Running, runner.State);
        p.Stopped(120);
        Assert.Equal(StepState.Ready, runner.State);

        await p.Metro.LoadPieceAsync(PieceB); // another piece: a new session, but the same step
        Assert.Equal(0, p.Session.ActiveSec);
        Assert.True(p.Clock.IntervalsPinned);
        p.Playing(30);

        Assert.Equal(150, runner.FreeElapsedSec);
    }

    [Fact]
    public async Task A_free_step_finishes_when_its_intervals_do_and_always_asks()
    {
        var (runner, p, store, _, _) = await InitFree();
        await store.ChangeSettingsAsync(s => s.AutoLogPlanSteps = true); // only you know what a free step was spent on
        p.Prompts.SaveLogs = false;

        p.Playing(100);
        p.Finished(FinishReason.Training, 100); // the user's own trainer reached its target: not the step's end
        Assert.Empty(p.Prompts.Logs);
        Assert.Equal(StepState.Ready, runner.State);

        p.Playing(600);
        p.Finished(FinishReason.Interval, 600);
        var offered = Assert.Single(p.Prompts.Logs);
        Assert.Equal(700, offered.DurationSec); // all of the step's time, across both runs
        Assert.Equal(LogSource.Plan, offered.Source);
        Assert.Empty(store.Logs); // backed out: discarded
        Assert.NotNull(runner.Summary); // and on: it was the last step
    }

    // ---- logging steps ----

    /// <summary>The first step (piece A, 5 min) running, with <paramref name="sec"/> practised.</summary>
    static async Task<(PlanRunner runner, Practice p, DataStore store)> InitPlaying(double sec)
    {
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", PieceA, PieceB); db.Seed("plans", NewPlan()); });
        var p = await Practice.StartAsync(js, store);
        var runner = p.Runner(store, new FakeNav());
        await runner.StartAsync(store.GetPlan("p")!);
        p.Playing(sec);
        return (runner, p, store);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_piece_step_that_reaches_its_end_is_logged_once_and_the_plan_moves_on(bool autoLog)
    {
        var (runner, p, store) = await InitPlaying(300);
        await store.ChangeSettingsAsync(s => s.AutoLogPlanSteps = autoLog);

        p.Finished(FinishReason.Interval, 300);

        var log = Assert.Single(store.Logs);
        Assert.Equal((LogSource.Plan, "p", (int?)300), (log.Source, log.PlanId, log.DurationSec));
        Assert.Equal(autoLog ? 0 : 1, p.Prompts.Logs.Count); // auto-log saves it without asking
        Assert.Equal((1, 300), (runner.Logs, runner.LoggedSec)); // counted once
        Assert.Equal(0, p.Session.ActiveSec);
        Assert.Contains("s1", runner.Completed);
        Assert.Equal("s2", runner.Current?.Id);
    }

    [Fact]
    public async Task Backing_out_of_a_finished_step_s_log_discards_it_and_moves_on()
    {
        var (runner, p, store) = await InitPlaying(300);
        p.Prompts.SaveLogs = false;

        p.Finished(FinishReason.Interval, 300);

        Assert.Empty(store.Logs);
        Assert.Equal(0, p.Session.ActiveSec);
        Assert.Equal("s2", runner.Current?.Id);
    }

    [Fact]
    public async Task Finishing_a_step_early_asks_even_with_auto_log_on_and_backing_out_stays()
    {
        var (runner, p, store) = await InitPlaying(120);
        await store.ChangeSettingsAsync(s => s.AutoLogPlanSteps = true);
        p.Stopped(120);
        p.Prompts.SaveLogs = false;

        await runner.FinishStepAsync();
        Assert.Single(p.Prompts.Logs);
        Assert.Equal("s1", runner.Current?.Id);

        p.Prompts.SaveLogs = true;
        await runner.FinishStepAsync();
        Assert.Equal(120, Assert.Single(store.Logs).DurationSec);
        Assert.Equal("s2", runner.Current?.Id);
    }

    [Theory]
    [InlineData(null, false, 120)] // keep going: stays, time kept
    [InlineData(false, true, 0)]   // discard
    [InlineData(true, true, 0)]    // log (through the dialog)
    public async Task Leaving_a_step_with_practice_time_asks_to_log_or_discard_it(bool? answer, bool leaves, double left)
    {
        var (runner, p, store) = await InitPlaying(120);
        p.Prompts.LogOrDiscard = answer;

        Assert.Equal(leaves, await runner.ConfirmLeaveAsync("Leave this step"));

        Assert.Equal(["Leave this step?"], p.Prompts.Asked);
        Assert.Equal(left, p.Session.ActiveSec);
        if (answer == null) Assert.True(p.Clock.IsRunning && !p.Clock.IsPaused, "paused while asking, and Keep going carries on");
        Assert.Equal(answer == true ? 1 : 0, store.Logs.Count);
    }

    [Fact]
    public async Task Leaving_a_running_rest_asks_to_stop_it()
    {
        var (runner, p, _) = await InitPlaying(0);
        await runner.GoToAsync(1);
        p.Resting();

        Assert.False(await runner.ConfirmLeaveAsync("Leave this step"));
        Assert.True(p.Clock.IsRunning && !p.Clock.IsPaused, "Keep going carries on");
        p.Prompts.Confirm = true;
        Assert.True(await runner.ConfirmLeaveAsync("Leave this step"));
        Assert.Equal(2, p.Prompts.Asked.Count);
    }

    [Fact]
    public async Task A_session_logged_on_its_own_during_a_piece_step_counts_for_the_plan()
    {
        var (runner, p, store) = await InitPlaying(90);

        Assert.True(await p.Settler.LogAsync()); // the L key, or the app bar's Log practice

        Assert.Equal("p", Assert.Single(store.Logs).PlanId);
        Assert.Equal((1, 90), (runner.Logs, runner.LoggedSec));
    }

    [Fact]
    public async Task A_session_logged_during_a_rest_counts_for_the_plan_once()
    {
        var (runner, p, store) = await InitPlaying(90);
        await runner.GoToAsync(1); // straight to the rest, the piece's time left in the session

        Assert.True(await p.Settler.LogAsync());

        Assert.Equal("p", Assert.Single(store.Logs).PlanId);
        Assert.Equal((1, 90), (runner.Logs, runner.LoggedSec));
    }

    [Fact]
    public async Task A_step_that_logs_itself_needs_nothing_to_answer_questions()
    {
        var (runner, p, store) = await InitPlaying(300);
        await store.ChangeSettingsAsync(s => s.AutoLogPlanSteps = true);
        p.Settler.Prompts = null; // the note that it was logged has nowhere to go: it's dropped

        p.Finished(FinishReason.Interval, 300);

        Assert.Single(store.Logs);
        Assert.Equal("s2", runner.Current?.Id);
    }

    [Fact]
    public async Task A_log_of_something_else_during_a_piece_step_isn_t_the_plan_s()
    {
        var (runner, _, store) = await InitPlaying(90);

        await store.SaveLogAsync(PracticeLog.For(PieceB, store.Time.Today)); // from the Library, say

        Assert.Equal((0, 0), (runner.Logs, runner.LoggedSec));
    }

    [Fact]
    public async Task Practice_logged_during_a_free_step_counts_for_the_plan_and_isn_t_unlogged_any_more()
    {
        var (runner, p, store, _, _) = await InitFree();
        p.Playing(100);
        p.Stopped(100);

        await store.SaveLogAsync(new PracticeLog { PieceId = "a", PieceName = "A", DurationSec = 60 });

        Assert.Equal(1, runner.Logs);
        Assert.Equal(60, runner.LoggedSec);
        Assert.Equal(40, runner.FreeUnloggedSec);
    }

    [Fact]
    public async Task A_free_step_s_time_survives_a_refresh_but_not_a_new_step()
    {
        var (_, p, store, js, _) = await InitFree();
        p.Playing(90);
        p.Stopped(90);

        var p2 = await Practice.StartAsync(js, store);
        var restored = p2.Runner(store, new FakeNav());
        await restored.RestoreAsync();
        Assert.Equal(90, restored.FreeElapsedSec);
        Assert.True(p2.Clock.IntervalsPinned);

        await restored.GoToAsync(0);
        await restored.GoToAsync(1);
        Assert.Equal(0, restored.FreeElapsedSec);
    }
    [Fact]
    public async Task During_a_plan_Log_practice_keeps_the_step_s_piece_and_has_nothing_to_log_in_a_rest()
    {
        var plan = NewPlan();
        plan.Steps[0].Piece().SectionId = "s1";
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", PieceA, PieceB); db.Seed("plans", plan); });
        var p = await Practice.StartAsync(js, store);
        var runner = p.Runner(store, new FakeNav());
        p.Prompts.SaveLogs = false;
        await runner.StartAsync(store.GetPlan("p")!);

        await p.Settler.LogPracticeAsync();
        Assert.Equal("a", p.Prompts.Logs[^1].PieceId);
        Assert.Equal("s1", p.Prompts.Logs[^1].SectionId);
        Assert.True(p.Prompts.PieceFixed[^1]);

        await runner.GoToAsync(1); // a rest
        Assert.True(p.Settler.NothingToLog);
        var shown = p.Prompts.Logs.Count;
        await p.Settler.LogPracticeAsync();
        Assert.Equal(shown, p.Prompts.Logs.Count);

        await runner.EndAsync();
        Assert.False(p.Settler.NothingToLog);
    }

    [Fact]
    public async Task A_step_on_one_section_keeps_looping_it_when_the_piece_is_saved_meanwhile()
    {
        var song = new Piece { Id = "a", Name = "A", Map = { PlayThrough = true, Sections = [new Section { Id = "x" }, new Section { Id = "y" }] } };
        var plan = NewPlan();
        plan.Steps[0].Piece().SectionId = "y";
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", song); db.Seed("plans", plan); });
        var p = await Practice.StartAsync(js, store);
        var runner = p.Runner(store, new FakeNav());
        await runner.StartAsync(store.GetPlan("p")!);
        Assert.False(p.Metro.PlayThrough);

        await p.Metro.SetSoundAsync("wood"); // saved on the piece, from the metronome
        await store.UpdatePieceAsync(store.GetPiece("a")!, x => x.Favourite = true);

        Assert.Same(store.GetPiece("a"), p.Session.Piece);
        Assert.False(p.Metro.PlayThrough);
        Assert.Equal(1, p.Metro.CurrentStep);
        Assert.True(store.GetPiece("a")!.Map.PlayThrough); // the piece's own playback is untouched
    }

    [Fact]
    public async Task A_stopped_piece_step_s_time_survives_a_refresh()
    {
        var (store, js) = await FakeJs.StoreAsync(db => { db.Seed("pieces", PieceA, PieceB); db.Seed("plans", NewPlan()); });
        var p = await Practice.StartAsync(js, store);
        var runner = p.Runner(store, new FakeNav());
        await runner.StartAsync(store.GetPlan("p")!);
        await runner.StartStepAsync();
        p.Playing(70);
        p.Stopped(70);

        var p2 = await Practice.StartAsync(js, store);
        await p2.Session.RestoreAsync(); // as MainLayout does, before the run
        var restored = p2.Runner(store, new FakeNav());
        await restored.RestoreAsync();
        Assert.Equal("s1", restored.Current?.Id);
        Assert.Equal(70, restored.UnloggedSec);
        Assert.True(restored.HasUnlogged);
    }

    [Fact]
    public async Task A_free_step_s_playing_run_survives_a_dropped_tab()
    {
        var (_, p, store, js, _) = await InitFree();
        p.Playing(30);
        p.Stopped(30);
        await p.Metro.StartAsync();
        p.Playing(PracticeSession.SaveEverySec + 5); // the tab is dropped while this run plays

        var p2 = await Practice.StartAsync(js, store);
        await p2.Session.RestoreAsync();
        var restored = p2.Runner(store, new FakeNav());
        await restored.RestoreAsync();
        Assert.Equal(30 + PracticeSession.SaveEverySec + 5, restored.FreeElapsedSec);
        Assert.Equal(restored.FreeElapsedSec, p2.Session.ActiveSec);
        Assert.True(restored.HasUnlogged);
    }

    [Fact]
    public async Task A_session_logged_while_a_plan_runs_belongs_to_it()
    {
        var (runner, store, js, _) = await Init();
        var practice = await Practice.StartAsync(js, store);
        var during = practice.Runner(store, new FakeNav());
        await during.StartAsync(store.GetPlan("p")!);

        var log = practice.Session.BuildLog();
        Assert.Equal("p", log.PlanId);
        Assert.Equal("Routine", log.PlanName);

        await during.EndAsync();
        Assert.Null(practice.Session.BuildLog().PlanId);
    }

    [Fact]
    public async Task A_log_made_during_a_free_step_is_marked_as_the_plan_s()
    {
        var (_, _, store, js, _) = await InitFree();

        // Log practice with nothing loaded: not a session log, so not marked until the runner sees it
        await store.SaveLogAsync(new PracticeLog { Id = "manual", PieceId = "a", PieceName = "A", DurationSec = 60 });

        Assert.Equal("f", store.Logs.Single(l => l.Id == "manual").PlanId);
        Assert.Equal("f", js.Db.Row<PracticeLog>("logs", "manual")!.PlanId);
        Assert.Equal(["manual"], store.LogsForPlan("f").Select(l => l.Id));
    }

    [Fact]
    public async Task Logs_made_outside_a_run_aren_t_marked()
    {
        var (runner, store, _, _) = await Init();
        await runner.EndAsync();

        await store.SaveLogAsync(new PracticeLog { Id = "later", PieceId = "a", PieceName = "A", DurationSec = 60 });

        Assert.Null(store.Logs.Single(l => l.Id == "later").PlanId);
        Assert.Empty(store.LogsForPlan("p"));
    }
    static bool Leaves(PlanRunner runner, string path) => runner.WouldLeaveStep(Routes.ParsePractice(path));

    [Fact]
    public async Task Opening_another_piece_leaves_a_piece_step()
    {
        var (runner, _, _, _) = await Init(); // on s1, piece a

        Assert.True(Leaves(runner, "metronome/piece/b"));
        Assert.True(Leaves(runner, "timer/piece/b"));
        Assert.True(Leaves(runner, "metronome/preset/x"));
        Assert.True(Leaves(runner, "metronome/free"));
        Assert.True(Leaves(runner, "timer/free?from=library"));
        // its own piece, on any section or page, and pages that load nothing
        Assert.False(Leaves(runner, "metronome/piece/a"));
        Assert.False(Leaves(runner, "Metronome/piece/a/other-section"));
        Assert.False(Leaves(runner, "timer/piece/a"));
        Assert.False(Leaves(runner, "metronome"));
        Assert.False(Leaves(runner, "timer"));
        Assert.False(Leaves(runner, "library/b"));
    }

    [Fact]
    public async Task Opening_any_piece_leaves_a_rest_step()
    {
        var (runner, _, _, _) = await Init();
        await runner.GoToAsync(1); // the rest

        Assert.True(Leaves(runner, "metronome/piece/b"));
        Assert.True(Leaves(runner, "metronome/piece/a"));
        Assert.False(Leaves(runner, "timer"));
    }

    [Fact]
    public async Task A_free_step_can_open_anything_and_no_run_holds_anything()
    {
        var (free, _, _, _, _) = await InitFree();
        Assert.False(Leaves(free, "metronome/piece/b"));
        Assert.False(Leaves(free, "timer/free"));

        var (runner, _, _, _) = await Init();
        await runner.EndAsync();
        Assert.False(Leaves(runner, "metronome/piece/b"));
    }

    [Fact]
    public async Task The_runner_s_own_moves_don_t_leave_the_step()
    {
        var (runner, _, _, nav) = await Init();
        bool Here() => Leaves(runner, nav.ToBaseRelativePath(nav.Uri));
        Assert.False(Here()); // started on a piece step
        await runner.AdvanceAsync();
        Assert.True(runner.Current is RestStep);
        Assert.False(Here());
        await runner.AdvanceAsync();
        Assert.Equal("s3", runner.Current?.Id);
        Assert.False(Here());
        var edited = Copy(runner.Plan!);
        edited.Steps[2].Piece().PieceId = "a"; // the current step changed: it loads again, on its new page
        await runner.ApplyEditAsync(edited, savePlan: false);
        Assert.False(Here());

        var (free, _, _, _, freeNav) = await InitFree();
        Assert.False(free.WouldLeaveStep(Routes.ParsePractice(freeNav.ToBaseRelativePath(freeNav.Uri))));
    }

    [Fact]
    public async Task Opening_a_piece_in_a_running_rest_asks_to_end_the_plan()
    {
        var (runner, p, _) = await InitPlaying(0);
        await runner.GoToAsync(1);
        p.Resting();

        Assert.False(await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/piece/a")));
        Assert.True(runner.Active);
        Assert.True(p.Clock.IsRunning && !p.Clock.IsPaused, "Keep going carries on with the rest");
        p.Prompts.Confirm = true;
        Assert.True(await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/piece/a")));
        Assert.False(runner.Active);
        Assert.Equal(["End plan?", "End plan?"], p.Prompts.Asked);
    }

    [Theory]
    [InlineData(true)]  // log
    [InlineData(false)] // discard
    public async Task Another_navigation_while_asking_leaves_the_plan_running(bool answer)
    {
        // Back pressed with the question open: that navigation isn't happening, so whatever the answer, nothing ends
        var (runner, p, store) = await InitPlaying(120);
        p.Prompts.LogOrDiscard = answer;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.False(await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/piece/b"), cancelled.Token));

        Assert.True(runner.Active);
        Assert.Equal(120, p.Session.ActiveSec);
        Assert.Empty(store.Logs);
    }

    [Theory]
    [InlineData(null, false)] // keep going: the plan carries on
    [InlineData(false, true)] // discard, and end it
    [InlineData(true, true)]  // log, and end it
    public async Task Opening_another_piece_mid_step_asks_to_end_the_plan(bool? answer, bool opens)
    {
        var (runner, p, store) = await InitPlaying(120);
        p.Prompts.LogOrDiscard = answer;

        Assert.Equal(opens, await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/piece/b")));

        Assert.Equal(["End plan?"], p.Prompts.Asked);
        Assert.Equal(!opens, runner.Active);
        Assert.Equal(answer == true ? 1 : 0, store.Logs.Count);
        if (answer == null) Assert.True(p.Clock.IsRunning && !p.Clock.IsPaused, "paused while asking, and Keep going carries on");
        else Assert.False(p.Clock.IntervalsPinned, "the step's intervals are unpinned");
    }

    [Fact]
    public async Task Opening_another_piece_before_starting_the_step_asks_too()
    {
        var (runner, p, _) = await InitPlaying(0);
        p.Stopped(0); // ready, not started

        Assert.False(await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/free")));
        Assert.True(runner.Active);
        p.Prompts.Confirm = true;
        Assert.True(await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/free")));
        Assert.False(runner.Active);
        Assert.Equal(["End plan?", "End plan?"], p.Prompts.Asked);
    }

    [Fact]
    public async Task Opening_the_step_s_own_piece_asks_nothing()
    {
        var (runner, p, _) = await InitPlaying(120);

        Assert.True(await runner.ConfirmOpenAsync(Routes.ParsePractice("metronome/piece/a")));
        Assert.True(runner.Active);
        Assert.Empty(p.Prompts.Asked);
    }
}
