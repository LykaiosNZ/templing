using Microsoft.AspNetCore.Components;

namespace Templing.Services;

/// <summary>
/// Async work that nobody awaits ("fire and forget"): an event handler that has to await something (the clock's
/// reports, a store change), or a save that waits for a slider to settle. Start it with <see cref="Run"/>, never as
/// <c>async void</c> or a bare <c>_ = SomethingAsync()</c>: an <c>async void</c> that throws escapes past whoever raised
/// the event, and a discarded task drops its exception without a word. Here a failure goes to the handler the app was
/// built with: Program.cs logs it as Critical, which shows the error bar and reaches <see cref="ErrorReporter"/>; tests
/// throw it, so the test fails.
/// <para>
/// Components use <see cref="InComponent"/> instead, which hands a failure to Blazor (<c>DispatchExceptionAsync</c>), as
/// one from a lifecycle method would be.
/// </para>
/// <para>
/// An event whose handlers the raiser should wait for (a log's plan tag saved before the caller goes on) is a
/// <c>Func&lt;…, Task&gt;</c> event raised with <see cref="Events.RaiseAsync"/>, not this. Use this when the raiser can't
/// wait: the clock's report must not wait for a question the plan's step end asks.
/// </para>
/// </summary>
public sealed class FireAndForget(Action<Exception> failed)
{
    public void Run(Func<Task> work) => _ = RunAsync(work);

    private async Task RunAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) { failed(e); }
    }

    /// <summary>
    /// Starts work on a component's dispatcher without awaiting it: a menu item's dialog once the menu has closed, a
    /// reaction to navigation. Pass the component's own <c>InvokeAsync</c> and <c>DispatchExceptionAsync</c> (both
    /// protected, so only the component can hand them over).
    /// </summary>
    public static void InComponent(Func<Func<Task>, Task> invokeAsync, Func<Exception, Task> dispatchException, Func<Task> work) =>
        // the discard is safe: the work's own failure is caught and dispatched, and dispatching doesn't throw
        _ = invokeAsync(async () =>
        {
            try { await work(); }
            catch (Exception e) { await dispatchException(e); }
        });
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
