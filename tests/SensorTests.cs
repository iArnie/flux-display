using Microsoft.Extensions.Time.Testing;

namespace FluxDisplay;

public sealed class SensorTests : AppTest
{
    [Theory]
    [InlineData(null, 0, 61d, null)]
    [InlineData(null, 1, null, null)]
    [InlineData("NVIDIA", 3, 61d, null)]
    [InlineData("Ryzen", 0, null, null)]
    [InlineData("missing", 0, null, null)]
    [InlineData(null, 2, null, null)]
    public void TemperaturesRespectTheAdapterAndSensorName(
        string? match, int index, double? core, double? hotspot)
    {
        Computer.Devices =
        [
            new Device(HardwareType.GpuAmd, "Ryzen", new Reading(SensorType.Temperature, "GPU VR SoC", 47)),
            new Device(HardwareType.GpuNvidia, "Nvidia", new Reading(SensorType.Temperature, "GPU Core", 61))
        ];
        var config = Fields("gpu_temp", "gpu_hotspot");
        config.GpuMatch = match;
        config.GpuIndex = index;
        using var service = new SensorService(config);
        service.Start();
        Assert.Equal((core, hotspot), service.Current);
    }

    [Fact]
    public void CoreAndHotspotRemainIndependent()
    {
        Computer.Devices = [new Device(HardwareType.GpuAmd, "card",
            new Reading(SensorType.Temperature, "GPU Hot Spot", 87),
            new Reading(SensorType.Temperature, "GPU Core", 65))];
        using var service = new SensorService(Fields("gpu_temp", "gpu_hotspot"));
        service.Start();
        Assert.Equal(65d, service.Current.f1);
        Assert.Equal(87d, service.Current.f2);
    }

    [Theory]
    [InlineData(1500, 15)]
    [InlineData(0, 0)]
    public void FanKeepsTheFirstHeaderIncludingZeroRpm(float rpm, double expected)
    {
        var inner = new Device(HardwareType.SuperIO, "inner", new Reading(SensorType.Fan, "Fan 1", rpm),
            new Reading(SensorType.Fan, "Fan 2", 2800));
        var outer = new Device(HardwareType.SuperIO, "outer") { SubHardware = [inner] };
        Computer.Devices = [new Device(HardwareType.Motherboard, "board") { SubHardware = [outer] }];
        using var service = new SensorService(Fields("fan_rpm"));
        service.Start();
        Assert.Equal(expected, service.Current.f1);
        Assert.Equal(1, inner.Updates);
    }

    [Fact]
    public void MissingFanDoesNotUseGpuFanOrLogTwice()
    {
        Computer.Devices = [new Device(HardwareType.GpuNvidia, "card", new Reading(SensorType.Fan, "GPU Fan", 800))];
        using var service = new SensorService(Fields("fan_rpm", "fan_rpm"));
        service.Start();
        Assert.Null(service.Current.f1);
        Assert.Null(service.Current.f2);
        Assert.Single(File.ReadLines(LogPath), line => line.Contains("no matching sensor"));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    [InlineData(60)]
    public void ExpiryUsesThreePollIntervalsEvenWhenUpdatesFail(double seconds)
    {
        var cpu = new Device(HardwareType.Cpu, "CPU", new Reading(SensorType.Temperature, "Package", 73));
        Computer.Devices = [cpu];
        var clock = new FakeTimeProvider();
        var config = Fields("cpu_temp");
        config.PollIntervalSeconds = seconds;
        using var service = new SensorService(config, clock);
        service.Start();
        cpu.OnUpdate = () => throw new IOException("sensor offline");
        clock.Advance(TimeSpan.FromSeconds(seconds * 3) - TimeSpan.FromMilliseconds(1));
        Assert.Equal(73d, service.Current.f1);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Null(service.Current.f1);
    }
}
