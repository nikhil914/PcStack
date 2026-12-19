using System.Net;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using DeskPanel.Agent.Discovery;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Security;

namespace DeskPanel.Agent.Tests;

public sealed class PhoneManagementTests : IAsyncLifetime
{
    private const int LoopbackPort = 18815;
    private const int LanPort = 18816;
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "deskpanel-tests", Guid.NewGuid().ToString("N"));
    private AgentApplication? _agent;
    private HttpClient? _loopback;

    public async Task InitializeAsync()
    {
        _agent = new AgentApplication(new AgentOptions
        {
            LoopbackPort = LoopbackPort,
            LanPort = LanPort,
            DataDirectory = _dataDir,
            EnableMdns = false,
            EnableTray = false
        });
        await _agent.StartAsync();
        _loopback = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{LoopbackPort}") };
    }

    public async Task DisposeAsync()
    {
        _loopback?.Dispose();
        if (_agent is not null)
        {
            await _agent.DisposeAsync();
        }

        if (Directory.Exists(_dataDir))
        {
            Directory.Delete(_dataDir, recursive: true);
        }
    }

    [Fact]
    public async Task Revoking_a_phone_closes_its_socket_and_its_token_stops_working()
    {
        var token = _agent!.Tokens.Issue(Guid.NewGuid(), "Desk tablet");
        using var socket = await ConnectAsync(token);

        var phones = await _loopback!.GetFromJsonAsync<JsonElement[]>("/api/v1/phones");
        var phone = Assert.Single(phones!);
        Assert.Equal("Desk tablet", phone.GetProperty("name").GetString());
        Assert.True(phone.GetProperty("connected").GetBoolean());

        var revoke = await _loopback!.PostAsJsonAsync($"/api/v1/phones/{phone.GetProperty("id").GetString()}/revoke", new { });
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);

        var buffer = new byte[64 * 1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var closed = false;
        try
        {
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, timeout.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    closed = true;
                    break;
                }
            }
        }
        catch (WebSocketException)
        {
            closed = true;
        }

        Assert.True(closed);
        Assert.False(_agent.Tokens.TryGet(token, out _));
        await Assert.ThrowsAnyAsync<Exception>(() => ConnectAsync(token));
    }

    [Fact]
    public async Task Renaming_a_phone_updates_the_list()
    {
        _agent!.Tokens.Issue(Guid.NewGuid(), "Phone");
        var id = TokenStore.PublicId(_agent.Tokens.List().Single());
        var rename = await _loopback!.PostAsJsonAsync($"/api/v1/phones/{id}/rename", new { name = "Kitchen" });
        Assert.Equal(HttpStatusCode.NoContent, rename.StatusCode);
        Assert.Equal("Kitchen", _agent.Tokens.List().Single().DisplayName);
    }

    [Fact]
    public async Task The_loopback_port_does_not_accept_websockets()
    {
        using var socket = new ClientWebSocket();
        await Assert.ThrowsAnyAsync<WebSocketException>(() =>
            socket.ConnectAsync(new Uri($"ws://127.0.0.1:{LoopbackPort}/api/v1/ws"), CancellationToken.None));
    }

    [Fact]
    public void Lan_addresses_put_physical_adapters_first_and_drop_virtual_switches()
    {
        var ordered = NetworkAddresses.Order(
        [
            new AdapterAddress("172.24.80.1", "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet),
            new AdapterAddress("172.17.0.1", "docker0", "Docker bridge", NetworkInterfaceType.Ethernet),
            new AdapterAddress("100.101.102.103", "Tailscale", "Tailscale Tunnel", NetworkInterfaceType.Unknown),
            new AdapterAddress("192.168.56.1", "Ethernet 3", "VirtualBox Host-Only Ethernet Adapter", NetworkInterfaceType.Ethernet),
            new AdapterAddress("10.0.0.20", "Ethernet", "Intel(R) Ethernet Connection", NetworkInterfaceType.Ethernet),
            new AdapterAddress("192.168.1.42", "Wi-Fi", "Intel(R) Wi-Fi 6 AX201", NetworkInterfaceType.Wireless80211),
            new AdapterAddress("203.0.113.7", "Ethernet 2", "Realtek PCIe GbE", NetworkInterfaceType.Ethernet)
        ]);

        Assert.Equal(["192.168.1.42", "10.0.0.20", "100.101.102.103"], ordered);
    }

    private async Task<ClientWebSocket> ConnectAsync(string token)
    {
        var expected = _agent!.Identity.CertSha256;
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
        socket.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null &&
            Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant() == expected;
        await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{LanPort}/api/v1/ws"), CancellationToken.None);
        return socket;
    }
}
