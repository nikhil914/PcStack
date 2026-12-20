using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DeskPanel.Agent.Discovery;

public static class NetworkScope
{
    /// <summary>Loopback, RFC 1918, link-local, CGNAT (Tailscale) and IPv6 unique-local or link-local addresses.</summary>
    public static bool IsPrivate(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    public static bool HasPrivateIPv4(NetworkInterface nic)
    {
        try
        {
            return nic.GetIPProperties().UnicastAddresses.Any(a =>
                a.Address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a.Address));
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }
}
