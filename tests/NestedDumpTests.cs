namespace FluxDisplay;

public sealed class NestedDumpTests : AppTest
{
    [Fact]
    public void DumpVisitsTheSameNestedFanAsPollingAndUpdatesEachNodeOnce()
    {
        var fan = new Device(HardwareType.SuperIO, "Inner", new Reading(SensorType.Fan, "CPU fan", 1500));
        var controller = new Device(HardwareType.SuperIO, "Outer") { SubHardware = [fan] };
        var empty = new Device(HardwareType.SuperIO, "Unused");
        var board = new Device(HardwareType.Motherboard, "Board") { SubHardware = [controller, empty] };
        var gpu = new Device(HardwareType.GpuNvidia, "Card", new Reading(SensorType.Temperature, "GPU Core", null));
        Device[] nodes = [board, controller, fan, empty, gpu];
        Computer.Devices = [board, gpu];

        using var sensors = new SensorService(Fields("fan_rpm"));
        sensors.Start();
        Assert.Equal(15d, sensors.Current.f1);
        Assert.All(nodes, node => Assert.Equal(1, node.Updates));

        sensors.DumpSensors(Folder);
        Assert.All(nodes, node => Assert.Equal(2, node.Updates));
        var lines = File.ReadAllLines(Path.Combine(Folder, "sensors-dump.txt"));
        Assert.Collection(lines.Skip(1),
            line => Assert.Equal("[Motherboard] Board", line),
            line => Assert.Equal("  [SuperIO] Outer", line),
            line => Assert.Equal("    [SuperIO] Inner", line),
            line =>
            {
                Assert.StartsWith("        Fan", line);
                Assert.Contains("CPU fan", line);
                Assert.EndsWith("1500.0", line);
            },
            line => Assert.Equal("  [SuperIO] Unused", line),
            line => Assert.Equal("[GpuNvidia] Card", line),
            line => Assert.EndsWith("?", line));
    }
}
