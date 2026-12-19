using Makaretu.Dns;

namespace DeskPanel.Agent.Discovery;

public sealed class MdnsBroadcaster : IDisposable
{
    private readonly MulticastService _mdns;
    private readonly ServiceDiscovery _discovery;
    private readonly ServiceProfile _profile;

    public MdnsBroadcaster(Guid deviceId, int port, bool privateNetworksOnly = true)
    {
        _mdns = privateNetworksOnly
            ? new MulticastService(nics => nics.Where(NetworkScope.HasPrivateIPv4))
            : new MulticastService();
        _discovery = new ServiceDiscovery(_mdns);
        _profile = new ServiceProfile("DeskPanel", "_deskpanel._tcp", (ushort)port);
        _profile.AddProperty("deviceId", deviceId.ToString());
        _profile.AddProperty("pv", "1");
    }

    public void Start()
    {
        _mdns.Start();
        _discovery.Advertise(_profile);
    }

    public void Dispose()
    {
        _discovery.Dispose();
        _mdns.Stop();
        _mdns.Dispose();
    }
}
