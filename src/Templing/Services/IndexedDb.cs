using Templing.Models;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.JSInterop;

namespace Templing.Services;

/// <summary>
/// IndexedDB, through <c>js/db.js</c>: rows of one <see cref="DbStore"/> as JSON (<see cref="DataStore.Json"/>), and score
/// files. It only reads and writes; what the rows mean is up to whoever holds them (<see cref="DataStore"/>'s lists,
/// <see cref="SessionStore"/>). In the demo build it keeps every store in memory, so IndexedDB is never opened.
/// </summary>
public sealed class IndexedDb(IJSRuntime js) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;

    // opened once, by whoever comes first: the demo's in-memory stores must be in place before any read
    private Task<IJSObjectReference> Module() => _module ??= OpenAsync();

    private async Task<IJSObjectReference> OpenAsync()
    {
        var db = await js.InvokeAsync<IJSObjectReference>("import", "./js/db.js");
#if DEMO_MODE
        await db.InvokeVoidAsync("useMemory");   // loads js/memorydb.js
#endif
        return db;
    }

    public async Task<List<T>> GetAllAsync<T>(DbStore store)
    {
        var json = await (await Module()).InvokeAsync<byte[]>("getAll", store.ToJsonName()); // UTF-8 JSON (see db.js)
        return JsonSerializer.Deserialize<List<T>>(json, DataStore.Json) ?? new();
    }

    /// <summary>
    /// Every row, each first brought up to the current shape by <paramref name="upgrade"/> (<see cref="RowUpgrades"/>).
    /// Rows it changed are written back, so each is upgraded once.
    /// </summary>
    public async Task<List<T>> GetAllAsync<T>(DbStore store, Func<JsonObject, bool> upgrade)
    {
        var db = await Module();
        var json = await db.InvokeAsync<byte[]>("getAll", store.ToJsonName());
        var rows = JsonNode.Parse(json)?.AsArray() ?? new JsonArray();
        var upgraded = new JsonArray();
        foreach (var row in rows.OfType<JsonObject>())
            if (upgrade(row)) upgraded.Add(row.DeepClone());
        if (upgraded.Count > 0) await db.InvokeVoidAsync("putMany", store.ToJsonName(), JsonSerializer.SerializeToUtf8Bytes(upgraded));
        return rows.Deserialize<List<T>>(DataStore.Json) ?? new();
    }

    /// <summary>One row, or null when there's none (or it isn't a <typeparamref name="T"/>).</summary>
    public async Task<T?> GetAsync<T>(DbStore store, string id, Func<JsonObject, bool>? upgrade = null) where T : class
    {
        var json = await (await Module()).InvokeAsync<string?>("get", store.ToJsonName(), id);
        if (json is null) return null;
        try
        {
            if (upgrade is null) return JsonSerializer.Deserialize<T>(json, DataStore.Json);
            if (JsonNode.Parse(json) is not JsonObject row) return null;
            upgrade(row);
            return row.Deserialize<T>(DataStore.Json);
        }
        catch (JsonException) { return null; }
    }

    public async Task PutAsync<T>(DbStore store, T value) =>
        await (await Module()).InvokeVoidAsync("put", store.ToJsonName(), JsonSerializer.Serialize(value, DataStore.Json));

    /// <summary>Writes many rows at once, as UTF-8 bytes: a restore writes thousands, and a string would be JSON-encoded again by interop.</summary>
    public async Task PutManyAsync<T>(DbStore store, IEnumerable<T> values) =>
        await (await Module()).InvokeVoidAsync("putMany", store.ToJsonName(), JsonSerializer.SerializeToUtf8Bytes(values, DataStore.Json));

    public async Task RemoveAsync(DbStore store, string id) =>
        await (await Module()).InvokeVoidAsync("remove", store.ToJsonName(), id);

    /// <summary>Removes many rows in one transaction (a piece's logs).</summary>
    public async Task RemoveManyAsync(DbStore store, IEnumerable<string> ids) =>
        await (await Module()).InvokeVoidAsync("removeMany", store.ToJsonName(), (object)ids.ToArray());

    public async Task ClearAsync(DbStore store) =>
        await (await Module()).InvokeVoidAsync("clear", store.ToJsonName());

    /// <summary>Removes a score file (<see cref="DbStore.Files"/>, written by score.js).</summary>
    public async Task RemoveFileAsync(string id) =>
        await (await Module()).InvokeVoidAsync("removeFile", id);

    public async ValueTask DisposeAsync()
    {
        try { if (_module is { IsCompletedSuccessfully: true }) await _module.Result.DisposeAsync(); }
        catch (JSDisconnectedException) { }
    }
}
