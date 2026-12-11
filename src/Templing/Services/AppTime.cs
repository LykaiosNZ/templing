namespace Templing.Services;

/// <summary>
/// The date and time as the app reads them, from one <see cref="TimeProvider"/> (tests hand in a fake one), so the app
/// doesn't read <c>DateTime.Now</c> or <c>DateTime.Today</c> (left: elapsed-time measurements, and the models' defaults
/// for old rows without a date). <see cref="Format"/> and <see cref="Stats"/> take today as a parameter.
/// <see cref="DayChanged"/> fires once the local day turns, so a screen left open past midnight redraws.
/// </summary>
public sealed class AppTime : IDisposable
{
    private readonly TimeProvider _time;
    private readonly FireAndForget _fire;
    private readonly ITimer _tick;
    private DateTime _day;

    public AppTime(TimeProvider time, FireAndForget fire)
    {
        _time = time; _fire = fire;
        _day = Today;
        // checked each minute rather than set for midnight, which a sleeping device or a new time zone would miss
        _tick = time.CreateTimer(_ => CheckDay(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    /// <summary>The local date and time.</summary>
    public DateTime Now => _time.GetLocalNow().DateTime;
    /// <summary>The local date and time with its offset (a backup's time stamp).</summary>
    public DateTimeOffset NowWithOffset => _time.GetLocalNow();
    /// <summary>The local date.</summary>
    public DateTime Today => Now.Date;

    /// <summary>The local day has turned (checked each minute).</summary>
    public event Action? DayChanged;

    private void CheckDay()
    {
        if (Today == _day) return;
        _day = Today;
        // from a timer, which nobody awaits: a handler that fails is reported (FireAndForget), not thrown into the timer
        _fire.Run(() => { DayChanged?.Invoke(); return Task.CompletedTask; });
    }

    public void Dispose() => _tick.Dispose();
}
