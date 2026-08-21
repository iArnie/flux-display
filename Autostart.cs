using System.Diagnostics;

namespace FluxDisplay;

/// <summary>
/// Manages the elevated logon Scheduled Task ("flux-display"). The app already runs
/// elevated (requireAdministrator manifest), so task creation needs no extra UAC.
/// </summary>
public static class Autostart
{
    public const string TaskName = "flux-display";

    public static bool IsEnabled()
    {
        var (code, _) = Run($"/query /tn {TaskName}");
        return code == 0;
    }

    public static void Enable(string exePath)
    {
        // /f overwrites an existing task, so this also repairs a stale path.
        var args = $"/create /tn {TaskName} /tr \"\\\"{exePath}\\\"\" /sc onlogon /rl highest /f";
        var (code, output) = Run(args);
        if (code != 0) throw new InvalidOperationException($"schtasks /create failed ({code}): {output}");
    }

    public static void Disable()
    {
        var (code, output) = Run($"/delete /tn {TaskName} /f");
        if (code != 0) throw new InvalidOperationException($"schtasks /delete failed ({code}): {output}");
    }

    private static (int ExitCode, string Output) Run(string args)
    {
        var psi = new ProcessStartInfo("schtasks.exe", args)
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
