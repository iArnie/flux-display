using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace FluxDisplay;

/// <summary>
/// Manages the elevated logon Scheduled Task ("flux-display"). The app already runs
/// elevated (requireAdministrator manifest), so task creation needs no extra UAC.
/// </summary>
public static class Autostart
{
    public const string TaskName = "flux-display";
    private const string NoTimeLimit = "PT0S";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>Runs schtasks with the given arguments. Tests replace it so they never change Windows.</summary>
    internal static Func<string, (int ExitCode, string Output)> RunTool = Run;

    public static bool IsEnabled()
    {
        var (code, _) = RunTool($"/query /tn {TaskName}");
        return code == 0;
    }

    /// <summary>What is wrong with the existing task, or null if it is fine or absent.</summary>
    public static string? FindProblem()
    {
        try
        {
            var (code, output) = RunTool($"/query /tn {TaskName} /xml");
            if (code != 0) return null;
            var task = XDocument.Parse(output).Root!;
            string? Value(string name) => task.Descendants(Ns + name).FirstOrDefault()?.Value;

            var exe = Value("Command")?.Trim('"');
            if (File.Exists(exe) && InstallLocation.FindProblem(exe) is { } problem)
                return $"Start at logon is unsafe. {problem} Turn it off in Settings, then see Autostart in the README.";
            if (Value("ExecutionTimeLimit") != NoTimeLimit)
                return "Start at logon was set up by an older version and stops after three days. " +
                       "Turn it off in Settings, save, then turn it on again.";
            return null;
        }
        catch (Exception ex)
        {
            Log.Write($"Could not check the logon task: {ex.Message}");
            return null;
        }
    }

    public static void Enable(string exePath)
    {
        if (InstallLocation.FindProblem(exePath) is { } problem)
            throw new InvalidOperationException($"{problem}\n\nStart at logon runs flux-display as administrator, so it must be " +
                "in a folder only administrators can change, such as C:\\Program Files\\flux-display. " +
                "See Autostart in the README.");
        Register(exePath, WindowsIdentity.GetCurrent().User!.Value);
    }

    internal static void Register(string exePath, string userSid)
    {
        // schtasks can only remove the default 72-hour limit through XML. Keep the file beside
        // the app: Enable has checked that folder, while anyone could edit it in %TEMP%.
        var file = Path.Combine(Path.GetDirectoryName(exePath)!, "flux-display.task.xml");
        try
        {
            File.WriteAllText(file, BuildTask(exePath, userSid), Encoding.Unicode);
            // /f overwrites an existing task, so this also repairs a stale path.
            var (code, output) = RunTool($"/create /tn {TaskName} /f /xml \"{file}\"");
            if (code != 0) throw new InvalidOperationException($"schtasks /create failed ({code}): {output}");
        }
        finally { File.Delete(file); }
    }

    private static string BuildTask(string exePath, string userSid) =>
        "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\n" + new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "Triggers", new XElement(Ns + "LogonTrigger")),
            new XElement(Ns + "Principals", new XElement(Ns + "Principal", new XAttribute("id", "Author"),
                new XElement(Ns + "UserId", userSid),
                new XElement(Ns + "LogonType", "InteractiveToken"),
                new XElement(Ns + "RunLevel", "HighestAvailable"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "ExecutionTimeLimit", NoTimeLimit),
                // The default, 7, runs below normal priority. A manual launch runs at normal.
                new XElement(Ns + "Priority", 5),
                // Windows treats some UPS units as batteries.
                new XElement(Ns + "DisallowStartIfOnBatteries", false),
                new XElement(Ns + "StopIfGoingOnBatteries", false)),
            new XElement(Ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec", new XElement(Ns + "Command", exePath))));

    public static void Disable()
    {
        var (code, output) = RunTool($"/delete /tn {TaskName} /f");
        if (code != 0) throw new InvalidOperationException($"schtasks /delete failed ({code}): {output}");
    }

    private static (int ExitCode, string Output) Run(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, (stdout + " " + stderr).Trim());
    }
}
