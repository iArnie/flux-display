using System.Collections.Concurrent;
using HidSharp;

namespace FluxDisplay;

public sealed class LifecycleTests : AppTest
{
    // Gates control event ordering. The deadline is only a guard against a hung worker.
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task ReconnectDoesNotRefreshFailedSamplesAndNewDataRecovers()
    {
        var cpu = new Device(HardwareType.Cpu, "CPU", new Reading(SensorType.Temperature, "Package", 73));
        Computer.Devices = [cpu];
        var config = Fields("cpu_temp");
        config.PollIntervalSeconds = 1;
        using var sensors = new SensorService(config);
        sensors.Start();

        bool offline = true;
        cpu.OnUpdate = () =>
        {
            if (Volatile.Read(ref offline)) throw new IOException("offline");
        };

        var frames = new ConcurrentQueue<byte[]>();
        var reconnected = Signal();
        var recovered = Signal();
        var live = DisplayDriver.BuildReport(73, null);
        var blank = DisplayDriver.BuildReport(null, null);
        int opens = 0;
        DeviceList.Local.Enumerate = () => [new FakeDisplay(() =>
        {
            if (++opens == 1) return new HidStream { OnWrite = _ => throw new IOException("unplugged") };
            return new HidStream
            {
                OnWrite = bytes =>
                {
                    frames.Enqueue(bytes);
                    reconnected.TrySetResult();
                    if (bytes.SequenceEqual(live)) recovered.TrySetResult();
                }
            };
        })];

        using (var display = new DisplayDriver(() => sensors.Current))
        {
            display.Start();
            await reconnected.Task.WaitAsync(Deadline);
            Assert.Equal(blank, frames.First());
            Assert.Null(sensors.Current.f1);
            Volatile.Write(ref offline, false);
            await recovered.Task.WaitAsync(Deadline);
            Assert.Equal(73d, sensors.Current.f1);
        }
        Assert.Equal(blank, frames.Last());
        Assert.Single(File.ReadLines(LogPath), line => line.Contains("Poll failed"));
    }

    [Fact]
    public async Task DumpWaitsForAnActivePoll()
    {
        var entered = Signal();
        using var release = new ManualResetEventSlim();
        int active = 0, overlaps = 0;
        var cpu = new Device(HardwareType.Cpu, "CPU");
        Computer.Devices = [cpu];
        var config = Fields("cpu_temp");
        config.PollIntervalSeconds = 0.5;
        using var service = new SensorService(config);
        service.Start();
        cpu.OnUpdate = () =>
        {
            if (Interlocked.Increment(ref active) > 1) Interlocked.Increment(ref overlaps);
            entered.TrySetResult();
            release.Wait(Deadline);
            Interlocked.Decrement(ref active);
        };
        await entered.Task.WaitAsync(Deadline);
        var requested = Signal();
        var dump = Task.Run(() => { requested.SetResult(); service.DumpSensors(Folder); });
        try
        {
            await requested.Task.WaitAsync(Deadline);
            Assert.False(dump.IsCompleted);
        }
        finally { release.Set(); }
        await dump.WaitAsync(Deadline);
        Assert.Equal(0, overlaps);
        Assert.True(File.Exists(Path.Combine(Folder, "sensors-dump.txt")));
    }

    [Fact]
    public async Task SlowPollExpiresAndClosesOnlyAfterItReturns()
    {
        var entered = Signal();
        var closed = Signal();
        using var release = new ManualResetEventSlim();
        var cpu = new Device(HardwareType.Cpu, "CPU", new Reading(SensorType.Temperature, "Package", 73));
        Computer.Devices = [cpu];
        Computer.Closing = () => closed.TrySetResult();
        var config = Fields("cpu_temp");
        config.PollIntervalSeconds = 0.5;
        var service = new SensorService(config);
        service.Start();
        cpu.OnUpdate = () => { entered.TrySetResult(); release.Wait(Deadline); };
        try
        {
            await entered.Task.WaitAsync(Deadline);
            service.Dispose();
            Assert.Null(service.Current.f1);
            Assert.False(closed.Task.IsCompleted);
        }
        finally { release.Set(); }
        await closed.Task.WaitAsync(Deadline);
    }

    [Fact]
    public void StartupFailureClosesTheSensorComputer()
    {
        int closes = 0;
        Computer.Closing = () => closes++;
        Computer.Devices = [new Device(HardwareType.Cpu, "CPU")
        {
            OnUpdate = () => throw new IOException("prime failed")
        }];
        Assert.Equal(1, RunApp());
        Assert.Equal(1, closes);
        Assert.Contains("prime failed", System.Windows.Forms.MessageBox.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShutdownDuringOpenOrWriteLeavesCleanupToTheSender(bool blockOpen)
    {
        var entered = Signal();
        var closed = Signal();
        using var release = new ManualResetEventSlim();
        var frames = new ConcurrentQueue<byte[]>();
        int attempts = 0;
        void Block()
        {
            entered.TrySetResult();
            release.Wait(Deadline);
        }

        var device = new FakeDisplay(() =>
        {
            if (blockOpen) Block();
            return new HidStream
            {
                OnWrite = frame =>
                {
                    frames.Enqueue(frame);
                    if (frames.Count == 1) Block();
                },
                OnClose = () => closed.TrySetResult()
            };
        });
        DeviceList.Local.Enumerate = () => blockOpen && ++attempts == 1 ? [] : [device];
        var display = new DisplayDriver(() => (73, 61));
        display.Start();
        try
        {
            await entered.Task.WaitAsync(Deadline);
            display.Dispose();
            Assert.False(display.Connected);
            Assert.False(closed.Task.IsCompleted);
            Assert.Equal(blockOpen ? 0 : 1, frames.Count);
        }
        finally { release.Set(); }
        await closed.Task.WaitAsync(Deadline);
        Assert.False(display.Connected);
        if (blockOpen) Assert.Empty(frames);
        else Assert.Collection(frames,
            frame => Assert.Equal(DisplayDriver.BuildReport(73, 61), frame),
            frame => Assert.Equal(DisplayDriver.BuildReport(null, null), frame));
    }
}
