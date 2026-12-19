#if WINDOWS
using System.Diagnostics;

namespace DeskPanel.Agent.Hosting;

internal static class TrayHost
{
    public static void Run(AgentApplication agent)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var icon = new NotifyIcon
        {
            Text = "DeskPanel",
            Visible = true,
            Icon = SystemIcons.Application
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open settings", null, (_, _) =>
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"http://127.0.0.1:{agent.Options.LoopbackPort}/",
                UseShellExecute = true
            });
        });
        menu.Items.Add("Add firewall rule", null, (_, _) => FirewallHelper.TryAddInboundRule(agent.Options.LanPort));
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        icon.ContextMenuStrip = menu;
        Application.Run();
    }
}
#endif
