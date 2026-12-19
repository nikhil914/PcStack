using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DeskPanel.Agent.Discovery;

public static class NetworkAddresses
{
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
        var ips = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up ||
                nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            foreach (var address in nic.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address.Address))
                {
                    ips.Add(address.Address.ToString());
                }
            }
        }

        if (ips.Count == 0)
        {
            ips.Add("127.0.0.1");
        }

        return ips.Distinct(StringComparer.Ordinal).Take(16).ToArray();
    }
}
