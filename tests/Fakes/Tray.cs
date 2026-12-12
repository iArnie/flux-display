// Simulate only the tray surface used by Program.Main. The test process never
// launches Explorer, manages scheduled tasks, or shows windows.
namespace LibreHardwareMonitor.PawnIo
{
    public static class PawnIo
    {
        public static bool Present, Checked;
        public static bool IsInstalled
        {
            get { Checked = true; return Present; }
        }
    }
}

namespace System.Drawing
{
    public sealed class Icon : IDisposable
    {
        public static Icon ExtractAssociatedIcon(string path) => new();
        public void Dispose() { }
    }

    public static class SystemIcons
    {
        public static Icon Application => new();
    }
}

namespace System.Windows.Forms
{
    public enum MessageBoxButtons { OK, YesNo }
    public enum MessageBoxIcon { Error, Question }
    public enum DialogResult { OK, Yes, No }
    public enum ToolTipIcon { Warning }

    public static class MessageBox
    {
        public static string? Error;
        public static DialogResult Show(string message, string title, MessageBoxButtons buttons, MessageBoxIcon icon)
        {
            if (icon == MessageBoxIcon.Error) Error = message;
            return DialogResult.No;
        }
    }

    public static class ApplicationConfiguration { public static void Initialize() { } }

    public static class Application
    {
        public static Action? OnRun;
        public static void Run() => OnRun?.Invoke();
        public static void Exit() { }
        public static void Restart() => throw new InvalidOperationException("Unexpected restart.");
    }

    public sealed class ToolStripMenuItem(string name)
    {
        public string Text = name;
        public bool Enabled;
        public event EventHandler? Click { add { } remove { } }
    }

    public sealed class ToolStripSeparator { }

    public sealed class MenuItems
    {
        public void Add(object item) { }
        public void Add(string name, object? image, EventHandler click)
        {
            if (name == "Settings…") NotifyIcon.OpenSettings = () => click(this, EventArgs.Empty);
        }
    }

    public sealed class ContextMenuStrip
    {
        public MenuItems Items { get; } = new();
        public event EventHandler? Opening { add { } remove { } }
    }

    public sealed class NotifyIcon : IDisposable
    {
        public string Text = "";
        public Drawing.Icon? Icon;
        public bool Visible;
        public ContextMenuStrip? ContextMenuStrip;
        public static string? Warning;
        public static Action? OpenSettings;
        public void ShowBalloonTip(int timeout, string title, string text, ToolTipIcon icon) => Warning = text;
        public void Dispose() { }
    }
}

namespace FluxDisplay
{
    public sealed class SettingsDialog(AppConfig current) : IDisposable
    {
        public static Action<AppConfig, AppConfig>? Edit;
        public AppConfig Result { get; } = current.Clone();

        public System.Windows.Forms.DialogResult ShowDialog()
        {
            Edit?.Invoke(current, Result);
            return System.Windows.Forms.DialogResult.OK;
        }

        public void Dispose() { }
    }
}
