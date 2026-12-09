namespace Templing.Tests;

/// <summary>Which speed trainer is in use, and which of them a change reaches (<see cref="TrainerChoice"/>).</summary>
public class TrainerChoiceTests
{
    static async Task<(TrainerChoice trainer, SettingsService settings)> Start()
    {
        var (store, _) = await FakeJs.StoreAsync();
        await store.ChangeSettingsAsync(s => { s.Metronome.Training.Start = 60; s.Metronome.Training.End = 90; s.Metronome.Training.EveryBars = 2; s.Metronome.Training.Enabled = true; });
        var settings = new SettingsService(store, TestFire.Throw);
        return (new TrainerChoice(settings), settings);
    }

    [Fact]
    public async Task A_piece_lays_its_start_and_goal_over_yours_and_never_saves_them()
    {
        var (trainer, settings) = await Start();
        trainer.Opened(new Opening(Tempo: 100, TrainTo: 120));
        Assert.Equal((100.0, 120.0, 2), (trainer.Current.Start, trainer.Current.End, trainer.Current.EveryBars));

        trainer.Change(t => t.End = 130);
        Assert.Equal(130, trainer.Current.End);
        Assert.Equal(90, settings.Current.Metronome.Training.End);

        trainer.Opened(new Opening(Tempo: 100));  // nothing to train to: yours again
        Assert.Equal(90, trainer.Current.End);
    }

    [Fact]
    public async Task Switching_a_pieces_trainer_off_also_switches_yours()
    {
        var (trainer, settings) = await Start();
        trainer.Opened(new Opening(Tempo: 100, TrainTo: 120));
        Assert.True(trainer.Current.Enabled);   // it follows your switch
        trainer.Change(t => t.Enabled = false);
        await settings.FlushAsync();
        Assert.False(settings.Current.Metronome.Training.Enabled);
    }

    [Fact]
    public async Task A_pinned_trainer_wins_until_unpinned_and_takes_the_changes()
    {
        var (trainer, settings) = await Start();
        trainer.Opened(new Opening(Tempo: 100, TrainTo: 120));
        trainer.Pin(new TrainingSettings { Enabled = true, Start = 70, End = 80 });
        Assert.True(trainer.Pinned);
        Assert.Equal(70, trainer.Current.Start);

        trainer.EndRamp();
        Assert.False(trainer.Current.Enabled);
        await settings.FlushAsync();
        Assert.True(settings.Current.Metronome.Training.Enabled); // the pinned one ended, not yours

        Assert.True(trainer.Unpin());
        Assert.False(trainer.Unpin());
        Assert.Equal(100, trainer.Current.Start);
    }

    [Fact]
    public async Task With_nothing_laid_over_changes_are_yours_and_saved()
    {
        var (trainer, settings) = await Start();
        trainer.Change(t => t.Start = 65);
        await settings.FlushAsync();
        Assert.Equal(65, settings.Current.Metronome.Training.Start);
    }
}
