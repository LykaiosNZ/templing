using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The user's settings: the one way to change them. Read <see cref="Current"/>; change it only through
/// <see cref="ChangeAsync"/> (saved straight away) or <see cref="ChangeSoon"/> (for controls that change many times a
/// second), never by assigning to it, so every change is saved and announced (<see cref="Changed"/>).
/// <c>SettingsWritesTests</c> checks the code for writes that go round it.
/// </summary>
/// <remarks>
/// Settings have their own <see cref="Changed"/>, apart from <see cref="DataStore.Changed"/>: a settings change redraws
/// what shows settings, not every page that lists pieces or logs. Services read <see cref="Current"/> as they need it
/// rather than keeping parts of it, and the metronome keeps copies of what it plays (the free metronome's tempo map),
/// so nothing outside a change can write into settings by accident.
/// </remarks>
public class SettingsService(DataStore store)
{
    /// <summary>The settings as they are. Read only: change them with <see cref="ChangeAsync"/> or <see cref="ChangeSoon"/>.</summary>
    public AppSettings Current => store.Settings;

    /// <summary>Settings were changed and saved (after a <see cref="ChangeSoon"/>, once the write happens).</summary>
    public event Action? Changed;

    public const int SaveDelayMs = 400;
    private CancellationTokenSource? _save;
    private Task _pendingSave = Task.CompletedTask;

    /// <summary>Change the settings and save them now.</summary>
    public async Task ChangeAsync(Action<AppSettings> change)
    {
        change(Current);
        await SaveAsync();
    }

    /// <summary>
    /// Change the settings now, and save them once they stop changing for <see cref="SaveDelayMs"/>: for controls that
    /// change many times a second (tempo +/−, sliders). Only the write (and <see cref="Changed"/>) waits.
    /// </summary>
    public void ChangeSoon(Action<AppSettings> change)
    {
        change(Current);
        CancelSave();
        var cts = _save = new CancellationTokenSource();
        _pendingSave = SaveLaterAsync(cts.Token);
    }

    /// <summary>Writes a pending <see cref="ChangeSoon"/> now (before a reload; also lets tests wait for it).</summary>
    public async Task FlushAsync()
    {
        if (_save is null) { await _pendingSave; return; }
        await SaveAsync();
    }

    private async Task SaveAsync()
    {
        CancelSave();
        await store.PutSettingsAsync();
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
