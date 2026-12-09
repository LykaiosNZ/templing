namespace Templing.Services;

/// <summary>
/// Async work that nobody awaits: an event handler that has to await something (the clock's events, a store change), a
/// menu item that opens a dialog once the menu has closed, a save that waits for a slider to settle. Start it here, never
/// as <c>async void</c> or a bare <c>_ = SomethingAsync()</c>: an <c>async void</c> that throws skips whoever raised the
/// event, and a discarded task drops its exception without a word. Here a failure is reported like any unhandled error
/// (Program.cs logs it as Critical: the "An unhandled error has occurred" bar, and <see cref="ErrorReporter"/>).
/// <para>
/// An event whose handlers the raiser should wait for (a log's plan tag saved before the caller goes on) is a
/// <c>Func&lt;…, Task&gt;</c> event raised with <see cref="Events.RaiseAsync"/>, not this. Use this when the raiser can't
/// wait: the clock's report must not wait for a question the plan's step end asks.
/// </para>
/// </summary>
public static class Background
{
    /// <summary>Where failures go: set once at start-up (Program.cs). Unset (tests), a failure is thrown where it can't be missed.</summary>
    public static Action<Exception>? Failed { get; set; }

    public static void Run(Func<Task> work) => _ = RunAsync(work);

    private static async Task RunAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e)
        {
            if (Failed is { } failed) failed(e);
            else ThreadPool.QueueUserWorkItem(_ => throw new InvalidOperationException("Background work failed", e));
        }
    }
}

/// <summary>Raising <c>Func&lt;…, Task&gt;</c> events: every handler, one after another, each awaited.</summary>
public static class Events
{
    // A Func<Task> event invoked directly runs every handler but returns only the last one's task, so the others' work
    // (and their exceptions) would go unwaited.
    public static async Task RaiseAsync(this Func<Task>? ev)
    {
        if (ev == null) return;
        foreach (var h in ev.GetInvocationList().Cast<Func<Task>>()) await h();
    }

    public static async Task RaiseAsync<T>(this Func<T, Task>? ev, T arg)
    {
        if (ev == null) return;
        foreach (var h in ev.GetInvocationList().Cast<Func<T, Task>>()) await h(arg);
    }

    public static async Task RaiseAsync<T1, T2>(this Func<T1, T2, Task>? ev, T1 a, T2 b)
    {
        if (ev == null) return;
        foreach (var h in ev.GetInvocationList().Cast<Func<T1, T2, Task>>()) await h(a, b);
    }
}
