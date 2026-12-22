using HidSharp;
using Microsoft.Extensions.Time.Testing;

namespace FluxDisplay;

public sealed class DisplayTimingTests : AppTest
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task ReportsUseOneDedicatedBackgroundThread()
    {
        var first = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        DeviceList.Local.Enumerate = () => [new FakeDisplay(() => new HidStream
        {
            OnWrite = _ =>
            {
                if (!first.TrySetResult(Thread.CurrentThread)) second.TrySetResult(Thread.CurrentThread);
            }
        })];

        using var display = new DisplayDriver(() => (73, 61));
        display.Start();
        var worker = await first.Task.WaitAsync(Deadline);
        Assert.Same(worker, await second.Task.WaitAsync(Deadline));
        Assert.False(worker.IsThreadPoolThread);
        Assert.True(worker.IsBackground);
        Assert.Equal(TimeSpan.FromMilliseconds(500), DisplayDriver.RefreshInterval);
    }

    [Theory]
    [InlineData(500, 0, null)]
    [InlineData(500, 499, null)]
    [InlineData(1000, 0, "Gap: 1000 ms, HID write: 0 ms")]
    [InlineData(0, 500, "Gap: 500 ms, HID write: 500 ms")]
    [InlineData(500, 640, "Gap: 1140 ms, HID write: 640 ms")]
    public async Task ReportGapAndWriteTimeAreMeasuredSeparately(int before, int during, string? expected)
    {
        var clock = new FakeTimeProvider();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int frame = 0;
        DeviceList.Local.Enumerate = () => [new FakeDisplay(() => new HidStream
        {
            OnWrite = _ =>
            {
                if (frame != 2) return;
                clock.Advance(TimeSpan.FromMilliseconds(during));
                done.TrySetResult();
            }
        })];

        using (var display = new DisplayDriver(() =>
        {
            if (++frame == 2) clock.Advance(TimeSpan.FromMilliseconds(before));
            return (73, 61);
        }, clock))
        {
            display.Start();
            await done.Task.WaitAsync(Deadline);
        }
        var log = File.ReadAllText(LogPath);
        if (expected == null) Assert.DoesNotContain("Display report delayed", log);
        else Assert.Contains(expected, log);
    }

    [Fact]
    public async Task RepeatedDelaysAreRateLimitedAndWarningsResume()
    {
        var clock = new FakeTimeProvider();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        DeviceList.Local.Enumerate = () => [new FakeDisplay(() => new HidStream
        {
            OnWrite = _ =>
            {
                switch (++writes)
                {
                    case 1: clock.Advance(TimeSpan.FromMilliseconds(600)); break;
                    case 2: clock.Advance(TimeSpan.FromSeconds(1)); break;
                    case 3: clock.Advance(TimeSpan.FromSeconds(29)); done.TrySetResult(); break;
                }
            }
        })];

        using (var display = new DisplayDriver(() => (73, 61), clock))
        {
            display.Start();
            await done.Task.WaitAsync(Deadline);
        }
        Assert.Collection(File.ReadLines(LogPath).Where(s => s.Contains("Display report delayed")),
            line => Assert.Contains("first report, HID write: 600 ms", line),
            line => Assert.Contains("Gap: 29000 ms, HID write: 29000 ms", line));
    }

    [Fact]
    public async Task TimeDisconnectedDoesNotCountAsAReportDelay()
    {
        var clock = new FakeTimeProvider();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int opens = 0, writes = 0;
        DeviceList.Local.Enumerate = () => [new FakeDisplay(() => ++opens == 1
            ? new HidStream { OnWrite = _ =>
                {
                    if (++writes == 2) throw new IOException("unplugged");
                } }
            : new HidStream { OnWrite = _ => done.TrySetResult() })];

        using (var display = new DisplayDriver(() =>
        {
            if (writes == 1) clock.Advance(TimeSpan.FromSeconds(5));
            return (73, 61);
        }, clock))
        {
            display.Start();
            await done.Task.WaitAsync(Deadline);
        }
        var log = File.ReadAllText(LogPath);
        Assert.Contains("Display write failed: unplugged", log);
        Assert.DoesNotContain("Display report delayed", log);
    }
}
