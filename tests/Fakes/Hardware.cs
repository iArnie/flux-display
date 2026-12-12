// These types are compiled only in the test project. No native APIs are loaded.
namespace LibreHardwareMonitor.Hardware;

public enum HardwareType { Cpu, GpuNvidia, GpuAmd, GpuIntel, Memory, Motherboard, SuperIO }
public enum SensorType { Temperature, Load, Clock, Power, Fan }
public sealed record Identifier(string Path);

public interface ISensor
{
    string Name { get; }
    float? Value { get; }
    SensorType SensorType { get; }
}

public sealed record Reading(SensorType SensorType, string Name, float? Value) : ISensor;

public interface IHardware
{
    string Name { get; }
    Identifier Identifier { get; }
    HardwareType HardwareType { get; }
    ISensor[] Sensors { get; }
    IHardware[] SubHardware { get; }
    void Update();
}

public sealed class Device(HardwareType type, string name, params ISensor[] sensors) : IHardware
{
    public string Name => name;
    public HardwareType HardwareType => type;
    public Identifier Identifier { get; init; } = new(name);
    public ISensor[] Sensors => sensors;
    public IHardware[] SubHardware { get; init; } = [];
    public Action? OnUpdate { get; set; }
    public int Updates { get; private set; }

    public void Update()
    {
        Updates++;
        OnUpdate?.Invoke();
    }
}

public sealed class Computer
{
    public bool IsCpuEnabled, IsGpuEnabled, IsMotherboardEnabled, IsMemoryEnabled, IsStorageEnabled,
        IsNetworkEnabled, IsControllerEnabled, IsBatteryEnabled, IsPsuEnabled;

    public static IHardware[] Devices = [];
    public static Action? Opening, Closing;
    public IHardware[] Hardware { get; } = Devices;
    public void Open() => Opening?.Invoke();
    public void Close() => Closing?.Invoke();
}
