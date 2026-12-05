using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Templing.Tests;

/// <summary>
/// The text in Resources/Strings.resx and its translations (docs/localisation.md): every string is used and formats,
/// a translation has only keys English has, with the same placeholders, and <see cref="Languages.All"/> lists them.
/// </summary>
public partial class LanguageTests
{
    static string ResourceDir => Path.Combine(Repo.Root, "src", "Templing", "Resources");

    /// <summary>A .resx file's strings, key → value.</summary>
    static Dictionary<string, string> Read(string file) =>
        XDocument.Load(file).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

    static Dictionary<string, string> English => Read(Path.Combine(ResourceDir, "Strings.resx"));

    /// <summary>Translations: Strings.&lt;code&gt;.resx, by code.</summary>
    static Dictionary<string, string> Translations =>
        Directory.GetFiles(ResourceDir, "Strings.*.resx").ToDictionary(f => Path.GetFileName(f).Split('.')[1], f => f);

    [Fact]
    public void Every_translation_is_listed_and_every_listed_language_has_one()
    {
        var listed = Languages.All.Select(l => l.Code).Where(c => c != Languages.Default).Order().ToList();
        Assert.Equal(Translations.Keys.Order().ToList(), listed);
        Assert.Equal(Languages.Default, Languages.All[0].Code);
        Assert.Equal(Languages.All.Count, Languages.All.Select(l => l.Code).Distinct().Count());
    }

    [Fact]
    public void Translations_have_only_english_keys_with_the_same_placeholders()
    {
        var english = English;
        foreach (var (code, file) in Translations)
            foreach (var (key, value) in Read(file))
            {
                // MudBlazor's own text (AppMudLocalizer) isn't in the English file: MudBlazor has its own English
                if (key.StartsWith("Mud_")) continue;
                Assert.True(english.TryGetValue(key, out var en), $"{code}: {key} isn't in Strings.resx");
                Assert.True(Placeholders(en).SetEquals(Placeholders(value)), $"{code}: {key} has other placeholders than the English");
                if (IsPlural(en)) Assert.True(IsPlural(value), $"{code}: {key} should be a plural (docs/localisation.md)");
            }
    }

    [Fact]
    public void Every_string_formats()
    {
        object?[] args = [1, 2, 3, 4, 5];
        foreach (var (key, value) in English)
        {
            if (IsPlural(value))
            {
                Assert.True(value.Split('|').Any(f => f.TrimStart().StartsWith("other=")), $"{key}: a plural needs an \"other\" form");
                foreach (var n in new[] { 0, 1, 2, 5 }) value.Plural(n, 2, 3, 4);
            }
            else if (Placeholders(value).Count > 0) string.Format(value, args);
        }
    }

