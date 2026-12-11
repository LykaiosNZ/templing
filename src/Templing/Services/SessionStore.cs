namespace Templing.Services;

/// <summary>
/// Transient state that should survive a refresh but not a device move (the running plan, <see cref="PlanRunner"/>, and
/// the practice session's unlogged time, <see cref="PracticeSession"/>), in
/// the <see cref="DbStore.Session"/> store. Never backed up; "Delete all data" clears it with the rest.
/// </summary>
public sealed class SessionStore(IndexedDb db)
{
    /// <summary>The row with this id, or null when there's none or it can't be read (written by an older build, say).
    /// <paramref name="upgrade"/> brings a row an older build wrote up to the current shape (<see cref="RowUpgrades"/>).</summary>
    public Task<T?> GetAsync<T>(string id, Func<System.Text.Json.Nodes.JsonObject, bool>? upgrade = null) where T : class =>
        db.GetAsync<T>(DbStore.Session, id, upgrade);

    /// <summary>Writes a row (it carries its own <c>Id</c>).</summary>
    public Task PutAsync<T>(T value) => db.PutAsync(DbStore.Session, value);

    public Task RemoveAsync(string id) => db.RemoveAsync(DbStore.Session, id);
}
