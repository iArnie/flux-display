using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluxDisplay;

/// <summary>User configuration (flux-display.json next to the exe).</summary>
public sealed class FieldConfig
{
    /// <summary>Metric id: cpu_temp, gpu_temp, cpu_load, gpu_load, cpu_clock, gpu_clock, gpu_power, ram_load, fan_rpm</summary>
    public string Metric { get; set; } = "cpu_temp";
    /// <summary>Multiplier applied to the raw sensor value before display (e.g. 0.01 for fan RPM -> hundreds).</summary>
    public double? Scale { get; set; }   // null = metric default
    /// <summary>false = send 0xEE blanks for this field.</summary>
    public bool Enabled { get; set; } = true;
}

public sealed class AppConfig
{
    public FieldConfig Field1 { get; set; } = new() { Metric = "cpu_temp" };
    public FieldConfig Field2 { get; set; } = new() { Metric = "gpu_temp" };

    /// <summary>Sensor poll interval (seconds). Display refresh is always 1 Hz (panel watchdog).</summary>
    public double PollIntervalSeconds { get; set; } = 2.0;

    /// <summary>Which GPU to read when several exist (0 = first after discrete-first ordering).</summary>
    public int GpuIndex { get; set; } = 0;

    /// <summary>Optional: pick the GPU whose name contains this substring (e.g. "RTX", "5070"). Overrides GpuIndex.</summary>
    public string? GpuMatch { get; set; }

    /// <summary>Enable motherboard/SuperIO group (required for fan_rpm; adds EC/SMBus kernel polling cost).</summary>
    public bool EnableMotherboardSensors { get; set; } = false;

    /// <summary>Enable memory group (required for ram_load).</summary>
    public bool EnableMemorySensors { get; set; } = false;

    public static string PathFor(string baseDir) => Path.Combine(baseDir, "flux-display.json");

    public static AppConfig Load(string baseDir)
    {
        var path = PathFor(baseDir);
        try
        {
            if (File.Exists(path))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path),
                    new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, PropertyNameCaseInsensitive = true });
                if (cfg != null) return cfg;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Config load failed ({ex.Message}); using defaults.");
        }
        var fresh = new AppConfig();
        fresh.Save(baseDir);
        return fresh;
    }

    public void Save(string baseDir)
    {
        var path = PathFor(baseDir);
        File.WriteAllText(path, ToJsonTemplate());
    }

    /// <summary>Shallow clone (for edit-then-commit flows like the settings dialog).</summary>
    public AppConfig Clone() => new()
    {
        Field1 = new FieldConfig { Metric = Field1.Metric, Enabled = Field1.Enabled, Scale = Field1.Scale },
        Field2 = new FieldConfig { Metric = Field2.Metric, Enabled = Field2.Enabled, Scale = Field2.Scale },
        PollIntervalSeconds = PollIntervalSeconds,
        GpuIndex = GpuIndex,
        GpuMatch = GpuMatch,
        EnableMotherboardSensors = EnableMotherboardSensors,
        EnableMemorySensors = EnableMemorySensors,
    };

    /// <summary>Config serialized as JSON-with-comments: full documentation inline, parser skips it.</summary>
    public string ToJsonTemplate() =>
        Header + $$$"""
          "Field1": { "Metric": "{{{Field1.Metric}}}", "Enabled": {{{JsonBool(Field1.Enabled)}}}{{{ScaleLine(Field1)}}} },
          "Field2": { "Metric": "{{{Field2.Metric}}}", "Enabled": {{{JsonBool(Field2.Enabled)}}}{{{ScaleLine(Field2)}}} },

          // Seconds between sensor polls (0.5-60). Display refresh is always 1 Hz (panel watchdog).
          "PollIntervalSeconds": {{{PollIntervalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}}},

          // GPU selection: by default the first GPU exposing a "GPU Core" temp sensor wins
          // (discrete cards do; integrated GPUs usually don't).
          // "GpuMatch" pins a GPU by name substring, e.g. "RTX" or "5070" (overrides GpuIndex).
          "GpuIndex": {{{GpuIndex}}},
          {{{GpuMatchLine()}}}

          "EnableMotherboardSensors": {{{JsonBool(EnableMotherboardSensors)}}},
          "EnableMemorySensors": {{{JsonBool(EnableMemorySensors)}}}
        }
        """;

    private static string JsonBool(bool b) => b ? "true" : "false";

    private static string ScaleLine(FieldConfig f) =>
        f.Scale.HasValue ? $", \"Scale\": {f.Scale.Value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)}" : "";

    private string GpuMatchLine() =>
        string.IsNullOrWhiteSpace(GpuMatch) ? "// \"GpuMatch\": \"RTX\"," : $"\"GpuMatch\": \"{GpuMatch}\",";

    private const string Header = """
{
  // flux-display configuration
  //
  // Available metrics for Field1/Field2 "Metric" (panel shows two XX.X fields, 0.0-99.9):
  //
  //   "cpu_temp"     CPU temp (Tctl/Tdie or Package)        deg C
  //   "gpu_temp"     GPU edge temp                          deg C  (whole degrees on NVIDIA - NVAPI limit)
  //   "gpu_hotspot"  GPU hot spot temp                      deg C  (decimal resolution, reads hotter)
  //   "cpu_load"     CPU total load                         %
  //   "gpu_load"     GPU core load                          %
  //   "cpu_clock"    CPU core clock                         GHz    (default scale 0.001 from MHz)
  //   "gpu_clock"    GPU core clock                         GHz    (default scale 0.001)
  //   "gpu_power"    GPU package power                      x10 W  (default scale 0.1: 20.0 = 200 W)
  //   "ram_load"     memory load                            %      (needs EnableMemorySensors: true)
  //   "fan_rpm"      first fan speed                        x100   (default scale 0.01: 12.0 = 1200 RPM;
  //                                                                   needs EnableMotherboardSensors: true -
  //                                                                   adds EC/SMBus kernel polling cost)
  //
  // Per-field options:
  //   "Enabled": false  -> blank that field (0xEE on the glass)
  //   "Scale": <number> -> override the metric's default multiplier above

""";
}

/// <summary>Minimal file logger.</summary>
public static class Log
{
    private static string? _path;
    private static readonly object _lock = new();

    public static void Init(string baseDir) => _path = Path.Combine(baseDir, "flux-display.log");

    public static void Write(string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {msg}";
        try { Console.WriteLine(line); } catch { }
        if (_path == null) return;
        lock (_lock)
        {
            try { File.AppendAllText(_path, line + Environment.NewLine); } catch { }
        }
    }
}
