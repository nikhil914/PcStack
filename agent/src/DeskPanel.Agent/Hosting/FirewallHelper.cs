using System.Diagnostics;

namespace DeskPanel.Agent.Hosting;

public static class FirewallHelper
{
    public static string TryAddInboundRule(int port)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "Firewall helper is available on Windows.";
        }

        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"advfirewall firewall add rule name=\"DeskPanel LAN {port}\" dir=in action=allow protocol=TCP localport={port}",
                UseShellExecute = true,
                Verb = "runas"
            };
            using var process = Process.Start(start);
            process?.WaitForExit(15000);
            return process is { ExitCode: 0 }
                ? "Firewall rule added."
                : "Firewall rule was not added. Approve the Windows prompt or run the agent as administrator.";
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