    /// <summary>
    /// Every string is read somewhere: as <c>Strings.Key</c>, or through a prefix the code looks up by name
    /// (Sound_ in ClickSounds). A string nothing reads is left over from a change and would only cost translators time.
    /// </summary>
    [Fact]
    public void Every_string_is_used()
    {
        var src = Path.Combine(Repo.Root, "src", "Templing");
        var code = string.Concat(Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".razor")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));
        var used = UsedKey().Matches(code).Select(m => m.Groups[1].Value).ToHashSet();
        var unused = English.Keys.Where(k => !used.Contains(k) && !k.StartsWith("Sound_")).ToList();
        Assert.Empty(unused);
    }

    [Fact]
    public void Every_click_sound_has_a_name()
    {
        foreach (var s in ClickSounds.All)
        {
            var word = s.Id.Split('_')[1];
            Assert.NotNull(Strings.ResourceManager.GetString("Sound_" + word, CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData("en", 0, "other")]
    [InlineData("en", 1, "one")]
    [InlineData("en", 2, "other")]
    [InlineData("fr", 0, "one")]
    [InlineData("fr", 1, "one")]
    [InlineData("fr", 2, "other")]
    [InlineData("ja", 1, "other")]
    [InlineData("ru", 1, "one")]
    [InlineData("ru", 3, "few")]
    [InlineData("ru", 5, "many")]
    [InlineData("ru", 11, "many")]
    [InlineData("ru", 21, "one")]
    [InlineData("ru", 22, "few")]
    [InlineData("pl", 1, "one")]
    [InlineData("pl", 22, "few")]
    [InlineData("pl", 21, "many")]
    [InlineData("pl", 12, "many")]
    [InlineData("cs", 3, "few")]
    [InlineData("cs", 5, "other")]
    [InlineData("ar", 0, "zero")]
    [InlineData("ar", 2, "two")]
    [InlineData("ar", 103, "few")]
    [InlineData("ar", 111, "many")]
    [InlineData("ar", 100, "other")]
    public void Plural_categories(string language, long n, string category) =>
        Assert.Equal(category, Languages.PluralCategory(language, n));

    [Fact]
    public void Plural_picks_the_form_and_formats_the_count()
    {
        using var _ = new CultureScope("en-NZ");
        const string forms = "one={0} step of {1}|other={0} steps of {1}";
        Assert.Equal("1 step of Scales", forms.Plural(1, "Scales"));
        Assert.Equal("1,200 steps of Scales", "one={0:N0} step of {1}|other={0:N0} steps of {1}".Plural(1200, "Scales"));
        Assert.Equal("0 steps of Scales", forms.Plural(0, "Scales"));
        // a language's category with no form of its own falls back to "other"
        using var ru = new CultureScope("ru-RU");
        Assert.Equal("3 steps of Scales", forms.Plural(3, "Scales"));
    }

    [Fact]
    public void Lists_join_with_and()
    {
        using var _ = new CultureScope("en-NZ");
        Assert.Equal("", Array.Empty<string>().JoinAnd());
        Assert.Equal("2", new[] { "2" }.JoinAnd());
        Assert.Equal("2 and 3", new[] { "2", "3" }.JoinAnd());
        Assert.Equal("2, 3 and 5", new[] { "2", "3", "5" }.JoinAnd());
    }

    [Fact]
    public void Html_encodes_text_but_not_markup_arguments()
    {
        var html = "{0} <b> {1}".Html(TextExtensions.Strong("4:12 & more"), "<i>");
        Assert.Equal("<strong>4:12 &amp; more</strong> &lt;b&gt; &lt;i&gt;", html.Value);
    }

    /// <summary>
    /// The boot script starts Blazor in one of these, and the culture can't change after that: a language it doesn't
    /// list is never used, and one it lists but the app doesn't have would leave the app in English with that
    /// language's dates and plurals.
    /// </summary>
    [Fact]
    public void The_boot_script_lists_the_same_languages()
    {
        var html = File.ReadAllText(Path.Combine(Repo.Root, "src", "Templing", "wwwroot", "index.html"));
        var list = BootLanguages().Match(html);
        Assert.True(list.Success, "index.html has no templingLanguages");
        var codes = Regex.Matches(list.Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(Languages.All.Select(l => l.Code).ToList(), codes);
    }

    static HashSet<string> Placeholders(string s) =>
        Placeholder().Matches(s.Replace("{{", "").Replace("}}", "")).Select(m => m.Groups[1].Value).ToHashSet();

    static bool IsPlural(string s) => PluralForm().IsMatch(s);

    [GeneratedRegex(@"\{(\d+)[^}]*\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^\s*(zero|one|two|few|many|other)=")]
    private static partial Regex PluralForm();

    [GeneratedRegex(@"\bStrings\.([A-Za-z0-9_]+)")]
    private static partial Regex UsedKey();

    [GeneratedRegex(@"var templingLanguages = \[([^\]]*)\]")]
    private static partial Regex BootLanguages();

    /// <summary>Runs the rest of a test in a culture, and puts the old one back.</summary>
    sealed class CultureScope : IDisposable
    {
        readonly CultureInfo _culture = CultureInfo.CurrentCulture, _ui = CultureInfo.CurrentUICulture;

        public CultureScope(string name) => CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);

        public void Dispose() { CultureInfo.CurrentCulture = _culture; CultureInfo.CurrentUICulture = _ui; }
    }
}
