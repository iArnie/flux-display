using LibreHardwareMonitor.PawnIo;

namespace FluxDisplay;

public sealed class CpuTemperatureTests : AppTest
{
    [Fact]
    public void MissingPawnIoBlanksTheCpuFieldAndKeepsTheGpuReading()
    {
        PawnIo.Present = false;
        Computer.Devices =
        [
            new Device(HardwareType.Cpu, "CPU", new Reading(SensorType.Temperature, "Core (Tctl/Tdie)", 0)),
            new Device(HardwareType.GpuNvidia, "GPU", new Reading(SensorType.Temperature, "GPU Core", 32))
        ];
        using var service = new SensorService(Fields("cpu_temp"));
        service.Start();

        var (cpu, gpu) = service.Current;
        Assert.Null(cpu);
        Assert.Equal(32d, gpu);
        Assert.Equal(new byte[] { 0xEE, 0xEE, 0xEE, 3, 2, 0 }, DisplayDriver.BuildReport(cpu, gpu)[6..12]);
        Assert.Contains("cpu_temp(raw=NONE)", File.ReadAllText(LogPath));
    }

    [Theory]
    [InlineData(false, 0f, null)]
    [InlineData(false, 48f, 48d)]
    [InlineData(true, 0f, 0d)]
    [InlineData(true, 48f, 48d)]
    public void OnlyZeroCpuTemperatureWithoutPawnIoIsSuppressed(bool installed, float raw, double? expected)
    {
        PawnIo.Present = installed;
        Computer.Devices = [new Device(HardwareType.Cpu, "CPU",
            new Reading(SensorType.Load, "CPU Total", 0),
            new Reading(SensorType.Temperature, "CPU Package", raw))];
        using var service = new SensorService(Fields("cpu_load", "cpu_temp"));
        service.Start();

        Assert.Equal(0d, service.Current.f1);
        Assert.Equal(expected, service.Current.f2);
    }
}
