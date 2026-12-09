using Microsoft.JSInterop;

namespace Templing.Services;

/// <summary>Saves a file to the user's device (<c>js/download.js</c>): backups and CSV exports.</summary>
public sealed class Downloads(IJSRuntime js) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;
    private Task<IJSObjectReference> Module() => _module ??= js.InvokeAsync<IJSObjectReference>("import", "./js/download.js").AsTask();

    public async Task SaveAsync(string filename, string text, string mime) =>
        await (await Module()).InvokeVoidAsync("download", filename, text, mime);

    /// <summary>Saves UTF-8 bytes as a file. Use it for big files: bytes cross to JS as they are, where a string is JSON-encoded again.</summary>
    public async Task SaveAsync(string filename, byte[] utf8, string mime) =>
        await (await Module()).InvokeVoidAsync("download", filename, utf8, mime);

    public async ValueTask DisposeAsync()
    {
        try { if (_module is { IsCompletedSuccessfully: true }) await _module.Result.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
