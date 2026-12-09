using Templing.Models;

namespace Templing.Services;

/// <summary>The built-in interval presets, until the user sets their own (Settings).</summary>
public static class IntervalPresets
{
    /// <summary>The Metronome's intervals.</summary>
    public static IReadOnlyList<IntervalPreset> Metronome { get; } = [P(10, 0, 1), P(15, 0, 1), P(5, 1, 2), P(10, 2, 3), P(2, 0.5, 4), P(0.5, 0.25, 8)];

    /// <summary>The Timer's countdown.</summary>
    public static IReadOnlyList<IntervalPreset> Timer { get; } = [P(5, 0, 1), P(10, 0, 1), P(15, 0, 1), P(20, 0, 1), P(10, 2, 3), P(2, 0.5, 4)];

    /// <summary>Work and rest in minutes, as people think of them.</summary>
    static IntervalPreset P(double work, double rest, int rounds) => new() { WorkSec = (int)Math.Round(work * 60), RestSec = (int)Math.Round(rest * 60), Rounds = rounds };
}
