using Microsoft.AspNetCore.Components;

namespace Templing.Services;

// The app's addresses, in one place. Pages take their templates from Routes.Page (@attribute [Route(...)], never a
// bare @page), links and navigation are built here, and the practice pages' addresses are read back here
// (ParsePractice), by PracticeGuard, PlanRunner and the pages themselves.
//
// A new page needs its template in Routes.Page and in tests/contracts/routes.json: RoutesTests fails on a page whose
// template isn't there, and tests/js/analytics.test.js runs the analytics fold in index.html (templingUmami) over every
// template, so an id in a new kind of address can't reach Umami. An id in a new place needs the fold's pattern changed.

/// <summary>The two pages practice happens on.</summary>
public enum PracticePage { Metronome, Timer }

/// <summary>A practice page's address loads free practice ("metronome/free").</summary>
public sealed record OpensFree;
/// <summary>... a piece, on a section if given ("metronome/piece/{id}/{section}").</summary>
public sealed record OpensPiece(string PieceId, string? SectionId);
/// <summary>... a custom metronome ("metronome/preset/{id}").</summary>
public sealed record OpensPreset(string PresetId);
/// <summary>What a practice page's address loads.</summary>
public union PracticeOpens(OpensFree, OpensPiece, OpensPreset);

/// <summary>A practice page's address: the page, and what it loads (null: the page as it is, "metronome").</summary>
public sealed record PracticeAddress(PracticePage Page, PracticeOpens? Opens);

public static class Routes
{
    /// <summary>The router's templates, for <c>@attribute [Route(Routes.Page.X)]</c>. Every one is in tests/contracts/routes.json.</summary>
    public static class Page
    {
        public const string Dashboard = "/";
        public const string Library = "/library";
        public const string Piece = "/library/{Id}";
        public const string Plans = "/plans";
        public const string Plan = "/plans/{Id}";
        public const string Metronome = "/metronome";
        public const string MetronomeFree = "/metronome/free";
        public const string MetronomePiece = "/metronome/piece/{PieceId}";
        public const string MetronomeSection = "/metronome/piece/{PieceId}/{SectionId}";
        public const string MetronomePreset = "/metronome/preset/{PresetId}";
        public const string Timer = "/timer";
        public const string TimerFree = "/timer/free";
        public const string TimerPiece = "/timer/piece/{PieceId}";
        public const string History = "/history";
        public const string Stats = "/stats";
        public const string Settings = "/settings";
        /// <summary>A pairing link, "pair#{code}"; the boot script in index.html takes the code out first.</summary>
        public const string Pair = "/pair";
        public const string NotFound = "/not-found";
    }

    // Links are relative to <base href> (the app is served from /templing/), so none starts with "/".

    /// <summary>"./", not "": MudBlazor draws a button with a blank <c>Href</c> as a plain button, which goes nowhere.</summary>
    public const string Dashboard = "./";
    public const string Library = "library";
    public const string Plans = "plans";
    public const string Metronome = "metronome";
    public const string Timer = "timer";
    public const string History = "history";
    public const string Stats = "stats";
    public const string Settings = "settings";
    public const string Pair = "pair";

    public static string Piece(string id) => $"library/{E(id)}";
    public static string Plan(string id) => $"plans/{E(id)}";

    /// <summary>A practice page with what it loads.</summary>
    public static string Practice(PracticePage page, PracticeOpens? opens) => PageName(page) + opens switch
    {
        null => "",
        OpensFree => "/free",
        OpensPiece p => p.SectionId is { } s ? $"/piece/{E(p.PieceId)}/{E(s)}" : $"/piece/{E(p.PieceId)}",
        OpensPreset p => $"/preset/{E(p.PresetId)}",
    };

    public static string MetronomeFree => Practice(PracticePage.Metronome, new OpensFree());
    public static string MetronomePiece(string pieceId, string? sectionId = null) => Practice(PracticePage.Metronome, new OpensPiece(pieceId, sectionId));
    public static string MetronomePreset(string presetId) => Practice(PracticePage.Metronome, new OpensPreset(presetId));
    public static string TimerPiece(string pieceId) => Practice(PracticePage.Timer, new OpensPiece(pieceId, null));

    /// <summary>Where the app is now: the base-relative path, without query or fragment.</summary>
    public static string Here(NavigationManager nav) => nav.ToBaseRelativePath(nav.Uri).Split('?', '#')[0];

    /// <summary>
    /// Reads where a navigation is going (<c>LocationChangingContext.TargetLocation</c>) as a practice page's address.
    /// That's the address as given to <c>NavigateTo</c>, so it's relative ("timer") when the app navigates, and absolute
    /// for a link: <see cref="NavigationManager.ToBaseRelativePath"/> throws on a relative one, so it's made absolute first.
    /// </summary>
    public static PracticeAddress? ParsePractice(NavigationManager nav, string location) =>
        ParsePractice(nav.ToBaseRelativePath(nav.ToAbsoluteUri(location).AbsoluteUri));

    /// <summary>
    /// Reads a base-relative path (no query or fragment) as a practice page's address, or null if it isn't one. A part
    /// the page doesn't know ("metronome/piece" with no id) reads as the page as it is, as the router would send it to
    /// Not found anyway.
    /// </summary>
    public static PracticeAddress? ParsePractice(string path)
    {
        var parts = path.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        PracticePage? page = parts[0].ToLowerInvariant() switch
        {
            Metronome => PracticePage.Metronome,
            Timer => PracticePage.Timer,
            _ => null,
        };
        if (page is not { } p) return null;
        PracticeOpens? opens = parts.Length < 2 ? null : parts[1].ToLowerInvariant() switch
        {
            "free" => new OpensFree(),
            "piece" when parts.Length > 2 => new OpensPiece(U(parts[2]), parts.Length > 3 ? U(parts[3]) : null),
            "preset" when parts.Length > 2 => new OpensPreset(U(parts[2])),
            _ => null,
        };
        return new PracticeAddress(p, opens);
    }

    static string PageName(PracticePage page) => page switch
    {
        PracticePage.Metronome => Metronome,
        PracticePage.Timer => Timer,
        _ => throw new ArgumentOutOfRangeException(nameof(page)),
    };

    static string E(string id) => Uri.EscapeDataString(id);
    static string U(string part) => Uri.UnescapeDataString(part);
}
