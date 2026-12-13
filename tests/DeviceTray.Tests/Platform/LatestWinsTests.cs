using DeviceTray.Platform.Audio;
using Xunit;

namespace DeviceTray.Tests.Platform;

public sealed class LatestWinsTests
{
    [Fact]
    public async Task Values_posted_while_one_is_applied_collapse_to_the_newest()
    {
        var applied = new List<int>();
        using var first = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var done = new TaskCompletionSource();
        var writer = new LatestWins<int>((_, v) =>
        {
            if (v == 1) { first.Set(); release.Wait(TimeSpan.FromSeconds(5)); }
            lock (applied) applied.Add(v);
            if (v == 9) done.TrySetResult();
        }, (_, _) => { });

        writer.Post("a", 1);
        Assert.True(first.Wait(TimeSpan.FromSeconds(5)));
        for (int i = 2; i <= 9; i++) writer.Post("a", i); // a slider drag while the device is slow
        release.Set();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal([1, 9], applied);
    }

    [Fact]
    public async Task A_failing_step_is_reported_and_later_values_still_apply()
    {
        var errors = new List<string>();
        var ok = new TaskCompletionSource<int>();
        var writer = new LatestWins<int>((_, v) =>
        {
            if (v == 1) throw new InvalidOperationException("boom");
            ok.TrySetResult(v);
        }, (key, ex) => { lock (errors) errors.Add(key + ":" + ex.Message); });

        writer.Post("a", 1);
        for (int i = 0; i < 200 && errors.Count == 0; i++) await Task.Delay(10);
        writer.Post("a", 2);

        Assert.Equal(2, await ok.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(["a:boom"], errors);
    }
}
