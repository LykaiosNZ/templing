namespace Templing.Tests;

public class FireAndForgetTests
{
    [Fact]
    public void Work_that_fails_before_Run_returns_is_reported_on_the_callers_stack()
    {
        // so TestFire.Throw fails the test that made the call
        var fire = new FireAndForget(e => throw new InvalidOperationException("reported", e));
        var e = Assert.Throws<InvalidOperationException>(() => fire.Run(async () =>
        {
            await Task.CompletedTask;
            throw new ArgumentException("boom");
        }));
        Assert.IsType<ArgumentException>(e.InnerException);
    }

    [Fact]
    public async Task Work_that_fails_later_is_reported_when_it_fails()
    {
        var failures = new List<Exception>();
        var fire = new FireAndForget(failures.Add);
        var gate = new TaskCompletionSource();
        fire.Run(async () =>
        {
            await gate.Task;
            throw new ArgumentException("boom");
        });
        Assert.Empty(failures);
        gate.SetResult();
        await Task.Yield();
        for (var i = 0; i < 50 && failures.Count == 0; i++) await Task.Delay(10);
        Assert.IsType<ArgumentException>(Assert.Single(failures));
    }

    [Fact]
    public void Work_that_succeeds_reports_nothing()
    {
        var failures = new List<Exception>();
        new FireAndForget(failures.Add).Run(() => Task.CompletedTask);
        Assert.Empty(failures);
    }

    [Fact]
    public async Task RaiseAsync_awaits_every_handler_not_just_the_last()
    {
        var first = new TaskCompletionSource();
        var done = new List<string>();
        Func<Task>? ev = null;
        ev += async () => { await first.Task; done.Add("first"); };
        ev += () => { done.Add("second"); return Task.CompletedTask; };
        var raising = ev.RaiseAsync();
        Assert.False(raising.IsCompleted);
        first.SetResult();
        await raising;
        Assert.Equal(["first", "second"], done);
    }
}
