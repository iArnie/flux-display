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
        var sensors = new SensorService(config);
        var paused = false;
        var display = new DisplayDriver(() => Volatile.Read(ref paused) ? (null, null) : sensors.Current);

        string? startupWarning = null;
        try
        {
            // Warn before the first poll. GPU and other user-mode sensors may still work.
            if (!LibreHardwareMonitor.PawnIo.PawnIo.IsInstalled)
            {
                startupWarning = "PawnIO was not detected. Some sensors may be unavailable. " +
                                 "Install PawnIO from https://pawnio.eu/ and restart flux-display.";
                Log.Write(startupWarning);
            }

            display.Start();
            sensors.Start();
        }
        catch (Exception ex)
        {
            Log.Write($"Startup failure: {ex}");
            display.Dispose();
            sensors.Dispose();
            var hint = startupWarning is null ? "" : $"\n\n{startupWarning}";
            MessageBox.Show($"flux-display failed to start:\n{ex.Message}{hint}\n\nSee flux-display.log",
                "flux-display", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        ApplicationConfiguration.Initialize();
        // The sensor service and tray status keep their original snapshot until restart.
        var savedConfig = config;
        using var tray = new TrayApp(config, baseDir,
            onPauseToggle: () =>
            {
                Volatile.Write(ref paused, !paused);
                Log.Write(paused ? "Paused." : "Resumed.");
                return paused;
            },
            onExit: () => Application.Exit(),
            onRestart: () => Application.Restart(),
            onShowSettings: () =>
            {
                using var dlg = new SettingsDialog(savedConfig);
                if (dlg.ShowDialog() != DialogResult.OK) return;
                try
                {
                    dlg.Result.Save(baseDir);
                    savedConfig = dlg.Result;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Log.Write($"Settings save failed: {ex}");
                    MessageBox.Show($"Could not save settings.\n{ex.Message}", "flux-display",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                Log.Write("Config saved. Display and polling changes pending restart.");
                if (MessageBox.Show("Settings saved. Display and polling changes take effect on the next launch. " +
                        "Restart now?", "flux-display", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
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
        var autostartWarning = Autostart.FindProblem();
        if (autostartWarning != null) Log.Write(autostartWarning);
        // Windows shows one balloon at a time. Without PawnIO readings are missing, so that comes first.
        if ((startupWarning ?? autostartWarning) is { } warning) tray.ShowWarning(warning);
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

    public void ShowWarning(string message) =>
        _icon.ShowBalloonTip(10000, "flux-display", message, ToolTipIcon.Warning);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _appIcon?.Dispose();
    }
}
