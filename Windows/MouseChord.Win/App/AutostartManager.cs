using System.Diagnostics;
using System.IO;
using System.Text;

namespace MouseChord.Win.App;

public static class AutostartManager
{
    public const string TaskName = "MouseChord";

    public static bool IsEnabled()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enable, string? exePath = null)
    {
        try
        {
            if (!enable)
            {
                RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
                return !IsEnabled();
            }

            string exe = exePath ?? Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                return false;

            string workDir = Path.GetDirectoryName(exe) ?? "";
            string userId = $"{Environment.UserDomainName}\\{Environment.UserName}";
            string xml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>Launch MouseChord in interactive session at user logon.</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{SecurityEscape(userId)}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{SecurityEscape(userId)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{SecurityEscape(exe)}</Command>
      <WorkingDirectory>{SecurityEscape(workDir)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";
            string tmpXml = Path.Combine(Path.GetTempPath(), $"mousechord-task-{Environment.ProcessId}.xml");
            try
            {
                File.WriteAllText(tmpXml, xml, Encoding.Unicode);
                int code = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{tmpXml}\" /F");
                return code == 0;
            }
            finally
            {
                try { File.Delete(tmpXml); } catch { }
            }
        }
        catch
        {
            return false;
        }
    }

    private static int RunSchtasks(string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi);
        if (p is null) return -1;
        p.WaitForExit(5000);
        return p.ExitCode;
    }

    private static string SecurityEscape(string value) =>
        value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
