using System.Drawing;
using System.Windows.Forms;

namespace FluxDisplay;

/// <summary>
/// flux-display: lightweight replacement for Antec iUnity's case-screen service.
/// Tray app: right-click icon for status / pause / config / exit.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var baseDir = AppContext.BaseDirectory;
        Log.Init(baseDir);
        Log.Write("flux-display starting.");

        var config = AppConfig.Load(baseDir);
        var display = new DisplayDriver();
        var sensors = new SensorService(config);

        var paused = false;
        sensors.Polled += (f1, f2) =>
        {
            if (!paused) display.Set(f1, f2);
        };

        try
        {
            display.Start();
            sensors.Start();
        }
        catch (Exception ex)
        {
            Log.Write($"Startup failure: {ex}");
            display.Dispose();
            sensors.Dispose();
            MessageBox.Show($"flux-display failed to start:\n{ex.Message}\n\nSee flux-display.log",
                "flux-display", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        ApplicationConfiguration.Initialize();
        using var tray = new TrayApp(config, baseDir,
            onPauseToggle: () =>
            {
                paused = !paused;
                if (paused) display.Set(null, null); // dark while paused
                Log.Write(paused ? "Paused." : "Resumed.");
                return paused;
            },
            onExit: () => Application.Exit(),
            onRestart: () => Application.Restart(),
            onShowSettings: () =>
            {
                using var dlg = new SettingsDialog(config);
                if (dlg.ShowDialog() != DialogResult.OK) return;
                var d = dlg.Result;
                config.Field1 = d.Field1; config.Field2 = d.Field2;
                config.PollIntervalSeconds = d.PollIntervalSeconds;
                config.GpuIndex = d.GpuIndex; config.GpuMatch = d.GpuMatch;
                config.EnableMotherboardSensors = d.EnableMotherboardSensors;
                config.EnableMemorySensors = d.EnableMemorySensors;
                config.Save(baseDir);
                Log.Write("Config saved via settings dialog.");
                if (MessageBox.Show("Settings saved. Restart now to apply?", "flux-display",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    Application.Restart();
            },
            onDumpSensors: async () =>
            {
                try { await Task.Run(() => sensors.DumpSensors(baseDir)); }
                catch (Exception ex)
                {
                    Log.Write($"Sensor dump failed: {ex}");
                    MessageBox.Show($"Could not write the sensor dump.\n{ex.Message}", "flux-display",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            },
            getStatus: () =>
            {
                var (f1, f2) = sensors.Current;
                return $"{config.Field1.Metric}: {Fmt(f1)}   |   {config.Field2.Metric}: {Fmt(f2)}   |   display: {(display.Connected ? "ok" : "searching...")}";
            });
        Log.Write("Tray icon active.");
        try { Application.Run(); }
        finally
        {
            display.Dispose();
            sensors.Dispose();
        }
        Log.Write("flux-display stopped.");
        return 0;
    }

    private static string Fmt(double? v) => v.HasValue ? v.Value.ToString("0.0") : "--.-";
}

internal sealed class TrayApp : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon? _appIcon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _statusItem;

    public TrayApp(AppConfig config, string baseDir,
        Func<bool> onPauseToggle, Action onExit, Func<string> getStatus, Action onDumpSensors,
        Action onRestart, Action onShowSettings)
    {
        _statusItem = new ToolStripMenuItem("status") { Enabled = false };
        _pauseItem = new ToolStripMenuItem("Pause");
        _pauseItem.Click += (_, _) =>
        {
            var paused = onPauseToggle();
            _pauseItem.Text = paused ? "Resume" : "Pause";
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Restart", null, (_, _) => onRestart());
        menu.Items.Add("Dump sensors", null, (_, _) => onDumpSensors());
        menu.Items.Add("Open config", null, (_, _) =>
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{AppConfig.PathFor(baseDir)}\""));
        menu.Items.Add("View log", null, (_, _) =>
            System.Diagnostics.Process.Start("notepad.exe", $"\"{Path.Combine(baseDir, "flux-display.log")}\""));
        menu.Items.Add("Settings…", null, (_, _) => onShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => onExit());
        menu.Opening += (_, _) => { try { _statusItem.Text = getStatus(); } catch { } };

        _appIcon = Environment.ProcessPath is { } processPath
            ? Icon.ExtractAssociatedIcon(processPath)
            : null;

        _icon = new NotifyIcon
        {
            Text = "flux-display",
            Icon = _appIcon ?? SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu
        };
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _appIcon?.Dispose();
    }
}
