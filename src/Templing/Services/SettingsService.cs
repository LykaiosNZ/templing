using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The user's settings: the one way to change them. <see cref="Current"/> is read only (<see cref="IAppSettings"/> and
/// the views under it), so the only writes that compile are inside <see cref="ChangeAsync"/> (saved straight away) or
/// <see cref="ChangeSoon"/> (for controls that change many times a second), and every change is saved and announced
/// (<see cref="Changed"/>).
/// </summary>
/// <remarks>
/// Settings have their own <see cref="Changed"/>, apart from <see cref="DataStore.Changed"/>: a settings change redraws
/// what shows settings, not every page that lists pieces or logs. Services read <see cref="Current"/> as they need it
/// rather than keeping parts of it, and the metronome keeps copies of what it plays (the free metronome's tempo map),
/// so nothing outside a change can write into settings by accident.
/// </remarks>
public class SettingsService(DataStore store, FireAndForget fire)
{
    /// <summary>The settings as they are. Read only: change them with <see cref="ChangeAsync"/> or <see cref="ChangeSoon"/>.</summary>
    public IAppSettings Current => store.Settings;

    /// <summary>Settings were changed and saved (after a <see cref="ChangeSoon"/>, once the write happens).</summary>
    public event Action? Changed;

    public const int SaveDelayMs = 400;
    private CancellationTokenSource? _save;
    private Task _lastWrite = Task.CompletedTask;

    /// <summary>Change the settings and save them now.</summary>
    public async Task ChangeAsync(Action<AppSettings> change)
    {
        change(store.StoredSettings);
        await SaveAsync();
    }

    /// <summary>
    /// Change the settings now, and save them once they stop changing for <see cref="SaveDelayMs"/>: for controls that
    /// change many times a second (tempo +/−, sliders). Only the write (and <see cref="Changed"/>) waits.
    /// </summary>
    public void ChangeSoon(Action<AppSettings> change)
    {
        change(store.StoredSettings);
        CancelSave();
        var cts = _save = new CancellationTokenSource();
        fire.Run(() => SaveLaterAsync(cts.Token));
    }

    /// <summary>
    /// Writes a pending <see cref="ChangeSoon"/> now, and waits for any write already under way (before a reload, which
    /// would cut one off; also lets tests wait for them).
    /// </summary>
    public async Task FlushAsync()
    {
        if (_save is not null) await SaveAsync();
        await _lastWrite;
    }

    private async Task SaveAsync()
    {
        CancelSave();
        var write = _lastWrite = store.PutSettingsAsync(); // each write is of the whole object, so the last one has every change
        await write;
        Changed?.Invoke();
    }

    private async Task SaveLaterAsync(CancellationToken ct)
    {
        try { await Task.Delay(SaveDelayMs, ct); }
        catch (OperationCanceledException) { return; }
        await SaveAsync();
    }

    private void CancelSave() { _save?.Cancel(); _save = null; }
}
