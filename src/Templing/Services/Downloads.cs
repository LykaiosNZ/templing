using Microsoft.JSInterop;

namespace Templing.Services;

/// <summary>
/// Saves a file to the user's device (<c>js/download.js</c>): backups and CSV exports. Started in <c>Program.cs</c>, so
/// the module loads with the app: a tab left open across a release would otherwise ask for a script the new release
/// no longer has, and the user's backup would fail.
/// </summary>
public sealed class Downloads : IAsyncDisposable
{
    private readonly IJSRuntime js;
    private Task<IJSObjectReference> _module;

    public Downloads(IJSRuntime js)
    {
        this.js = js;
        _module = Import();
    }

    private Task<IJSObjectReference> Import() => js.InvokeAsync<IJSObjectReference>("import", "./js/download.js").AsTask();

    // a load that failed (offline at start, say) is tried again rather than kept
    private Task<IJSObjectReference> Module() => _module.IsFaulted || _module.IsCanceled ? _module = Import() : _module;

    public async Task SaveAsync(string filename, string text, string mime) =>
        await (await Module()).InvokeVoidAsync("download", filename, text, mime);

    /// <summary>Saves UTF-8 bytes as a file. Use it for big files: bytes cross to JS as they are, where a string is JSON-encoded again.</summary>
    public async Task SaveAsync(string filename, byte[] utf8, string mime) =>
        await (await Module()).InvokeVoidAsync("download", filename, utf8, mime);

    public async ValueTask DisposeAsync()
    {
        try { if (_module.IsCompletedSuccessfully) await _module.Result.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
