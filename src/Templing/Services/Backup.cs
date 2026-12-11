using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Templing.Models;

namespace Templing.Services;

/// <summary>
/// JSON backup / restore of everything the user owns.
///
/// ⚠ When you add a new persisted entity (a new IndexedDB store / DataStore list), add it here:
/// a nullable field on <see cref="BackupFile"/> (so older backups still load), fill it in <see cref="Export"/>,
/// restore it in <see cref="RestoreAsync"/>, and bump <see cref="Format"/>. See CLAUDE.md → "Persisted data".
/// </summary>
/// <remarks>
/// A backup carries two versions: <see cref="BackupFile.Format"/>, the layout of the file, which only changes when
/// the file does, and <see cref="BackupFile.AppVersion"/>, the Templing build that wrote it, which is only for people
/// (the restore dialog and error messages). Compatibility is decided by the format alone.
///
/// Backups must keep restoring: a file from any format since <see cref="OldestSupported"/> is brought up to the
/// current one by <see cref="Migrations"/> before it's read. Every format has a sample file in
/// tests/Templing.Tests/Backups that has to restore, so a change that breaks an old backup fails the tests.
/// </remarks>
public static class Backup
{
    /// <summary>
    /// The current backup format. Bump it (and add a migration from the previous one, and a sample file) when a
    /// backup written now would be read wrongly by the current code without help, or by an older build: a new list,
    /// a field renamed, moved or removed, a value that changes meaning, a new enum value. A new nullable field with a
    /// default on an existing type doesn't need it.
    ///
    /// Format history:
    /// 1 = items, logs, presets, settings.
    /// 2 = + plans.
    /// 3 = "item" renamed to "piece" everywhere (Items → Pieces, ItemId / ItemName → PieceId / PieceName,
    ///     plan step kind Item → Piece). Formats 1–2 can't be restored (pre-release, no migration kept).
    /// 4 = the format number is "Format" (it was "Version", which read like the app's version), and the file
    ///     records the app version that wrote it ("AppVersion") and when ("Exported").
    /// 5 = + groups (library groups; pieces carry "GroupId").
    /// 6 = plan steps can be free practice (step kind "Free"), which older builds can't read.
    /// 7 = a plan step's speed trainer is one "Trainer" object (it was a "Trainer" bool and flat "TrainerStart",
    ///     "TrainerEnd"… fields), the settings' "Volume" and "Timer" moved up out of "Metronome", and a piece's, a
    ///     custom metronome's and the free metronome's sections, playback and click are one tempo map ("Map",
    ///     "FreeMap"), and plan steps', intervals' and the trainer's times are whole seconds, not minutes (RowUpgrades).
    /// 8 = a plan step has only its own kind's fields (a rest no piece, trainer or rounds; a free step no piece or
    ///     trainer), a rest's length is "DurationSec" (it was "WorkSec"), and a step's trainer has no "DurationSec" or
    ///     "StopAtEnd" (RowUpgrades).
    /// </summary>
    public const int Format = 8;

    /// <summary>The oldest format that still restores. Never raise it: that breaks people's backups.</summary>
    public const int OldestSupported = 3;

    /// <summary>
    /// Upgrades a backup's JSON from format <c>key</c> to <c>key + 1</c>, in place (<see cref="Migrate"/> then sets
    /// the format number). Work on the raw JSON, not the model classes: they only know the current shape.
    /// </summary>
    public static readonly IReadOnlyDictionary<int, Action<JsonObject>> Migrations = new Dictionary<int, Action<JsonObject>>
    {
        [3] = b => b.Remove("Version"),
        [4] = _ => { },   // groups are new: an older backup has none, and its pieces none either
        [5] = _ => { },   // a new step kind: an older backup has no free practice steps
        [6] = b =>        // rows change shape, as IndexedDB's do
        {
            foreach (var row in Rows(b["Pieces"]).Concat(Rows(b["Presets"]))) RowUpgrades.Mapped(row);
            foreach (var plan in Rows(b["Plans"])) RowUpgrades.Plan(plan);
            if (b["Settings"] is JsonObject settings) RowUpgrades.Settings(settings);
            // display text the models used to write out with the data, and now only work out as it's shown
            var maps = Rows(b["Pieces"]).Concat(Rows(b["Presets"])).Select(r => r["Map"]).Append(b["Settings"]?["FreeMap"]);
            foreach (var section in maps.SelectMany(m => Rows(m?["Sections"])))
            { section.Remove("Meter"); section.Remove("Division"); }
            foreach (var log in Rows(b["Logs"])) log.Remove("ValueText");
            foreach (var step in Rows(b["Plans"], "Steps")) step.Remove("IntervalText");
        },
        [7] = b =>        // plan steps keep only their own kind's fields, as IndexedDB's do
        {
            foreach (var plan in Rows(b["Plans"])) RowUpgrades.Plan(plan);
        },
    };

