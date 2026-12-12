using System.Windows.Forms;
using LibreHardwareMonitor.PawnIo;

namespace FluxDisplay;

public sealed class PawnIoTests : AppTest
{
    private static Device Memory(string id, float? load) =>
        new(HardwareType.Memory, id, new Reading(SensorType.Load, "Memory", load));

    [Theory]
    [InlineData(false, 73f, 73d)]
    [InlineData(true, 73f, 73d)]
    [InlineData(true, 0f, 0d)]
    [InlineData(true, null, null)]
    public void PhysicalRamIsIndependentOfEnumerationOrder(bool virtualFirst, float? load, double? expected)
    {
        var ram = Memory("ram", load);
        var commit = Memory("vram", 41);
        Computer.Devices = virtualFirst ? [commit, ram] : [ram, commit];
        using var service = new SensorService(Fields("ram_load"));
        service.Start();
        Assert.Equal(expected, service.Current.f1);
    }

    [Theory]
    [InlineData("vram")]
    [InlineData("memory/dimm/0")]
    [InlineData("no memory")]
    [InlineData("unrelated sensor")]
    public void MissingPhysicalLoadStaysBlank(string scenario)
    {
        Computer.Devices = scenario switch
        {
            "no memory" => [],
            "unrelated sensor" => [new Device(HardwareType.Memory, "ram", new Reading(SensorType.Clock, "Memory", 61))],
            _ => [Memory(scenario, 41)]
        };
        using var service = new SensorService(Fields("ram_load"));
        service.Start();
        Assert.Null(service.Current.f1);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DetectionPrecedesOpenAndTheHintReachesTheCorrectSurface(bool installed, bool fail)
    {
        PawnIo.Present = installed;
        bool checkedFirst = false;
        Computer.Opening = () => checkedFirst = PawnIo.Checked &&
            (installed || File.ReadAllText(LogPath).Contains("PawnIO was not detected"));
        var cpu = new Device(HardwareType.Cpu, "CPU");
        if (fail) cpu.OnUpdate = () => throw new IOException("prime failure");
        Computer.Devices = [cpu];

        Assert.Equal(fail ? 1 : 0, RunApp());
        Assert.True(checkedFirst);
        Assert.Equal(!installed && !fail, NotifyIcon.Warning?.Contains("pawnio.eu") == true);
        Assert.Equal(!installed && fail, MessageBox.Error?.Contains("pawnio.eu") == true);
        Assert.Equal(fail, MessageBox.Error?.Contains("prime failure") == true);
    }
}
