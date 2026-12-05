namespace Templing.Services;

/// <summary>A language the app is translated into: its code (a <c>Strings.&lt;code&gt;.resx</c>) and its name in itself.</summary>
public record Language(string Code, string Name);

/// <summary>
/// Which languages the app speaks and which one it runs in (docs/localisation.md). All UI text is in
/// <c>Resources/Strings.resx</c> (English, read through the generated <see cref="Strings"/> class); a translation is a
/// <c>Strings.&lt;code&gt;.resx</c> beside it plus a line in <see cref="All"/>. The boot script in index.html picks the
/// language and starts Blazor in it (<c>templingCulture</c>): the user's choice (<c>AppSettings.Language</c>), else the
/// first of the browser's languages the app has, else English. The .NET culture can't change after that (Blazor only
/// downloads the date and number data for it), so changing the language reloads the app.
/// </summary>
public static class Languages
{
    /// <summary>
    /// Every language there's a translation for, English first. Names are written in the language itself ("Deutsch"),
    /// so someone can find theirs. <c>LanguageTests</c> checks this against the .resx files and index.html's
    /// <c>templingLanguages</c>, the boot script's copy of the codes.
    /// </summary>
    public static readonly IReadOnlyList<Language> All =
    [
        new("en", "English"),
    ];

    public const string Default = "en";

    public static Language? Find(string? code) =>
        string.IsNullOrEmpty(code) ? null : All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Called once the app has started (App.razor), when the translation can be read. Blazor only loads the satellite
    /// assembly holding it in <c>RunAsync</c>, after <c>Program</c> has built the services, and a string read before
    /// then (a service's default name) makes the ResourceManager remember that there's no translation, and give the
    /// English from then on. This makes it look again.
    /// </summary>
    public static void Loaded() => Strings.ResourceManager.ReleaseAllResources();

    /// <summary>The CLDR plural category of a whole number in a language: "one", "few", "many" or "other".</summary>
    /// <remarks>
    /// Integer rules only (counts in the app are whole), from CLDR. A new language whose rules aren't one of these
    /// adds a case; anything unlisted gets English's (one for 1, otherwise other).
    /// </remarks>
    public static string PluralCategory(string language, long n)
    {
        n = Math.Abs(n);
        long i10 = n % 10, i100 = n % 100;
        return language switch
        {
            // no plural forms
            "ja" or "zh" or "ko" or "vi" or "th" or "id" or "ms" => "other",
            // 0 and 1 are singular
            "fr" or "pt" or "hi" or "bn" or "fa" => n is 0 or 1 ? "one" : "other",
            "ru" or "uk" or "be" or "sr" or "hr" or "bs" =>
                i10 == 1 && i100 != 11 ? "one" : i10 is >= 2 and <= 4 && i100 is < 12 or > 14 ? "few" : "many",
            "pl" => n == 1 ? "one" : i10 is >= 2 and <= 4 && i100 is < 12 or > 14 ? "few" : "many",
            "cs" or "sk" => n == 1 ? "one" : n is >= 2 and <= 4 ? "few" : "other",
            "lt" => i10 == 1 && i100 is < 11 or > 19 ? "one" : i10 >= 2 && i100 is < 11 or > 19 ? "few" : "other",
            "lv" => i10 == 0 || i100 is >= 11 and <= 19 ? "zero" : i10 == 1 && i100 != 11 ? "one" : "other",
            "ro" => n == 1 ? "one" : n == 0 || i100 is >= 2 and <= 19 ? "few" : "other",
            "ga" => n == 1 ? "one" : n == 2 ? "two" : n is >= 3 and <= 6 ? "few" : n is >= 7 and <= 10 ? "many" : "other",
            "ar" => n switch { 0 => "zero", 1 => "one", 2 => "two", _ => i100 is >= 3 and <= 10 ? "few" : i100 >= 11 ? "many" : "other" },
            "he" => n == 1 ? "one" : n == 2 ? "two" : "other",
            _ => n == 1 ? "one" : "other",
        };
    }
}
