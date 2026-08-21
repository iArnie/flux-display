using HidSharp;

namespace FluxDisplay;

/// <summary>
/// Drives the Antec Flux Pro case display (VID 0x2022 / PID 0x0522).
/// Protocol fully documented in ../PROTOCOL.md:
///   13-byte report: [0]=0x00 reportID, [1..2]=55 AA sync, [3..4]=01 01 (strictly validated),
///   [5]=0x06 (ignored by firmware), [6..8]=field1 digits, [9..11]=field2 digits,
///   [12]=checksum. 0xEE digit triplet = blank field. Panel blanks after ~1-2 s
///   without a packet -> we re-send at 1 Hz regardless of sensor poll rate.
/// </summary>
public sealed class DisplayDriver : IDisposable
{
    private const int VID = 0x2022;
    private const int PID = 0x0522;

    private HidStream? _stream;
    private readonly object _packetLock = new();
    private byte[] _current = BuildReport(null, null);
    private readonly CancellationTokenSource _cts = new();
    private Task? _sender;
    private DateTime _lastOpenAttempt = DateTime.MinValue;

    public bool Connected => _stream != null;

    public void Start()
    {
        TryOpen();
        _sender = Task.Run(SenderLoop);
    }

    private void TryOpen()
    {
        if ((DateTime.UtcNow - _lastOpenAttempt).TotalSeconds < 5) return; // backoff
        _lastOpenAttempt = DateTime.UtcNow;
        try
        {
            var device = DeviceList.Local.GetHidDevices(VID, PID).FirstOrDefault();
            if (device == null)
            {
                if (_stream != null) Log.Write("Display device lost.");
                _stream = null;
                return;
            }
            if (device.TryOpen(out var s))
            {
                _stream = s;
                Log.Write("Display opened.");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Display open failed: {ex.Message}");
            _stream = null;
        }
    }

    /// <summary>Set the values to display (null = blank field). Values are clamped to 0.0-99.9.</summary>
    public void Set(double? field1, double? field2)
    {
        lock (_packetLock) _current = BuildReport(field1, field2);
    }

    private async Task SenderLoop()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(_cts.Token))
        {
            if (_stream == null) { TryOpen(); continue; }
            byte[] snap;
            lock (_packetLock) snap = _current;
            try
            {
                _stream.Write(snap);
            }
            catch (Exception ex)
            {
                Log.Write($"Display write failed: {ex.Message}");
                try { _stream.Dispose(); } catch { }
                _stream = null; // reopen on next tick
            }
        }
    }

    internal static byte[] BuildReport(double? field1, double? field2)
    {
        var r = new byte[13];
        r[0] = 0x00; r[1] = 0x55; r[2] = 0xAA; r[3] = 0x01; r[4] = 0x01; r[5] = 0x06;
        WriteField(r, 6, field1);
        WriteField(r, 9, field2);
        int sum = 0;
        for (int i = 1; i <= 11; i++) sum += r[i];
        r[12] = (byte)(sum % 256);
        return r;
    }

    private static void WriteField(byte[] r, int offset, double? value)
    {
        if (value == null)
        {
            r[offset] = r[offset + 1] = r[offset + 2] = 0xEE;
            return;
        }
        // Clamp into the panel's 0.0-99.9 envelope (firmware renders out-of-range
        // digit nibbles as '9'; iUnity itself corrupts >=100.0 into "10.0" - we don't).
        var v = Math.Clamp(value.Value, 0.0, 99.9);
        int scaled = (int)Math.Round(v * 10.0, MidpointRounding.AwayFromZero); // 0..999
        r[offset] = (byte)(scaled / 100);
        r[offset + 1] = (byte)(scaled / 10 % 10);
        r[offset + 2] = (byte)(scaled % 10);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _sender?.Wait(TimeSpan.FromSeconds(2)); } catch { }
        // leave the panel blank rather than frozen on a stale number
        try { _stream?.Write(BuildReport(null, null)); } catch { }
        try { _stream?.Dispose(); } catch { }
    }
}
