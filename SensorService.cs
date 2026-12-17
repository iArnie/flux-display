using LibreHardwareMonitor.Hardware;

namespace FluxDisplay;

/// <summary>
/// Sensor acquisition via LibreHardwareMonitor with the PawnIO kernel backend.
/// Only the hardware groups requested in config
/// are enabled; poll interval is config-driven and independent of the 1 Hz display refresh.
/// </summary>
public sealed class SensorService : IDisposable
{
    // LHM 0.9.6 exposes virtual memory (/vram) first. Both load sensors are named "Memory".
    private static readonly Identifier PhysicalMemoryId = new("ram");
    private readonly Computer _computer;
    private readonly HashSet<string> _missingMetrics = new(StringComparer.Ordinal);
    private readonly AppConfig _config;
    private readonly CancellationTokenSource _cts = new();
    private Task? _poller;
    private readonly object _hardwareLock = new();

    private readonly object _valuesLock = new();
    private double? _field1;
    private double? _field2;
    private long _sampleTime;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _clock;

    public (double? f1, double? f2) Current
    {
        get
        {
            lock (_valuesLock)
            {
                if (_clock.GetElapsedTime(_sampleTime) >= _interval * 3)
                    return (null, null);

                return (_field1, _field2);
            }
        }
    }

    public SensorService(AppConfig config, TimeProvider? clock = null)
    {
        _config = config;
        _clock = clock ?? TimeProvider.System;
        _interval = TimeSpan.FromSeconds(Math.Clamp(config.PollIntervalSeconds, 0.5, 60));
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMotherboardEnabled = config.EnableMotherboardSensors,
            IsMemoryEnabled = config.EnableMemorySensors,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsControllerEnabled = false,
            IsBatteryEnabled = false,
            IsPsuEnabled = false
        };
    }

    public void Start()
    {
        _computer.Open();
        Log.Write($"Sensor service started (groups: cpu, gpu" +
                  $"{(_config.EnableMotherboardSensors ? ", motherboard" : "")}" +
                  $"{(_config.EnableMemorySensors ? ", memory" : "")}).");
        Poll(); // prime
        LogSelection();
        _poller = Task.Run(RunPoller);
    }

    private async Task RunPoller()
    {
        try { await PollLoop(); }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { }
        catch (Exception ex) { Log.Write($"Sensor poller stopped: {ex}"); }
        finally { CloseComputer(); }
    }

    /// <summary>Confess which sensors we picked (and what we skipped) - for mis-selection debugging.</summary>
    private void LogSelection()
    {
        foreach (var hw in _computer.Hardware)
        {
            var temps = hw.Sensors.Where(s => s.SensorType == SensorType.Temperature)
                                  .Select(s => $"{s.Name}={s.Value?.ToString("0.0") ?? "?"}");
            Log.Write($"HW {hw.HardwareType} '{hw.Name}' temps: {string.Join(", ", temps)}");
        }
        Log.Write($"Selected field1={Describe(_config.Field1)} field2={Describe(_config.Field2)}");
    }

    private string Describe(FieldConfig f)
    {
        var raw = ReadMetric(f.Metric);
        return $"{f.Metric}(raw={raw?.ToString("0.0") ?? "NONE"})";
    }

    /// <summary>Write the full hardware/sensor tree to sensors-dump.txt (tray menu).</summary>
    public void DumpSensors(string baseDir)
    {
        lock (_hardwareLock)
        {
            if (!_cts.IsCancellationRequested) WriteSensorDump(baseDir);
        }
    }

    private void WriteSensorDump(string baseDir)
    {
        var path = Path.Combine(baseDir, "sensors-dump.txt");
        using var w = new StreamWriter(path, append: false);
        w.WriteLine($"flux-display sensor dump {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        foreach (var hw in _computer.Hardware)
        {
            hw.Update();
            w.WriteLine($"[{hw.HardwareType}] {hw.Name}");
            foreach (var s in hw.Sensors)
                w.WriteLine($"    {s.SensorType,-14} {s.Name,-40} {s.Value?.ToString("0.0") ?? "?"}");
            foreach (var sub in hw.SubHardware)
            {
                sub.Update();
                w.WriteLine($"  [{sub.HardwareType}] {sub.Name}");
                foreach (var s in sub.Sensors)
                    w.WriteLine($"    {s.SensorType,-14} {s.Name,-40} {s.Value?.ToString("0.0") ?? "?"}");
            }
        }
        Log.Write($"Sensor dump written: {path}");
    }

    private async Task PollLoop()
    {
        long? lastError = null;
        using var timer = new PeriodicTimer(_interval, _clock);
        while (await timer.WaitForNextTickAsync(_cts.Token))
        {
            try
            {
                Poll();
                if (lastError.HasValue) Log.Write("Sensor polling recovered.");
                lastError = null;
            }
            catch (Exception ex)
            {
                if (!lastError.HasValue || _clock.GetElapsedTime(lastError.Value) >= TimeSpan.FromMinutes(1))
                {
                    Log.Write($"Poll failed: {ex}");
                    lastError = _clock.GetTimestamp();
                }
            }
        }
    }

    private void Poll()
    {
        lock (_hardwareLock)
        {
            if (!_cts.IsCancellationRequested) PollHardware();
        }
    }

    private void PollHardware()
    {
        foreach (var hw in _computer.Hardware)
        {
            foreach (var device in HardwareTree(hw)) device.Update();
        }
        var f1 = Resolve(_config.Field1);
        var f2 = Resolve(_config.Field2);
        lock (_valuesLock)
        {
            _field1 = f1;
            _field2 = f2;
            _sampleTime = _clock.GetTimestamp();
        }
    }

    private double? Resolve(FieldConfig field)
    {
        if (!field.Enabled) return null;
        var raw = ReadMetric(field.Metric);
        if (raw == null) return null;
        var scale = field.Scale ?? DefaultScale(field.Metric);
        return raw.Value * scale;
    }

    /// <summary>Default multipliers bringing each metric into the panel's 0.0-99.9 envelope.</summary>
    private static double DefaultScale(string metric) => metric switch
    {
        "cpu_clock" => 0.001,   // MHz -> GHz
        "gpu_clock" => 0.001,   // MHz -> GHz
        "gpu_power" => 0.1,     // W   -> x10 W
        "fan_rpm"   => 0.01,    // RPM -> x100 RPM
        _ => 1.0
    };

    private double? ReadMetric(string metric)
    {
        ISensor? sensor = metric switch
        {
            "cpu_temp"  => FindSensor(HardwareType.Cpu, SensorType.Temperature, s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                           ?? FindSensor(HardwareType.Cpu, SensorType.Temperature, null),
            "gpu_temp"    => FindGpuTemperature("GPU Core"),
            "gpu_hotspot" => FindGpuTemperature("GPU Hot Spot"),
            "cpu_load"  => FindSensor(HardwareType.Cpu, SensorType.Load, s => s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase))
                           ?? FindSensor(HardwareType.Cpu, SensorType.Load, null),
            "gpu_load"  => FindGpuSensor(SensorType.Load, s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                           ?? FindGpuSensor(SensorType.Load, null),
            "cpu_clock" => FindSensor(HardwareType.Cpu, SensorType.Clock, s => s.Name.Contains("#1", StringComparison.OrdinalIgnoreCase))
                           ?? FindSensor(HardwareType.Cpu, SensorType.Clock, null),
            "gpu_clock" => FindGpuSensor(SensorType.Clock, s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                           ?? FindGpuSensor(SensorType.Clock, null),
            "gpu_power" => FindGpuSensor(SensorType.Power, s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                           ?? FindGpuSensor(SensorType.Power, null),
            "ram_load"  => _computer.Hardware
                .FirstOrDefault(h => h.HardwareType == HardwareType.Memory && h.Identifier == PhysicalMemoryId)
                ?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load),
            "fan_rpm"   => _computer.Hardware
                .Where(h => h.HardwareType is HardwareType.Motherboard or HardwareType.SuperIO)
                .SelectMany(HardwareTree)
                .SelectMany(h => h.Sensors)
                .FirstOrDefault(s => s.SensorType == SensorType.Fan),
            _ => null
        };
        if (sensor == null)
        {
            if (_missingMetrics.Add(metric))
                Log.Write($"Metric '{metric}': no matching sensor found (check config / enable groups).");
            return null;
        }

        _missingMetrics.Remove(metric);
        if (sensor.Value is not float value || !float.IsFinite(value)) return null;

        // Without PawnIO, LibreHardwareMonitor can report 0 °C for an unreadable Ryzen sensor.
        if (metric == "cpu_temp" && value == 0 && !LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled)
            return null;

        return value;
    }

    private static IEnumerable<IHardware> HardwareTree(IHardware root)
    {
        yield return root;
        foreach (var child in root.SubHardware)
            foreach (var device in HardwareTree(child))
                yield return device;
    }

    private ISensor? FindSensor(HardwareType type, SensorType st, Func<ISensor, bool>? prefer)
    {
        var hw = _computer.Hardware.FirstOrDefault(h => h.HardwareType == type);
        if (hw == null) return null;
        var sensors = hw.Sensors.Where(s => s.SensorType == st).ToList();
        return (prefer != null ? sensors.FirstOrDefault(prefer) : null) ?? sensors.FirstOrDefault();
    }

    private List<IHardware> OrderedGpus()
    {
        var gpus = _computer.Hardware
            .Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            .ToList();

        // Explicit override: GpuMatch = substring of the desired GPU's name (e.g. "RTX", "5070").
        if (!string.IsNullOrWhiteSpace(_config.GpuMatch))
        {
            var m = gpus.FirstOrDefault(h => h.Name.Contains(_config.GpuMatch, StringComparison.OrdinalIgnoreCase));
            if (m != null) return new List<IHardware> { m };
            // A named GPU is an explicit choice. Never substitute a different adapter.
            return new List<IHardware>();
        }

        // Heuristic: real discrete GPUs expose a "GPU Core" temperature; integrated GPUs
        // (both Intel AND AMD, e.g. 'AMD Radeon(TM) Graphics' on Ryzen) typically don't.
        return gpus
            .OrderBy(h => h.Sensors.Any(s => s.SensorType == SensorType.Temperature
                                          && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)) ? 0 : 1)
            .ThenBy(h => h.HardwareType == HardwareType.GpuIntel ? 1 : 0)
            .ToList();
    }

    private IHardware? SelectedGpu()
    {
        var gpus = OrderedGpus();
        if (gpus.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(_config.GpuMatch)) return gpus[0];
        return gpus.ElementAtOrDefault(_config.GpuIndex);
    }

    // A temperature from another part of the board can look entirely plausible.
    private ISensor? FindGpuTemperature(string name) =>
        SelectedGpu()?.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature &&
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    private ISensor? FindGpuSensor(SensorType st, Func<ISensor, bool>? prefer)
    {
        var hw = SelectedGpu();
        if (hw == null) return null;
        var sensors = hw.Sensors.Where(s => s.SensorType == st).ToList();
        return (prefer != null ? sensors.FirstOrDefault(prefer) : null) ?? sensors.FirstOrDefault();
    }

    private void CloseComputer()
    {
        lock (_hardwareLock)
        {
            try { _computer.Close(); }
            catch (Exception ex) { Log.Write($"Sensor close failed: {ex}"); }
        }
    }

    public void Dispose()
    {
        _ = _cts.CancelAsync();
        if (_poller == null)
            CloseComputer(); // Startup failed before the worker took ownership.
        else if (!_poller.Wait(TimeSpan.FromSeconds(2)))
            Log.Write("Sensor I/O still running. The poller will close the computer when it returns.");
    }
}
