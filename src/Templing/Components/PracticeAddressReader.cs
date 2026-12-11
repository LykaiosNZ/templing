using Microsoft.AspNetCore.Components;
using Templing.Services;

namespace Templing.Components;

/// <summary>
/// A practice page's address, read on every move between the page's addresses, once each. Two with no parameters
/// ("metronome" and "metronome/free") look the same to the router, which doesn't set the page's parameters again, so the
/// page reads the address itself (its route parameters are only there for the router to fill in).
/// </summary>
public sealed class PracticeAddressReader(PracticePage page)
{
    private string? _read;

    /// <summary>The page's address, if it has moved to a new one of its own since the last read; null if it's the same, or leaving.</summary>
    public PracticeAddress? Next(NavigationManager nav)
    {
        var path = Routes.Here(nav);
        if (path == _read || Routes.ParsePractice(path) is not { } here || here.Page != page) return null;
        _read = path;
        return here;
    }
}
