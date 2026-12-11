using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Templing.Models;

namespace Templing.Services;

/// <summary>
/// A few Umami events (index.html loads the tracker, only on the deployed site): practice logged, piece added (and how),
/// plan started / finished, a device paired, a backup sent to a paired device, and unhandled errors (the exception's type only). Nothing from the user's library is sent:
/// no names, notes, tempos or ids. The demo build sends none, so its sample data doesn't count as practice.
/// <see cref="AppSettings.Analytics"/> (Settings > Data) turns all of it off, page views too: the boot script in index.html
/// only loads the tracker if the saved setting allows, and <see cref="Apply"/> keeps it in step after that.
/// </summary>
public class Analytics
{
    private readonly IJSRuntime _js;
    private readonly SettingsService _settings;
    private readonly FireAndForget _fire;
    private bool? _applied;

    public Analytics(IJSRuntime js, DataStore store, SettingsService settings, PlanRunner runner, Devices devices, ILogger<Analytics> log)
    {
        _js = js;
        _settings = settings;
        // analytics must never get in the way (the tracker may be blocked or not loaded): a failed call is only noted
        _fire = new FireAndForget(e => log.LogDebug(e, "Analytics call failed"));
        settings.Changed += Apply;
        store.LogAdded += _ => { Track("practice-logged"); return Task.CompletedTask; };
        store.PieceAdded += p => Track("piece-added", new { source = Source(p) });
        runner.RunStarted += () => Track("plan-started");
        runner.RunFinished += () => Track("plan-finished");
        devices.Paired += _ => Track("device-paired");
        devices.Sent += () => Track("backup-sent");
    }

    /// <summary>How a new piece came in: typed in, or from a score file (by its extension).</summary>
    public static string Source(Piece p)
    {
        if (p.ScoreFileId == null) return "manual";
        var ext = Path.GetExtension(p.ScoreFileName ?? "").TrimStart('.').ToLowerInvariant();
        return ext.StartsWith("gp") ? "guitar-pro"
            : ext is "xml" or "musicxml" or "mxl" ? "musicxml"
            : "score";
    }

    /// <summary>
    /// Tells index.html whether analytics is on (loading the tracker if it wasn't): once the store has loaded (MainLayout),
    /// then whenever the settings change (switched in Settings).
    /// </summary>
    public void Apply()
    {
        var on = _settings.Current.Analytics;
        if (_applied == on) return;
        _applied = on;
        _fire.Run(() => _js.InvokeVoidAsync("templingAnalytics", on).AsTask());
    }

    public void Track(string name, object? data = null) => Send(_js, _fire, name, data);

    internal static void Send(IJSRuntime js, FireAndForget fire, string name, object? data)
    {
#if !DEMO_MODE
        fire.Run(() => js.InvokeVoidAsync("templingTrack", name, data).AsTask());
#endif
    }
}

/// <summary>
/// Reports unhandled exceptions (the ones Blazor logs as Critical and shows the "An unhandled error has occurred" bar for)
/// as an Umami "error" event with the exception's type, once per type per page load. No message or stack: they can hold user data.
/// </summary>
public sealed class ErrorReporter(IJSRuntime js) : ILoggerProvider, ILogger
{
    private readonly HashSet<string> _sent = new();
    // a report that fails to send is dropped: logging it from inside a logger could come straight back here
    private static readonly FireAndForget Dropped = new(_ => { });

    public ILogger CreateLogger(string categoryName) => this;
    public void Dispose() { }
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Critical;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel != LogLevel.Critical || exception == null) return;
        var type = (exception is AggregateException { InnerException: { } inner } ? inner : exception).GetType().Name;
        lock (_sent) if (!_sent.Add(type)) return;
        Analytics.Send(js, Dropped, "error", new { type });
    }
}
