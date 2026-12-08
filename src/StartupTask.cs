using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace AxiomPackagePriority;

static class StartupTask
{
    const string Name = "Axiom Package Priority";

    public static bool Exists() => Schtasks($"/Query /TN \"{Name}\"") == 0;

    public static bool Set(bool on)
    {
        if (!on)
        {
            Schtasks($"/Delete /TN \"{Name}\" /F");
            return Exists();
        }
        string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
        string file = Path.Combine(Path.GetTempPath(), "AxiomPackagePriority.task.xml");
        File.WriteAllText(file, $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger>
                  <UserId>{user}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal>
                  <UserId>{user}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions>
                <Exec>
                  <Command>{SecurityElement.Escape(Environment.ProcessPath)}</Command>
                </Exec>
              </Actions>
            </Task>
            """, Encoding.Unicode);
        Schtasks($"/Create /TN \"{Name}\" /XML \"{file}\" /F");
        File.Delete(file);
        return Exists();
    }

    static int Schtasks(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("schtasks.exe", arguments) { CreateNoWindow = true })!;
        process.WaitForExit();
        return process.ExitCode;
    }
}
