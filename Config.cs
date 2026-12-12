using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluxDisplay;

/// <summary>User configuration (flux-display.json next to the exe).</summary>
public sealed class FieldConfig
{
    /// <summary>Metric id. See AppConfig.Validate for supported values.</summary>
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
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path),
                new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, PropertyNameCaseInsensitive = true })
                ?? throw new InvalidDataException("Expected a configuration object.");
            cfg.Validate();
            return cfg;
        }
        catch (FileNotFoundException)
        {
            var fresh = new AppConfig();
            try { fresh.Write(baseDir, overwrite: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Write($"Cannot create '{path}'. Using in-memory defaults. {ex.Message}");
            }
            return fresh;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Log.Write($"Cannot load '{path}'. File preserved. Using in-memory defaults. {ex.Message}");
            return new AppConfig();
        }
    }

    private void Validate()
    {
        ValidateField(Field1, nameof(Field1));
        ValidateField(Field2, nameof(Field2));
        if (GpuIndex < 0) throw new InvalidDataException("GpuIndex cannot be negative.");
        if (!double.IsFinite(PollIntervalSeconds) || PollIntervalSeconds is < 0.5 or > 60)
            throw new InvalidDataException("PollIntervalSeconds must be between 0.5 and 60.");

        static void ValidateField(FieldConfig? field, string name)
        {
            if (field is null) throw new InvalidDataException($"{name} cannot be null.");
            if (field.Metric is not ("cpu_temp" or "gpu_temp" or "gpu_hotspot" or "cpu_load" or "gpu_load" or
                "cpu_clock" or "gpu_clock" or "gpu_power" or "ram_load" or "fan_rpm"))
                throw new InvalidDataException($"Unknown metric in {name}.");
            if (field.Scale is double scale && !double.IsFinite(scale))
                throw new InvalidDataException($"{name} scale must be finite.");
        }
    }

    public void Save(string baseDir) => Write(baseDir, overwrite: true);

    private void Write(string baseDir, bool overwrite)
    {
        Validate();
        var path = PathFor(baseDir);
        var temp = Path.Combine(baseDir, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, ToJsonTemplate());
            File.Move(temp, path, overwrite);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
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
          "Field1": { "Metric": {{{JsonSerializer.Serialize(Field1.Metric)}}}, "Enabled": {{{JsonBool(Field1.Enabled)}}}{{{ScaleLine(Field1)}}} },
          "Field2": { "Metric": {{{JsonSerializer.Serialize(Field2.Metric)}}}, "Enabled": {{{JsonBool(Field2.Enabled)}}}{{{ScaleLine(Field2)}}} },

          // Seconds between sensor polls (0.5-60). Display refresh is always 1 Hz (panel watchdog).
          "PollIntervalSeconds": {{{JsonSerializer.Serialize(PollIntervalSeconds)}}},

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
        f.Scale.HasValue ? $", \"Scale\": {JsonSerializer.Serialize(f.Scale.Value)}" : "";

    private string GpuMatchLine() =>
        string.IsNullOrWhiteSpace(GpuMatch) ? "// \"GpuMatch\": \"RTX\"," : $"\"GpuMatch\": {JsonSerializer.Serialize(GpuMatch)},";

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
