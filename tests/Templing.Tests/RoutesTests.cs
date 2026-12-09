using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;

namespace Templing.Tests;

/// <summary>
/// The app's addresses (Services/Routes.cs) against tests/contracts/routes.json, which tests/js/analytics.test.js runs
/// the analytics fold over: every page takes its template from Routes.Page, every template is in the contract, and the
/// links Routes builds are addresses the router has and ParsePractice reads back.
/// </summary>
public class RoutesTests
{
    static readonly string[] Contract = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "contracts", "routes.json")))!
        ["templates"]!.AsArray().Select(n => n!.GetValue<string>()).Order().ToArray();

    static readonly string[] Templates = typeof(Routes.Page).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).Order().ToArray();

    // every [Route] on a page in the app (@page and @attribute [Route] both compile to one)
    static readonly string[] PageRoutes = typeof(Routes).Assembly.GetTypes()
        .SelectMany(t => t.GetCustomAttributes<RouteAttribute>()).Select(r => r.Template).Order().ToArray();

    [Fact]
    public void Every_template_is_in_the_contract() => Assert.Equal(Contract, Templates);

    [Fact]
    public void Every_page_takes_its_template_from_Routes() => Assert.Equal(Templates, PageRoutes);

    /// <summary>Whether a link (base-relative, no leading slash) is an address the router has.</summary>
    static bool Routed(string link)
    {
        var path = new Uri(new Uri("https://example.com/templing/"), link).AbsolutePath["/templing/".Length..];
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return Templates.Any(t =>
        {
            var segs = t.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segs.Length == parts.Length && segs.Zip(parts).All(p => p.First.StartsWith('{') || p.First == p.Second);
        });
    }

    public static TheoryData<string> Links => new()
    {
        Routes.Dashboard, Routes.Library, Routes.Plans, Routes.Metronome, Routes.Timer, Routes.History, Routes.Stats,
        Routes.Settings, Routes.Pair, Routes.Piece("p1"), Routes.Plan("plan1"), Routes.MetronomeFree,
        Routes.MetronomePiece("p1"), Routes.MetronomePiece("p1", "s1"), Routes.MetronomePreset("m1"), Routes.TimerPiece("p1"),
        Routes.Practice(PracticePage.Timer, new OpensFree()),
    };

    [Theory, MemberData(nameof(Links))]
    public void Every_link_is_an_address_the_router_has(string link)
    {
        Assert.False(link.StartsWith('/'), "links are relative to <base href>");
        Assert.False(string.IsNullOrWhiteSpace(link), "MudBlazor draws a button with a blank Href as a plain button");
        Assert.True(Routed(link), link);
    }

    public static TheoryData<PracticePage, PracticeOpens?> Opens => new()
    {
        { PracticePage.Metronome, null },
        { PracticePage.Metronome, new OpensFree() },
        { PracticePage.Metronome, new OpensPiece("p1", null) },
        { PracticePage.Metronome, new OpensPiece("p1", "s1") },
        { PracticePage.Metronome, new OpensPreset("m1") },
        { PracticePage.Timer, null },
        { PracticePage.Timer, new OpensFree() },
        { PracticePage.Timer, new OpensPiece("p1", null) },
        // ids are escaped in the address and read back as they were
        { PracticePage.Metronome, new OpensPiece("a b/c?d#e", "ß 1") },
    };

    [Theory, MemberData(nameof(Opens))]
    public void A_practice_address_reads_back_as_what_it_opens(PracticePage page, PracticeOpens? opens)
    {
        var link = Routes.Practice(page, opens);
        Assert.Equal(new PracticeAddress(page, opens), Routes.ParsePractice(link));
        Assert.True(Routed(link), link);
    }

    [Theory]
    [InlineData("metronome?x=1#y", PracticePage.Metronome)]
    [InlineData("Metronome/", PracticePage.Metronome)]
    [InlineData("metronome/piece", PracticePage.Metronome)] // no id: Not found, so nothing loads
    [InlineData("timer/something", PracticePage.Timer)]
    public void A_practice_page_with_nothing_to_load_reads_as_the_page_as_it_is(string path, PracticePage page) =>
        Assert.Equal(new PracticeAddress(page, null), Routes.ParsePractice(path));

    sealed class SubpathNav : NavigationManager
    {
        public SubpathNav() => Initialize("https://example.com/templing/", "https://example.com/templing/metronome");
    }

    /// <summary>
    /// A navigation's target is the address as the app gave it: relative from NavigateTo (a plan moving to its next
    /// step), absolute from a link. Both read the same, under the subpath the app is served from.
    /// </summary>
    [Theory]
    [InlineData("timer")]
    [InlineData("https://example.com/templing/timer")]
    public void A_navigation_target_reads_relative_or_absolute(string target) =>
        Assert.Equal(new PracticeAddress(PracticePage.Timer, null), Routes.ParsePractice(new SubpathNav(), target));

    [Fact]
    public void A_relative_target_with_an_id_reads_back_as_what_it_opens()
    {
        var link = Routes.MetronomePiece("a b/c", "s1");
        Assert.Equal(new PracticeAddress(PracticePage.Metronome, new OpensPiece("a b/c", "s1")), Routes.ParsePractice(new SubpathNav(), link));
        Assert.Null(Routes.ParsePractice(new SubpathNav(), Routes.Library));
    }

    [Theory]
    [InlineData("")]
    [InlineData("library")]
    [InlineData("library/metronome")]
    [InlineData("metronomes")]
    public void Other_pages_arent_practice_pages(string path) => Assert.Null(Routes.ParsePractice(path));

    [Fact]
    public void A_plans_step_goes_to_its_practice_page()
    {
        Assert.Equal("timer", PlanRunner.StepUrl(new PlanStep { Kind = PlanStepKind.Rest }));
        Assert.Equal("metronome", PlanRunner.StepUrl(new PlanStep { Kind = PlanStepKind.Free }));
        Assert.Equal("metronome/piece/p1", PlanRunner.StepUrl(new PlanStep { PieceId = "p1" }));
        Assert.Equal("metronome/piece/p1/s1", PlanRunner.StepUrl(new PlanStep { PieceId = "p1", SectionId = "s1" }));
        Assert.Equal("timer/piece/p1", PlanRunner.StepUrl(new PlanStep { PieceId = "p1", Mode = StepMode.Timer }));
    }
}
