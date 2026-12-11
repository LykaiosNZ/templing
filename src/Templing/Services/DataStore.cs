using System.Text.Json;
using System.Text.Json.Serialization;
using Templing.Models;

namespace Templing.Services;

/// <summary>
/// The IndexedDB stores, named as <c>STORES</c> in db.js names them (<c>DataStoreTests</c> holds the two lists to each
/// other). A new store goes here and there, bumping db.js's <c>DB_VERSION</c>: CLAUDE.md, Persisted data.
/// "Delete all data" clears every one but <see cref="Settings"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DbStore>))]
public enum DbStore
{
    [JsonStringEnumMemberName("pieces")] Pieces,
    [JsonStringEnumMemberName("logs")] Logs,
    [JsonStringEnumMemberName("presets")] Presets,
    [JsonStringEnumMemberName("settings")] Settings,
    /// <summary>Score files, binary (ScoreImport, score.js): not in backups.</summary>
    [JsonStringEnumMemberName("files")] Files,
    [JsonStringEnumMemberName("plans")] Plans,
    /// <summary>Transient state that survives a refresh but not a device move (<see cref="SessionStore"/>): not in backups.</summary>
    [JsonStringEnumMemberName("session")] Session,
    /// <summary>This device and its pairings, kept by link.js: not in backups.</summary>
    [JsonStringEnumMemberName("devices")] Devices,
    [JsonStringEnumMemberName("groups")] Groups,
}

/// <summary>
/// The user's data, in memory: loaded once at startup from <see cref="IndexedDb"/>, and written through to it. Its lists
/// are read only, changed through its save and delete methods, which raise <see cref="Changed"/>. Lookups and stats over
/// them are <see cref="StoreLookups"/>, started afresh after every change.
/// </summary>
public class DataStore(IndexedDb db, AppTime time)
{
    /// <summary>The app's clock (<see cref="AppTime"/>), for the services that hold the store.</summary>
    public AppTime Time => time;

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = null };

    private Task? _loading;

    private List<Piece> _pieces = new();
    /// <summary>Read only: change it through the save and delete methods, which keep the lookups and <see cref="Changed"/> in step.</summary>
    public IReadOnlyList<Piece> Pieces => _pieces;
    private List<PracticeLog> _logs = new();
    /// <summary>Read only: change it through the save and delete methods, which keep the lookups and <see cref="Changed"/> in step.</summary>
    public IReadOnlyList<PracticeLog> Logs => _logs;
    private List<MetronomePreset> _presets = new();
    /// <summary>Read only: change it through the save and delete methods, which keep the lookups and <see cref="Changed"/> in step.</summary>
    public IReadOnlyList<MetronomePreset> Presets => _presets;
    private List<PracticePlan> _plans = new();
    /// <summary>Read only: change it through the save and delete methods, which keep the lookups and <see cref="Changed"/> in step.</summary>
    public IReadOnlyList<PracticePlan> Plans => _plans;
    /// <summary>Library groups, in name order.</summary>
    private List<PieceGroup> _groups = new();
    /// <summary>Read only: change it through the save and delete methods, which keep the lookups and <see cref="Changed"/> in step.</summary>
    public IReadOnlyList<PieceGroup> Groups => _groups;
    private AppSettings _settings = new();
    /// <summary>The settings, read only. The UI reads them through <see cref="SettingsService.Current"/>, and changes them there.</summary>
    public IAppSettings Settings => _settings;
    /// <summary>The settings object itself: for <see cref="SettingsService"/> to change and <see cref="Backup"/> to write out. Nothing else.</summary>
    internal AppSettings StoredSettings => _settings;
    public bool Loaded { get; private set; }
    /// <summary>
    /// The demo build (<see cref="AppInfo.Demo"/>): db.js keeps everything in memory, seeded with sample data
    /// (DemoData, only in that build) at each start, so the browser's real data is never read or written.
    /// </summary>
    public bool Demo => AppInfo.Demo;

    /// <summary>Raised after any write.</summary>
    public event Action? Changed;
    /// <summary>Raised after a new piece is saved (not an edit, an import or a restore). For <see cref="Analytics"/>.</summary>
    public event Action<Piece>? PieceAdded;
    /// <summary>Raised after a new log is saved (not an edit, an import or a restore). For <see cref="Analytics"/>.</summary>
    public event Func<PracticeLog, Task>? LogAdded;

    private StoreLookups _lookups = new([], []);

    // the lists changed: lookups over the old ones are dropped
    private void Invalidate() => _lookups = new(_pieces, _logs);
    private void Notify() { Invalidate(); Changed?.Invoke(); }

    public Task EnsureLoadedAsync() => _loading ??= LoadAsync();

    private async Task LoadAsync()
    {
#if DEMO_MODE
        await SeedDemoAsync(DemoData.Create(DateTime.Today));
#endif
        _pieces = await db.GetAllAsync<Piece>(DbStore.Pieces, RowUpgrades.Mapped);
        _logs = await db.GetAllAsync<PracticeLog>(DbStore.Logs);
        _presets = await db.GetAllAsync<MetronomePreset>(DbStore.Presets, RowUpgrades.Mapped);
        _plans = await db.GetAllAsync<PracticePlan>(DbStore.Plans, RowUpgrades.Plan);
        _groups = await db.GetAllAsync<PieceGroup>(DbStore.Groups);
        SortGroups();
        var settings = await db.GetAllAsync<AppSettings>(DbStore.Settings, RowUpgrades.Settings);
        _settings = settings.FirstOrDefault() ?? new AppSettings();
        _settings.Colours?.Clean();
        SortPieces();
        Loaded = true;
        Notify();
    }

