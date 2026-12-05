using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Components;
using Templing.Services;

namespace Templing;

/// <summary>Text helpers for <see cref="Strings"/>, in the same namespace so they're everywhere it is.</summary>
public static class TextExtensions
{
    static readonly ConcurrentDictionary<string, Dictionary<string, string>> Forms = new();

    /// <summary>
    /// A count in words, from a string with one form per plural category: <c>one={0} step|other={0} steps</c>.
    /// {0} is the count (formatted for the culture); further arguments are {1}, {2}…. A language lists the
    /// categories it has (<see cref="Languages.PluralCategory"/>); a missing one falls back to "other".
    /// </summary>
    public static string Plural(this string forms, long n, params object?[] args)
    {
        var map = Forms.GetOrAdd(forms, Parse);
        var cat = Languages.PluralCategory(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, n);
        var text = map.GetValueOrDefault(cat) ?? map.GetValueOrDefault("other") ?? forms;
        return string.Format(CultureInfo.CurrentCulture, text, [n, .. args]);
    }

    /// <summary>A list in words: "2", "2 and 3", "2, 3 and 5" (Common_ListSeparator, Common_ListAnd).</summary>
    public static string JoinAnd(this IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count <= 1 ? string.Concat(list)
            : string.Format(Strings.Common_ListAnd, string.Join(Strings.Common_ListSeparator, list.SkipLast(1)), list[^1]);
    }

    /// <summary>The text with its first letter in upper case, as the language does it ("today" → "Today").</summary>
    public static string Capitalise(this string text) =>
        text.Length == 0 ? text : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];

    /// <summary>
    /// A feature's name ("Speed trainer") as it's written inside a sentence: "speed trainer" in English, as it is in
    /// languages that keep the capital (Common_LowerCaseInSentence).
    /// </summary>
    public static string InSentence(this string name) =>
        Strings.Common_LowerCaseInSentence == "true" ? name.ToLower(CultureInfo.CurrentCulture) : name;

    /// <summary>
    /// A string with markup in its arguments, for text that has a bold part mid-sentence ("Paused. <b>4:12</b> practised."):
    /// the string and plain arguments are encoded, <see cref="MarkupString"/> arguments (<see cref="Strong"/>) go in as they are.
    /// </summary>
    public static MarkupString Html(this string format, params object?[] args) =>
        new(string.Format(CultureInfo.CurrentCulture, WebUtility.HtmlEncode(format),
            args.Select(a => a is MarkupString m ? m.Value : WebUtility.HtmlEncode(Convert.ToString(a, CultureInfo.CurrentCulture))).ToArray<object?>()));

    /// <summary>Bold text for <see cref="Html"/>.</summary>
    public static MarkupString Strong(string text) => new($"<strong>{WebUtility.HtmlEncode(text)}</strong>");

    static Dictionary<string, string> Parse(string forms)
    {
        var map = new Dictionary<string, string>();
        foreach (var part in forms.Split('|'))
        {
            var eq = part.IndexOf('=');
            if (eq > 0) map[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        return map;
    }
}
