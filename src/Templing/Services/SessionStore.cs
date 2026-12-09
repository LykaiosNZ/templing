namespace Templing.Services;

/// <summary>
/// Transient state that should survive a refresh but not a device move (the running plan: <see cref="PlanRunner"/>), in
/// the <see cref="DbStore.Session"/> store. Never backed up; "Delete all data" clears it with the rest.
/// </summary>
public sealed class SessionStore(IndexedDb db)
{
    /// <summary>The row with this id, or null when there's none or it can't be read (written by an older build, say).</summary>
    public Task<T?> GetAsync<T>(string id) where T : class => db.GetAsync<T>(DbStore.Session, id);

    /// <summary>Writes a row (it carries its own <c>Id</c>).</summary>
    public Task PutAsync<T>(T value) => db.PutAsync(DbStore.Session, value);

    public Task RemoveAsync(string id) => db.RemoveAsync(DbStore.Session, id);
}
