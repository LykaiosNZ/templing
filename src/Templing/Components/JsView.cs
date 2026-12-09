using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Templing.Components;

/// <summary>
/// A component that a JS view draws: it renders an element (<c>@ref="Host"</c>) and its data attributes, and on its
/// first render hands the element to <see cref="Module"/>'s <see cref="Mount"/> function, which returns the view. The
/// view follows what it shows itself (it watches the clock or the metronome) and is disposed with the component, so a
/// page can have any number of them and no service draws anything.
/// </summary>
public abstract class JsView : ComponentBase, IAsyncDisposable
{
    [Inject] IJSRuntime JS { get; set; } = default!;

    /// <summary>The element the view draws into.</summary>
    protected ElementReference Host;

    /// <summary>The module that draws it, e.g. "./js/countdown.js".</summary>
    protected abstract string Module { get; }

    /// <summary>The module's function that mounts a view on an element and returns it (with a <c>dispose()</c>).</summary>
    protected virtual string Mount => "mount";

    IJSObjectReference? _mod, _view;
    bool _disposed;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try
        {
            _mod = await JS.InvokeAsync<IJSObjectReference>("import", Module);
            // disposed while it loaded (the page was left at once): the element is gone, so there's nothing to draw in.
            // Removing the element and disposing happen together, so past this the element is still there.
            if (_disposed) { await _mod.DisposeAsync(); _mod = null; return; }
            var view = await _mod.InvokeAsync<IJSObjectReference>(Mount, Host);
            // disposed while mounting (the page was left at once): the view mustn't go on watching
            if (_disposed) await ReleaseAsync(view);
            else _view = view;
        }
        catch (JSDisconnectedException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        try
        {
            if (_view != null) await ReleaseAsync(_view);
            if (_mod != null) await _mod.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        GC.SuppressFinalize(this);
    }

    static async Task ReleaseAsync(IJSObjectReference view)
    {
        await view.InvokeVoidAsync("dispose");
        await view.DisposeAsync();
    }
}
