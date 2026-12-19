namespace DeskPanel.Agent;

public sealed class AgentOptions
{
    public int LoopbackPort { get; set; } = Protocol.ProtocolPaths.LoopbackPort;
    public int LanPort { get; set; } = Protocol.ProtocolPaths.LanPort;
    public string DataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeskPanel");
    public bool EnableMdns { get; set; } = true;
    public bool EnableTray { get; set; } = true;
    public bool EnableLan { get; set; } = true;
    /// <summary>Accept phones and advertise over mDNS on public addresses too. Off by default.</summary>
    public bool AllowPublicNetworks { get; set; }
    public TimeSpan TelemetryInterval { get; set; } = TimeSpan.FromSeconds(1);
}
