using Microsoft.JSInterop;

namespace Templing.Services;

/// <summary>
/// The app's sound output (audio.js): the volume everything plays at, the metronome's clicks and the clock's cues alike,
/// and muting it for now. The volume is saved (Settings: <see cref="Models.MetronomeSettings.Volume"/>); muting isn't.
/// </summary>
public class SoundOutput(IJSRuntime js, DataStore store, SettingsService settings)
{
    private IJSObjectReference? _mod;

    public double Volume => settings.Current.Metronome.Volume;
    /// <summary>Muted for now (the M key). Not saved: the volume stays as it is.</summary>
    public bool Muted { get; private set; }

    public event Action? Changed;

    public async Task InitAsync()
    {
        if (_mod != null) return;
        await store.EnsureLoadedAsync();
        _mod = await js.InvokeAsync<IJSObjectReference>("import", "./js/audio.js");
        await PushAsync();
    }

    public async Task SetVolumeAsync(double volume)
    {
        settings.ChangeSoon(s => s.Metronome.Volume = Math.Clamp(volume, 0, 1)); // the slider calls this on every step
        Muted = false;
        await PushAsync();
        Changed?.Invoke();
    }

    public async Task SetMutedAsync(bool muted)
    {
        if (Muted == muted) return;
        Muted = muted;
        await PushAsync();
        Changed?.Invoke();
    }

    private async Task PushAsync()
    {
        if (_mod != null) await _mod.InvokeVoidAsync("setVolume", Muted ? 0 : Volume);
    }
}
