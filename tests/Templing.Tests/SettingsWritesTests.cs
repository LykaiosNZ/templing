using System.Text.RegularExpressions;

namespace Templing.Tests;

/// <summary>
/// Settings change only through <see cref="SettingsService"/> (or a service method that calls it), so every change is
/// saved and raises its event. A source scan: it can't see a write through an alias (<c>var m = Settings.Current.Metronome;
/// m.Flash = true;</c>), so don't make one.
/// </summary>
public partial class SettingsWritesTests
{
    /// <summary>Where settings are allowed to be written as they are: the service, the store, restoring, the demo, the models.</summary>
    static readonly string[] Allowed = ["SettingsService.cs", "DataStore.cs", "Backup.cs", "DemoData.cs", "Models.cs"];

    static IEnumerable<(string file, int line, string text)> Lines(string ext)
    {
        var src = Path.Combine(Repo.Root, "src", "Templing");
        foreach (var f in Directory.EnumerateFiles(src, "*" + ext, SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || Allowed.Contains(Path.GetFileName(f))) continue;
            var lines = File.ReadAllLines(f);
            for (var i = 0; i < lines.Length; i++) yield return (Path.GetFileName(f), i + 1, lines[i]);
        }
    }

    [Fact]
    public void Nothing_assigns_to_settings_directly()
    {
        var found = Lines(".cs").Concat(Lines(".razor"))
            .Where(l => Assignment().IsMatch(l.text))
            .Select(l => $"{l.file}:{l.line}: {l.text.Trim()}").ToList();
        Assert.Empty(found);
    }

    [Fact]
    public void Pages_bind_no_settings_and_read_them_through_the_service()
    {
        var found = Lines(".razor")
            .Where(l => l.text.Contains("Store.Settings") || BindToSettings().IsMatch(l.text))
            .Select(l => $"{l.file}:{l.line}: {l.text.Trim()}").ToList();
        Assert.Empty(found);
    }

    // Settings.X = …, Metro.Settings.X.Y += …, _settings.Current.X ??= … (not ==, and not an event: Changed +=)
    [GeneratedRegex(@"(?<![\w])_?[sS]ettings(\.Current)?\.(?!Changed\b)[\w.]+\s*(\?\?=|\+=|-=|=)(?!=)")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"@bind-[\w:-]*=""[^""]*(?<!\w)Settings\.")]
    private static partial Regex BindToSettings();
}
