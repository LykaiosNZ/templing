namespace Templing.Tests;

public class SettingsServiceTests
{
    [Fact]
    public async Task A_change_is_saved_and_announced_on_its_own_event()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var settings = new SettingsService(store);
        int changed = 0, storeChanged = 0;
        settings.Changed += () => changed++;
        store.Changed += () => storeChanged++;

        await settings.ChangeAsync(s => s.WeeklyGoalMin = 90);

        Assert.Equal(90, js.Db.Row<AppSettings>("settings", "app")!.WeeklyGoalMin);
        Assert.Equal(1, changed);
        Assert.Equal(0, storeChanged); // pages that only show the library don't redraw for a setting
    }

    [Fact]
    public async Task Rapid_changes_are_written_once()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var settings = new SettingsService(store);
        var changed = 0;
        settings.Changed += () => changed++;
        for (var i = 0; i < 20; i++) { var v = i; settings.ChangeSoon(s => s.WeeklyGoalMin = v); }
        Assert.Equal(19, settings.Current.WeeklyGoalMin); // changed at once, saved later
        Assert.Equal(0, changed);

        await Task.Delay(SettingsService.SaveDelayMs + 300, TestContext.Current.CancellationToken);
        await settings.FlushAsync();
        Assert.Equal(1, js.Db.Calls.Count(c => c.fn == "put"));
        Assert.Equal(19, js.Db.Row<AppSettings>("settings", "app")!.WeeklyGoalMin);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Flushing_writes_a_pending_save_straight_away()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var settings = new SettingsService(store);
        settings.ChangeSoon(s => s.WeeklyGoalMin = 7);
        await settings.FlushAsync();
        Assert.Equal(7, js.Db.Row<AppSettings>("settings", "app")!.WeeklyGoalMin);

        await Task.Delay(SettingsService.SaveDelayMs + 300, TestContext.Current.CancellationToken);
        Assert.Equal(1, js.Db.Calls.Count(c => c.fn == "put")); // the cancelled timer doesn't write again
    }

    [Fact]
    public async Task A_change_saves_one_still_waiting()
    {
        var (store, js) = await FakeJs.StoreAsync();
        var settings = new SettingsService(store);
        settings.ChangeSoon(s => s.WeeklyGoalMin = 7);
        await settings.ChangeAsync(s => s.DarkMode = !s.DarkMode);
        var row = js.Db.Row<AppSettings>("settings", "app")!;
        Assert.Equal(7, row.WeeklyGoalMin);

        await Task.Delay(SettingsService.SaveDelayMs + 300, TestContext.Current.CancellationToken);
        Assert.Equal(1, js.Db.Calls.Count(c => c.fn == "put"));
    }
}
