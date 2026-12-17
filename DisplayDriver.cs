using HidSharp;

namespace FluxDisplay;

/// <summary>
/// Drives the Antec Flux Pro case display (VID 0x2022 / PID 0x0522).
/// Protocol fully documented in ../PROTOCOL.md:
///   13-byte report: [0]=0x00 reportID, [1..2]=55 AA sync, [3..4]=01 01 (strictly validated),
///   [5]=0x06 (ignored by firmware), [6..8]=field1 digits, [9..11]=field2 digits,
///   [12]=checksum. 0xEE digit triplet = blank field. Panel blanks after ~1-2 s
///   without a packet, so we refresh twice a second regardless of sensor poll rate.
/// </summary>
public sealed class DisplayDriver(Func<(double? f1, double? f2)> readFields, TimeProvider? clock = null)
    : IDisposable
{
    private const int VID = 0x2022;
    private const int PID = 0x0522;

    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(500);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private HidStream? _stream;
    private readonly CancellationTokenSource _cts = new();
    private Thread? _sender;
    private long? _lastOpenAttempt;
    private long? _lastReport;
    private long? _lastWarning;

    public bool Connected => !_cts.IsCancellationRequested && Volatile.Read(ref _stream) != null;

    public void Start()
    {
        // A busy thread pool must not hold up the panel watchdog.
        _sender = new Thread(RunSender) { IsBackground = true, Name = "Flux display" };
        _sender.Start();
    }

    private void RunSender()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (_stream == null) TryOpen();
                if (_cts.IsCancellationRequested) break;

                var tick = _clock.GetTimestamp();
                if (_stream != null) SendReport(_stream);

                // Include write time in the period. Never replay missed ticks.
                var remaining = RefreshInterval - _clock.GetElapsedTime(tick);
                if (remaining > TimeSpan.Zero &&
                    _cts.Token.WaitHandle.WaitOne((int)Math.Ceiling(remaining.TotalMilliseconds))) break;
            }
        }
        catch (Exception ex) { Log.Write($"Display sender stopped: {ex}"); }
        finally
        {
            // Only this worker writes to or closes the stream, even after a slow write.
            var stream = _stream;
            Volatile.Write(ref _stream, null);
            try { stream?.Write(BuildReport(null, null)); }
            catch (Exception ex) { Log.Write($"Final display blank failed: {ex.Message}"); }
            try { stream?.Dispose(); }
            catch (Exception ex) { Log.Write($"Display close failed: {ex.Message}"); }
        }
    }

    private void TryOpen()
    {
        var start = _clock.GetTimestamp();
        if (_lastOpenAttempt is long last && _clock.GetElapsedTime(last, start).TotalSeconds < 5) return;
        _lastOpenAttempt = start;
        try
        {
            var device = DeviceList.Local.GetHidDevices(VID, PID).FirstOrDefault();
            if (device == null) return;
            if (device.TryOpen(out var s))
            {
                if (_cts.IsCancellationRequested)
                {
                    s.Dispose();
                    return;
                }
                _lastReport = null; // Time offline is not a missed refresh.
                Volatile.Write(ref _stream, s);
                Log.Write($"Display opened. Discovery and open took {_clock.GetElapsedTime(start).TotalMilliseconds:F0} ms.");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Display open failed: {ex.Message}");
            Volatile.Write(ref _stream, null);
        }
    }

    private void SendReport(HidStream stream)
    {
        // Recheck age at send time, even if the poller is stuck or we just reconnected.
        var (f1, f2) = readFields();
        var report = BuildReport(f1, f2);
        var start = _clock.GetTimestamp();
        try
        {
            stream.Write(report);
        }
        catch (Exception ex)
        {
            Log.Write($"Display write failed: {ex.Message} (after {_clock.GetElapsedTime(start).TotalMilliseconds:F0} ms)");
            try { stream.Dispose(); } catch { }
            Volatile.Write(ref _stream, null);
            return;
        }

        var end = _clock.GetTimestamp();
        var write = _clock.GetElapsedTime(start, end);
        var gap = _lastReport is long previous ? _clock.GetElapsedTime(previous, end) : (TimeSpan?)null;
        _lastReport = end;
        if (write < RefreshInterval && (gap == null || gap < RefreshInterval * 2)) return;

        // Limit disk writes during a prolonged slowdown.
        if (_lastWarning is long warned && _clock.GetElapsedTime(warned, end).TotalSeconds < 30) return;
        _lastWarning = end;
        var interval = gap is TimeSpan elapsed ? $"{elapsed.TotalMilliseconds:F0} ms" : "first report";
        Log.Write($"Display report delayed. Gap: {interval}, HID write: {write.TotalMilliseconds:F0} ms.");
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
        _cts.Cancel(); // Wake the sender. It still owns all HID I/O.
        if (_sender?.Join(TimeSpan.FromSeconds(2)) == false)
            Log.Write("Display I/O still running. The sender will close the stream when it returns.");
    }
}