    /// <summary>The objects in a backup's list, or in each one's <paramref name="inner"/> list.</summary>
    static IEnumerable<JsonObject> Rows(JsonNode? list, string? inner = null) =>
        list is not JsonArray rows ? []
        : inner is null ? rows.OfType<JsonObject>()
        : rows.OfType<JsonObject>().SelectMany(r => Rows(r[inner]));

    /// <summary>The backup file. New fields must be nullable with a default so older files still deserialize.</summary>
    public record BackupFile(
        int Format,
        string? AppVersion,
        DateTimeOffset? Exported,
        List<Piece>? Pieces,
        List<PracticeLog>? Logs,
        List<MetronomePreset>? Presets,
        AppSettings? Settings,
        List<PracticePlan>? Plans = null,
        List<PieceGroup>? Groups = null);

    private static readonly JsonSerializerOptions Indented = new(DataStore.Json) { WriteIndented = true };

    /// <summary>The backup file as UTF-8 JSON, ready to save (<see cref="Downloads.SaveAsync(string, byte[], string)"/>).</summary>
    public static byte[] ExportUtf8(DataStore store, DateTimeOffset? now = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new BackupFile(Format, AppInfo.InformationalVersion, now ?? store.Time.NowWithOffset,
            [.. store.Pieces], [.. store.Logs], [.. store.Presets], store.StoredSettings, [.. store.Plans], [.. store.Groups]), Indented);

    public static string Export(DataStore store, DateTimeOffset? now = null) => Encoding.UTF8.GetString(ExportUtf8(store, now));

    /// <summary>
    /// <see cref="ExportUtf8"/> gzipped: a tenth of the size or less, for moving a backup between devices.
    /// <see cref="Parse(byte[])"/> recognises it by its header, whatever the file is called.
    /// </summary>
    public static byte[] ExportGzip(DataStore store, DateTimeOffset? now = null) => Gzip(ExportUtf8(store, now));

    /// <summary>The most a compressed backup may unpack to.</summary>
    public const int MaxJsonBytes = 400_000_000;

    public static byte[] Gzip(byte[] data)
    {
        using var output = new MemoryStream();
        using (var gz = new GZipStream(output, CompressionLevel.Optimal)) gz.Write(data);
        return output.ToArray();
    }

    /// <summary>A gzip file starts with these two bytes; JSON never does.</summary>
    public static bool IsGzip(byte[] data) => data.Length >= 2 && data[0] == 0x1f && data[1] == 0x8b;

    public static byte[] Gunzip(byte[] data, int max = MaxJsonBytes)
    {
        if (data.Length < 18) throw Damaged();
        try
        {
            using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            using var output = new MemoryStream((int)Math.Min((long)data.Length * 8, 64_000_000));
            // a capped copy: a small file can unpack to gigabytes (a "gzip bomb", from a file or a paired device)
            var buffer = new byte[81920];
            for (int n; (n = gz.Read(buffer)) > 0;)
            {
                if (output.Length + n > max) throw new FormatException(Strings.Backup_TooLarge);
                output.Write(buffer, 0, n);
            }
            // a file cut short decompresses without an error: its last 4 bytes are the full length (mod 2^32), so check them
            if (BitConverter.ToUInt32(data, data.Length - 4) != (uint)output.Length) throw Damaged();
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            throw Damaged();
        }
    }

    public static BackupFile Parse(string json) => Parse(Encoding.UTF8.GetBytes(json));

    /// <summary>Reads and validates a backup file (UTF-8 JSON, or that gzipped) without changing anything. Throws a
    /// <see cref="FormatException"/> whose message can be shown to the user as it is.</summary>
    public static BackupFile Parse(byte[] utf8)
    {
        if (IsGzip(utf8)) utf8 = Gunzip(utf8);
        try
        {
            // A current backup is read straight from the bytes. Only an older one is loaded as a JSON tree to migrate,
            // which for a big backup takes a few times longer.
            var b = CheckFormat(utf8) == Format
                ? JsonSerializer.Deserialize<BackupFile>(utf8, DataStore.Json)
                : Migrate(utf8).Deserialize<BackupFile>(DataStore.Json);
            return b ?? throw Damaged();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw Damaged();
        }
    }

