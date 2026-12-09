namespace Templing.Services;

/// <summary>Tap tempo: the beat of the last few taps. A pause of more than two seconds starts again.</summary>
public sealed class TapTempo
{
    const int Kept = 6;
    const double GapSec = 2;
    readonly List<DateTime> _taps = new();

    /// <summary>Taps counted so far.</summary>
    public int Count => _taps.Count;

    /// <summary>A tap at <paramref name="now"/>: the tempo of the taps so far, in bpm, or null until there are two.</summary>
    public double? Tap(DateTime now)
    {
        if (_taps.Count > 0 && (now - _taps[^1]).TotalSeconds > GapSec) _taps.Clear();
        _taps.Add(now);
        if (_taps.Count > Kept) _taps.RemoveAt(0);
        if (_taps.Count < 2) return null;
        var beat = (_taps[^1] - _taps[0]).TotalSeconds / (_taps.Count - 1);
        return 60 / beat;
    }
}
