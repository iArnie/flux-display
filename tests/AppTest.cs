using System.Reflection;
using System.Windows.Forms;
using HidSharp;
using LibreHardwareMonitor.PawnIo;

// The app has one set of process-wide hardware and tray objects.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FluxDisplay;

// Redirect the linked Program.Main and Log into a fresh directory for each test.
internal static class AppContext
{
    public static string BaseDirectory { get; set; } = null!;
}

public abstract class AppTest : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("flux-test-");
    protected string Folder => _temp.FullName;
    protected string ConfigPath => AppConfig.PathFor(Folder);
    protected string LogPath => Path.Combine(Folder, "flux-display.log");

    protected AppTest()
    {
        AppContext.BaseDirectory = Folder;
        Log.Init(Folder);
        Computer.Devices = [];
        Computer.Opening = Computer.Closing = null;
        DeviceList.Local.Enumerate = null;
        PawnIo.Present = true;
        PawnIo.Checked = false;
        Application.OnRun = NotifyIcon.OpenSettings = null;
        MessageBox.Error = NotifyIcon.Warning = null;
        SettingsDialog.Edit = null;
        Autostart.RunTool = _ => (1, "");
    }

    protected static int RunApp() => (int)typeof(Program)
        .GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, null)!;

    protected static AppConfig Fields(string first, string second = "gpu_temp") => new()
    {
        Field1 = new() { Metric = first },
        Field2 = new() { Metric = second },
        PollIntervalSeconds = 60,
        EnableMemorySensors = true,
        EnableMotherboardSensors = true
    };

    public void Dispose() => _temp.Delete(recursive: true);
}
