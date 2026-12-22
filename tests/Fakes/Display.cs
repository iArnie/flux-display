namespace HidSharp;

public sealed class HidStream : IDisposable
{
    public Action<byte[]>? OnWrite { get; init; }
    public Action? OnClose { get; init; }
    public void Write(byte[] report) => OnWrite?.Invoke(report);
    public void Dispose() => OnClose?.Invoke();
}

public sealed class FakeDisplay(Func<HidStream> open)
{
    public bool TryOpen(out HidStream stream)
    {
        stream = open();
        return true;
    }
}

public sealed class DeviceList
{
    public static DeviceList Local { get; } = new();
    public Func<FakeDisplay[]>? Enumerate { get; set; }

    public IEnumerable<FakeDisplay> GetHidDevices(int vendor, int product) =>
        vendor == 0x2022 && product == 0x0522 ? Enumerate?.Invoke() ?? [] : [];
}
