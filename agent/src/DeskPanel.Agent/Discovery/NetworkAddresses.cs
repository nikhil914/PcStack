using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DeskPanel.Agent.Discovery;

public static class NetworkAddresses
{
    private static readonly string[] VirtualMarkers =
    [
        "hyper-v", "vethernet", "wsl", "docker", "virtualbox", "vmware", "vmnet", "vbox", "virtual", "loopback",
        "npcap", "bluetooth", "teredo", "isatap"
    ];

    public static string[] Hostnames()
    {
        var names = new List<string> { Environment.MachineName };
        try
        {
            var host = Dns.GetHostName();
            if (!names.Contains(host, StringComparer.OrdinalIgnoreCase))
            {
                names.Add(host);
            }
        }
        catch (SocketException)
        {
        }

        return names.Take(8).ToArray();
    }

    public static string[] LanIps()
    {
        var candidates = new List<AdapterAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address.Address))
                {
                    candidates.Add(new AdapterAddress(address.Address.ToString(), nic.Name, nic.Description, nic.NetworkInterfaceType));
                }
            }
        }

        var ordered = Order(candidates);
        return ordered.Count == 0 ? ["127.0.0.1"] : ordered.Take(16).ToArray();
    }

    /// <summary>
    /// Physical Wi-Fi and Ethernet first, then Tailscale, then other private adapters. Virtual switches
    /// (Hyper-V, WSL, Docker, VirtualBox, VMware) and public addresses are left out, because phones cannot reach them.
    /// </summary>
    public static IReadOnlyList<string> Order(IEnumerable<AdapterAddress> addresses) =>
        addresses
            .Where(a => IPAddress.TryParse(a.Ip, out var ip) && NetworkScope.IsPrivate(ip) && !IPAddress.IsLoopback(ip))
            .Where(a => !IsVirtual(a) || IsTailscale(a))
            .Select(a => (Address: a, Rank: Rank(a)))
            .OrderBy(x => x.Rank)
            .Select(x => x.Address.Ip)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static int Rank(AdapterAddress a)
    {
        if (IsTailscale(a))
        {
            return 2;
        }

        if (a.Ip.StartsWith("169.254.", StringComparison.Ordinal))
        {
            return 4;
        }

        return a.Type switch
        {
            NetworkInterfaceType.Wireless80211 => 0,
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => 1,
            _ => 3
        };
    }

    private static bool IsTailscale(AdapterAddress a) =>
        a.Name.Contains("tailscale", StringComparison.OrdinalIgnoreCase) ||
        a.Description.Contains("tailscale", StringComparison.OrdinalIgnoreCase) ||
        (IPAddress.TryParse(a.Ip, out var ip) && ip.GetAddressBytes() is [100, >= 64 and <= 127, _, _]);

    private static bool IsVirtual(AdapterAddress a) => IsVirtualAdapter(a.Name, a.Description);

    /// <summary>Hyper-V, WSL, Docker, VirtualBox, VMware and similar adapters that mirror or never carry phone traffic.</summary>
    public static bool IsVirtualAdapter(string name, string description) =>
        VirtualMarkers.Any(marker =>
            name.Contains(marker, StringComparison.OrdinalIgnoreCase) ||
            description.Contains(marker, StringComparison.OrdinalIgnoreCase));
}

public sealed record AdapterAddress(string Ip, string Name, string Description, NetworkInterfaceType Type);