#if DEMO_MODE
    // written to the (in-memory) stores and then loaded as any other start would load them
    private async Task SeedDemoAsync(DemoData.Set d)
    {
        await db.PutManyAsync(DbStore.Pieces, d.Pieces);
        await db.PutManyAsync(DbStore.Logs, d.Logs);
        await db.PutManyAsync(DbStore.Presets, d.Presets);
        await db.PutManyAsync(DbStore.Plans, d.Plans);
        await db.PutManyAsync(DbStore.Groups, d.Groups);
        await db.PutAsync(DbStore.Settings, d.Settings);
    }
#endif

    // ---------- Changing rows ----------
    // Rows in the store are never changed in place: an edit changes a copy (Update…Async, or a dialog's own copy),
    // which is written first and only then swapped in, so a failed write leaves nothing on screen that isn't saved, and
    // whoever holds the old row sees the new one arrive (PracticeSession follows what's loaded that way).

    /// <summary>A copy of a row to change and save (<see cref="Json"/> round trip, so nothing is shared with it).</summary>
    public static T Copy<T>(T row) where T : class => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(row, Json), Json)!;

    /// <summary>
    /// Changes a copy of the stored piece (by <paramref name="piece"/>'s id, so an older copy can't undo what's been saved
    /// since) and saves it. Returns the copy, now the stored one; a piece that's been deleted isn't saved again (and is
    /// returned as it was).
    /// </summary>
    public async Task<Piece> UpdatePieceAsync(Piece piece, Action<Piece> change)
    {
        if (GetPiece(piece.Id) is not { } stored) return piece; // deleted meanwhile: nothing to change, and it stays deleted
        var copy = Copy(stored);
        change(copy);
        await SavePieceAsync(copy);
        return copy;
    }

    /// <summary>Changes a copy of the stored plan and saves it (as <see cref="UpdatePieceAsync"/>).</summary>
    public async Task<PracticePlan> UpdatePlanAsync(PracticePlan plan, Action<PracticePlan> change)
    {
        if (GetPlan(plan.Id) is not { } stored) return plan; // deleted meanwhile: nothing to change, and it stays deleted
        var copy = Copy(stored);
        change(copy);
        await SavePlanAsync(copy);
        return copy;
    }

    /// <summary>Changes a copy of the stored custom metronome and saves it (as <see cref="UpdatePieceAsync"/>).</summary>
    public async Task<MetronomePreset> UpdatePresetAsync(MetronomePreset preset, Action<MetronomePreset> change)
    {
        if (_presets.FirstOrDefault(p => p.Id == preset.Id) is not { } stored) return preset; // deleted meanwhile: nothing to change, and it stays deleted
        var copy = Copy(stored);
        change(copy);
        await SavePresetAsync(copy);
        return copy;
    }

    /// <summary>Changes a copy of the stored log and saves it (as <see cref="UpdatePieceAsync"/>).</summary>
    public async Task<PracticeLog> UpdateLogAsync(PracticeLog log, Action<PracticeLog> change)
    {
        if (_logs.FirstOrDefault(l => l.Id == log.Id) is not { } stored) return log; // deleted meanwhile: nothing to change, and it stays deleted
        var copy = Copy(stored);
        change(copy);
        await SaveLogAsync(copy);
        return copy;
    }

    /// <summary>Swaps changed copies into a list, by id (one pass, for many rows).</summary>
    private static void SwapIn<T>(List<T> list, IReadOnlyCollection<T> copies, Func<T, string> id)
    {
        if (copies.Count == 0) return;
        var byId = copies.ToDictionary(id);
        for (var i = 0; i < list.Count; i++)
            if (byId.TryGetValue(id(list[i]), out var copy)) list[i] = copy;
    }

    // ---------- Pieces ----------
    public Piece? GetPiece(string? id) => _lookups.Piece(id);

    public Piece? FindPieceByName(string name) =>
        _pieces.FirstOrDefault(i => string.Equals(i.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    private void SortPieces() => _pieces.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

    public async Task SavePieceAsync(Piece piece)
    {
        // keep log name snapshots in sync after a rename
        var renamed = _logs.Where(l => l.PieceId == piece.Id && l.PieceName != piece.Name)
            .Select(l => { var c = Copy(l); c.PieceName = piece.Name; return c; }).ToList();
        await db.PutAsync(DbStore.Pieces, piece);
        if (renamed.Count > 0) await db.PutManyAsync(DbStore.Logs, renamed);
        var idx = _pieces.FindIndex(i => i.Id == piece.Id);
        if (idx >= 0) _pieces[idx] = piece; else _pieces.Add(piece);
        SortPieces();
        SwapIn(_logs, renamed, l => l.Id);
        Invalidate();
        Notify();
        if (idx < 0) PieceAdded?.Invoke(piece);
    }

    public async Task DeletePieceAsync(Piece piece, bool deleteLogs)
    {
        if (piece.ScoreFileId != null && !_pieces.Any(i => i.Id != piece.Id && i.ScoreFileId == piece.ScoreFileId))
            await db.RemoveFileAsync(piece.ScoreFileId);
        var logs = _logs.Where(l => l.PieceId == piece.Id).ToList();
        // kept, a log stays in the history with its name, as free practice
        var unlinked = deleteLogs ? [] : logs.Select(l => { var c = Copy(l); c.PieceId = null; return c; }).ToList();
        await db.RemoveAsync(DbStore.Pieces, piece.Id);
        if (deleteLogs && logs.Count > 0) await db.RemoveManyAsync(DbStore.Logs, logs.Select(l => l.Id));
        if (unlinked.Count > 0) await db.PutManyAsync(DbStore.Logs, unlinked);
        _pieces.RemoveAll(i => i.Id == piece.Id);
        if (deleteLogs) _logs.RemoveAll(l => l.PieceId == piece.Id);
        SwapIn(_logs, unlinked, l => l.Id);
        Invalidate();
        Notify();
    }

    // ---------- Groups ----------
    public PieceGroup? GetGroup(string? id) => id is null ? null : _groups.FirstOrDefault(g => g.Id == id);

    /// <summary>The group with this name (ignoring case and spaces at the ends), if there is one.</summary>
    public PieceGroup? FindGroupByName(string name) =>
        _groups.FirstOrDefault(g => string.Equals(g.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    private void SortGroups() => _groups.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

    public async Task SaveGroupAsync(PieceGroup group)
    {
        await db.PutAsync(DbStore.Groups, group);
        var idx = _groups.FindIndex(g => g.Id == group.Id);
        if (idx >= 0) _groups[idx] = group; else _groups.Add(group);
        SortGroups();
        Notify();
    }

    /// <summary>Deletes a group. Its pieces stay in the library, in no group.</summary>
    public async Task DeleteGroupAsync(PieceGroup group)
    {
        var pieces = _pieces.Where(p => p.GroupId == group.Id).Select(p => { var c = Copy(p); c.GroupId = null; return c; }).ToList();
        await db.RemoveAsync(DbStore.Groups, group.Id);
        if (pieces.Count > 0) await db.PutManyAsync(DbStore.Pieces, pieces);
        _groups.RemoveAll(g => g.Id == group.Id);
        SwapIn(_pieces, pieces, p => p.Id);
        Invalidate();
        Notify();
    }

    // ---------- Logs ----------
    /// <summary>A piece's logs, oldest first. Pass these to <see cref="Stats"/> rather than <see cref="Logs"/>.</summary>
    public IReadOnlyList<PracticeLog> LogsFor(string? pieceId) => _lookups.LogsFor(pieceId);

    /// <summary>The logs practised in a plan (<see cref="PracticeLog.PlanId"/>), oldest first.</summary>
    public IReadOnlyList<PracticeLog> LogsForPlan(string? planId) => _lookups.LogsForPlan(planId);

    /// <summary>The piece's stats over all its logs (<see cref="Stats.ForPiece"/>), kept until the data changes.</summary>
    public PieceStats StatsFor(Piece piece) => _lookups.StatsFor(piece);

    /// <summary>The piece's latest log with a feel rating (<see cref="Stats.LastRated"/>), kept until the data changes.</summary>
    public PracticeLog? LastRatedFor(Piece piece) => _lookups.LastRatedFor(piece);

    /// <summary>Per-section stats (<see cref="Stats.ForSections"/>), kept until the data changes.</summary>
    public List<SectionStats> PartsFor(Piece piece) => _lookups.PartsFor(piece);

    public async Task SaveLogAsync(PracticeLog log)
    {
        var idx = _logs.FindIndex(l => l.Id == log.Id);
        log.Logged ??= idx >= 0 ? _logs[idx].Logged : time.Now;
        await db.PutAsync(DbStore.Logs, log);
        idx = _logs.FindIndex(l => l.Id == log.Id); // the list may have changed while it was written
        if (idx >= 0) _logs[idx] = log; else _logs.Add(log);
        Invalidate();
        Notify();
        if (idx < 0) await LogAdded.RaiseAsync(log); // awaited: a running plan tags it (PlanRunner) before the caller goes on
    }

    public async Task DeleteLogAsync(PracticeLog log)
    {
        await db.RemoveAsync(DbStore.Logs, log.Id);
        _logs.RemoveAll(l => l.Id == log.Id);
        Invalidate();
        Notify();
    }

    // ---------- Presets ----------
    public async Task SavePresetAsync(MetronomePreset p)
    {
        await db.PutAsync(DbStore.Presets, p);
        var idx = _presets.FindIndex(x => x.Id == p.Id);
        if (idx >= 0) _presets[idx] = p; else _presets.Add(p);
        Notify();
    }

    public async Task DeletePresetAsync(MetronomePreset p)
    {
        await db.RemoveAsync(DbStore.Presets, p.Id);
        _presets.RemoveAll(x => x.Id == p.Id);
        Notify();
    }

    /// <summary>Pieces for pickers: most recently logged first, never-logged last (see DESIGN.md).</summary>
    public List<Piece> PiecesByRecent(bool includeArchived = false, string? keepId = null)
    {
        return _pieces.Where(i => includeArchived || !i.Archived || i.Id == keepId)
            .OrderByDescending(i => LogsFor(i.Id) is { Count: > 0 } l ? l[^1].Date : DateTime.MinValue).ThenBy(i => i.Name).ToList();
    }

    // ---------- Plans ----------
    public PracticePlan? GetPlan(string? id) => _plans.FirstOrDefault(p => p.Id == id);

    public async Task SavePlanAsync(PracticePlan p)
    {
        await db.PutAsync(DbStore.Plans, p);
        var idx = _plans.FindIndex(x => x.Id == p.Id);
        if (idx >= 0) _plans[idx] = p; else _plans.Add(p);
        Notify();
    }

    public async Task DeletePlanAsync(PracticePlan p)
    {
        await db.RemoveAsync(DbStore.Plans, p.Id);
        _plans.RemoveAll(x => x.Id == p.Id);
        Notify();
    }

    // ---------- Settings ----------
    // Only SettingsService changes and saves them (it raises its own Changed, not this store's).

    /// <summary>Writes the settings as they are. For <see cref="SettingsService"/>.</summary>
    internal Task PutSettingsAsync() => db.PutAsync(DbStore.Settings, _settings);

    /// <summary>Replaces all settings (<see cref="Backup.RestoreAsync"/>). Reload the app afterwards: open pages hold the old ones.</summary>
    internal async Task ReplaceSettingsAsync(AppSettings settings)
    {
        settings.Id = "app";
        settings.Colours?.Clean();   // a backup's colours go into a style sheet: only real colours
        _settings = settings;
        await db.PutAsync(DbStore.Settings, _settings);
    }

    // ---------- Bulk ----------
    /// <summary>Bulk upsert used by backup restore. New persisted entity? Add it here and in Backup.cs (see CLAUDE.md).</summary>
    public async Task ImportAsync(IEnumerable<Piece> pieces, IEnumerable<PracticeLog> logs,
        IEnumerable<MetronomePreset>? presets = null, IEnumerable<PracticePlan>? plans = null, IEnumerable<PieceGroup>? groups = null)
    {
        var il = pieces.ToList(); var ll = logs.ToList(); var pl = presets?.ToList() ?? new(); var pp = plans?.ToList() ?? new();
        var gl = groups?.ToList() ?? new();
        Replace(_pieces, il, x => x.Id); Replace(_logs, ll, x => x.Id); Replace(_presets, pl, x => x.Id); Replace(_plans, pp, x => x.Id);
        Replace(_groups, gl, x => x.Id);
        SortPieces();
        SortGroups();
        Invalidate();
        if (il.Count > 0) await db.PutManyAsync(DbStore.Pieces, il);
        if (ll.Count > 0) await db.PutManyAsync(DbStore.Logs, ll);
        if (pl.Count > 0) await db.PutManyAsync(DbStore.Presets, pl);
        if (pp.Count > 0) await db.PutManyAsync(DbStore.Plans, pp);
        if (gl.Count > 0) await db.PutManyAsync(DbStore.Groups, gl);
        Notify();
    }

    /// <summary>Drops the rows <paramref name="incoming"/> replaces, then adds it: one pass, not one per row (a big restore took minutes).</summary>
    private static void Replace<T>(List<T> list, List<T> incoming, Func<T, string> id)
    {
        if (incoming.Count == 0) return;
        var ids = incoming.Select(id).ToHashSet();
        list.RemoveAll(x => ids.Contains(id(x)));
        list.AddRange(incoming);
    }

    public async Task ClearAllAsync()
    {
        // every store but the settings, so a new store is cleared without anyone remembering to: "session" and "devices"
        // too (js/link.js: this device's identity and its pairings; Devices.ResetAsync starts the link afresh)
        foreach (var s in Enum.GetValues<DbStore>().Where(s => s != DbStore.Settings)) await db.ClearAsync(s);
        _pieces.Clear(); _logs.Clear(); _presets.Clear(); _plans.Clear(); _groups.Clear();
        Notify();
    }
}