    /// <summary>The backup's format, once it's known to be one this build can restore (else a <see cref="FormatException"/>).</summary>
    static int CheckFormat(byte[] utf8)
    {
        int? format = null, version = null;
        string? appVersion = null;
        try
        {
            using var doc = JsonDocument.Parse(utf8);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw NotABackup();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.NameEquals("Format")) format = ReadInt(p.Value);
                else if (p.NameEquals("Version")) version = ReadInt(p.Value);
                else if (p.NameEquals("AppVersion") && p.Value.ValueKind == JsonValueKind.String) appVersion = p.Value.GetString();
            }
        }
        catch (JsonException)
        {
            throw NotABackup();
        }
        // formats 1–3 kept the format number in "Version"
        var f = format ?? version ?? throw NotABackup();
        if (f > Format)
        {
            throw new FormatException(appVersion != null
                ? string.Format(Strings.Backup_TooNewVersion, appVersion.Split('+')[0])
                : Strings.Backup_TooNew);
        }
        if (f < OldestSupported)
            throw new FormatException(Strings.Backup_TooOld);
        return f;
    }

    static int? ReadInt(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) ? n : null;

    public static JsonObject Migrate(string json) => Migrate(Encoding.UTF8.GetBytes(json));

    /// <summary>Checks a backup's format and brings its JSON up to the current <see cref="Format"/>.</summary>
    public static JsonObject Migrate(byte[] utf8)
    {
        var format = CheckFormat(utf8);
        JsonObject root;
        try
        {
            root = JsonNode.Parse(utf8) as JsonObject ?? throw NotABackup();
        }
        catch (JsonException)
        {
            throw NotABackup();
        }

        for (; format < Format; format++)
        {
            Migrations[format](root);
            root["Format"] = format + 1;
        }
        return root;
    }

    static FormatException NotABackup() => new(Strings.Backup_NotABackup);
    static FormatException Damaged() => new(Strings.Backup_Damaged);

    /// <summary>Short description of what's in a backup, e.g. "28 pieces, 384 log entries and settings".</summary>
    public static string Describe(BackupFile b, bool withSettings)
    {
        var parts = new List<string> { Strings.Backup_Pieces.Plural(b.Pieces?.Count ?? 0) };
        if (b.Groups is { Count: > 0 } gr) parts.Add(Strings.Backup_Groups.Plural(gr.Count));
        parts.Add(Strings.Backup_Logs.Plural(b.Logs?.Count ?? 0));
        if (b.Plans is { Count: > 0 } pl) parts.Add(Strings.Backup_Plans.Plural(pl.Count));
        if (b.Presets is { Count: > 0 } pr) parts.Add(Strings.Backup_Presets.Plural(pr.Count));
        if (withSettings) parts.Add(Strings.Backup_Settings);
        return parts.JoinAnd();
    }

    /// <summary>Where a backup came from, e.g. "Made by Templing 1.2.0 (3f2a9c1) on Mon 23 Nov", or null when the
    /// file doesn't say (format 3 and older).</summary>
    public static string? Origin(BackupFile b, DateTime today)
    {
        if (b.AppVersion == null && b.Exported == null) return null;
        return (b.AppVersion, b.Exported) switch
        {
            ({ } v, { } when) => string.Format(Strings.Backup_MadeByOn, AppInfo.Format(v), Services.Format.Day(when.LocalDateTime, today)),
            ({ } v, null) => string.Format(Strings.Backup_MadeBy, AppInfo.Format(v)),
            (null, { } when) => string.Format(Strings.Backup_MadeOn, Services.Format.Day(when.LocalDateTime, today)),
            _ => null,
        };
    }


    /// <summary>
    /// Merges a backup into the current data (same ids are replaced). Settings are only applied when
    /// <paramref name="includeSettings"/> is set (the user chooses in the restore dialog); otherwise this
    /// device keeps its own preferences. Returns a short summary.
    /// </summary>
    /// <remarks>
    /// Score files (Guitar Pro) are binary blobs in the "files" store and are not part of the backup;
    /// pieces keep their ScoreFileId and show a "re-import" message if the file is missing.
    /// After restoring settings, reload the app: services hold references into the old settings object.
    /// </remarks>
    public static async Task<string> RestoreAsync(DataStore store, BackupFile b, bool includeSettings)
    {
        await store.ImportAsync(b.Pieces ?? [], b.Logs ?? [], b.Presets ?? [], b.Plans ?? [], b.Groups ?? []);
        var restoredSettings = includeSettings && b.Settings != null;
        if (restoredSettings) await store.ReplaceSettingsAsync(b.Settings!);
        return string.Format(Strings.Backup_Restored, Describe(b, restoredSettings));
    }
}
