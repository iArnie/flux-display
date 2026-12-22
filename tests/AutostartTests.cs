using System.Diagnostics;
using System.Security.AccessControl;
using System.Text;
using System.Xml.Linq;
using HidSharp;
using System.Windows.Forms;

namespace FluxDisplay;

/// <summary>Windows permissions do not exist elsewhere, so these cases are skipped on Linux.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute() { if (!OperatingSystem.IsWindows()) Skip = "Needs Windows permissions."; }
}

public sealed class WindowsTheoryAttribute : TheoryAttribute
{
    public WindowsTheoryAttribute() { if (!OperatingSystem.IsWindows()) Skip = "Needs Windows permissions."; }
}

public class AutostartTests : AppTest
{
    private const string Installer = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";
    private const string User = "S-1-5-21-1-2-3-1001";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    [WindowsTheory]
    [InlineData("O:BAD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)", false)]              // Program Files
    [InlineData("O:" + Installer + "D:(A;;FA;;;" + Installer + ")(A;OICIIO;GA;;;CO)", false)]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x1301bf;;;AU)", true)]                           // Default C:\folder
    [InlineData("O:BAD:(A;;FA;;;BA)(A;OICIIO;0x1301bf;;;AU)", false)]                    // Children only
    [InlineData("O:" + User + "D:(A;;FA;;;BA)", true)]                                   // Owner can edit permissions
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;FA;;;" + User + ")", true)]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;GW;;;BU)", true)]                                 // Generic write
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x2;;;BU)", true)]                                // Can plant a library
    public void App_folder_must_only_be_writable_by_administrators(string sddl, bool unsafeFolder) =>
        Assert.Equal(unsafeFolder, InstallLocation.CanTamper(Folder(sddl), InstallLocation.Change));

    [WindowsTheory]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x4;;;AU)", false)]                               // C:\ lets anyone add folders
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;0x40;;;AU)", true)]                               // Delete children
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;SD;;;AU)", true)]
    [InlineData("O:BAD:(A;;FA;;;BA)(A;;WD;;;AU)", true)]
    public void Parent_folder_must_not_let_others_swap_the_app_folder(string sddl, bool unsafeFolder) =>
        Assert.Equal(unsafeFolder, InstallLocation.CanTamper(Folder(sddl), InstallLocation.Replace));

    [WindowsFact]
    public void Windows_own_folder_is_accepted() =>
        Assert.Null(InstallLocation.FindProblem(Path.Combine(Environment.SystemDirectory, "schtasks.exe")));

    [WindowsFact]
    public void Linked_folder_is_refused()
    {
        var link = Path.Combine(base.Folder, "link");
        var target = Directory.CreateDirectory(Path.Combine(base.Folder, "target")).FullName;
        File.WriteAllText(Path.Combine(target, "app.exe"), "");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true })!)
            p.WaitForExit();
        try { Assert.Contains("is a link", InstallLocation.FindProblem(Path.Combine(link, "app.exe"))); }
        finally { Directory.Delete(link); }
    }

    [WindowsFact]
    public void Enabling_from_a_user_writable_folder_is_refused_before_touching_Windows()
    {
        var exe = Path.Combine(base.Folder, "flux-display.exe");
        File.WriteAllText(exe, "");
        var calls = 0;
        Autostart.RunTool = _ => { calls++; return (0, ""); };

        var error = Assert.Throws<InvalidOperationException>(() => Autostart.Enable(exe));

        Assert.Contains("Program Files", error.Message);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Task_runs_elevated_without_a_time_limit_and_leaves_no_file_behind()
    {
        var exe = Path.Combine(base.Folder, "Fans & Lights.exe");
        byte[] bytes = [];
        Autostart.RunTool = args =>
        {
            Assert.StartsWith("/create /tn flux-display /f /xml", args);
            bytes = File.ReadAllBytes(args.Split('"')[1]);
            return (0, "");
        };

        Autostart.Register(exe, User);

        Assert.Equal(Encoding.Unicode.GetPreamble(), bytes[..2]);
        var task = XDocument.Parse(Encoding.Unicode.GetString(bytes[2..])).Root!;
        string Value(string name) => task.Descendants(Ns + name).Single().Value;
        Assert.Equal(exe, Value("Command"));
        Assert.Equal("PT0S", Value("ExecutionTimeLimit"));
        Assert.Equal("HighestAvailable", Value("RunLevel"));
        Assert.Equal("InteractiveToken", Value("LogonType"));
        Assert.Equal(User, Value("UserId"));
        Assert.Equal("5", Value("Priority"));
        Assert.Equal("false", Value("StopIfGoingOnBatteries"));
        Assert.Equal("false", Value("DisallowStartIfOnBatteries"));
        Assert.Single(task.Descendants(Ns + "LogonTrigger"));
        Assert.Empty(Directory.GetFiles(base.Folder, "*.xml"));
    }

    [Fact]
    public void Failed_registration_reports_the_reason_and_leaves_no_file_behind()
    {
        Autostart.RunTool = _ => (1, "Access is denied.");
        var error = Assert.Throws<InvalidOperationException>(() => Autostart.Register(Path.Combine(base.Folder, "a.exe"), User));
        Assert.Contains("Access is denied.", error.Message);
        Assert.Empty(Directory.GetFiles(base.Folder, "*.xml"));
    }

    [Theory]
    [InlineData("PT72H", true)]
    [InlineData("PT0S", false)]
    public void Task_from_an_older_version_is_reported_at_startup(string limit, bool warns)
    {
        Autostart.RunTool = _ => (0, $"<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task xmlns=\"{Ns}\"><Settings>" +
            $"<ExecutionTimeLimit>{limit}</ExecutionTimeLimit></Settings><Actions><Exec><Command>\"/missing/app.exe\"</Command></Exec></Actions></Task>");
        DeviceList.Local.Enumerate = () => [];

        Assert.Equal(0, RunApp());

        Assert.Equal(warns, NotifyIcon.Warning?.Contains("Start at logon") ?? false);
        Assert.Equal(warns, File.ReadAllText(LogPath).Contains("Start at logon"));
    }

    [WindowsFact]
    public void Task_pointing_at_a_user_writable_folder_is_reported()
    {
        var exe = Path.Combine(base.Folder, "old.exe");
        File.WriteAllText(exe, "");
        Autostart.RunTool = _ => (0, $"<Task xmlns=\"{Ns}\"><Settings><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>" +
            $"<Actions><Exec><Command>{exe}</Command></Exec></Actions></Task>");
        Assert.Contains(base.Folder, Autostart.FindProblem());
    }

    [Theory]
    [InlineData(1, "ERROR: The system cannot find the file specified.")]
    [InlineData(0, "not xml")]
    public void Missing_or_unreadable_task_does_not_block_startup(int code, string output)
    {
        Autostart.RunTool = _ => (code, output);
        Assert.Null(Autostart.FindProblem());
    }

    private static new DirectorySecurity Folder(string sddl)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(sddl);
        return security;
    }
}
