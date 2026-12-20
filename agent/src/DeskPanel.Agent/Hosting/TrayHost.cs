#if WINDOWS
using System.Diagnostics;

namespace DeskPanel.Agent.Hosting;

internal static class TrayHost
{
    public static void Run(AgentApplication agent)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var appIcon = LoadAppIcon();
        using var icon = new NotifyIcon
        {
            Text = $"DeskPanel {AgentInfo.Version}",
            Visible = true,
            Icon = appIcon ?? SystemIcons.Application
        };

        var settingsUrl = $"http://127.0.0.1:{agent.Options.LoopbackPort}/";
        var menu = new ContextMenuStrip();
        var phones = new ToolStripMenuItem { Enabled = false };
        menu.Items.Add(phones);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Open settings", null, (_, _) => Open(settingsUrl));
        menu.Items.Add("Open layout editor", null, (_, _) => Open(settingsUrl + "editor"));
        menu.Items.Add("Add firewall rule", null, (_, _) => FirewallHelper.TryAddInboundRule(agent.Options.LanPort));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        menu.Opening += (_, _) =>
        {
            var count = agent.Hub.ActiveCount;
            phones.Text = count switch
            {
                0 => "No phone connected",
                1 => "1 phone connected",
                _ => $"{count} phones connected"
            };
        };
        icon.ContextMenuStrip = menu;
        icon.DoubleClick += (_, _) => Open(settingsUrl);
        Application.Run();
        icon.Visible = false;
    }

    private static Icon? LoadAppIcon()
    {
        try
        {
            return Environment.ProcessPath is { } path ? Icon.ExtractAssociatedIcon(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Open(string url) =>
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
}
#endif
