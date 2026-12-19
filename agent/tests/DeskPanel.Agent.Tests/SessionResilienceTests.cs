using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Layout;
using DeskPanel.Protocol;

namespace DeskPanel.Agent.Tests;

public sealed class SessionResilienceTests : IAsyncLifetime
{
    private const int LoopbackPort = 18795;
    private const int LanPort = 18796;
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "deskpanel-tests", Guid.NewGuid().ToString("N"));
    private AgentApplication? _agent;
    private string _token = "";

    public async Task InitializeAsync()
    {
        _agent = new AgentApplication(new AgentOptions
        {
            LoopbackPort = LoopbackPort,
            LanPort = LanPort,
            DataDirectory = _dataDir,
            EnableMdns = false,
            EnableTray = false,
            TelemetryInterval = TimeSpan.FromMilliseconds(100)
        });
        await _agent.StartAsync();
        _token = _agent.Tokens.Issue(Guid.NewGuid(), "Test phone");
    }

    public async Task DisposeAsync()
    {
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
    public async Task Dropping_one_phone_mid_stream_keeps_telemetry_flowing_to_others()
    {
        using var survivor = await ConnectAsync();
        using var victim = await ConnectAsync();
        await SubscribeAsync(survivor, "uptime.seconds");
        await SubscribeAsync(victim, "uptime.seconds");
        Assert.True(await WaitForTypeAsync(survivor, "telemetry"));
        Assert.True(await WaitForTypeAsync(victim, "telemetry"));

        victim.Abort();
        await Task.Delay(500);

        var seqs = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var frame = await ReadUntilTypeAsync(survivor, "telemetry", TimeSpan.FromSeconds(3));
            Assert.NotNull(frame);
            seqs.Add(frame!.Value.GetProperty("seq").GetInt64());
        }

        Assert.True(seqs[2] > seqs[0]);
    }

    [Fact]
    public async Task A_reconnecting_phone_gets_telemetry_again_after_subscribing()
    {
        using (var first = await ConnectAsync())
        {
            await SubscribeAsync(first, "uptime.seconds");
            Assert.True(await WaitForTypeAsync(first, "telemetry"));
            await first.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }

        using var second = await ConnectAsync();
        Assert.True(await WaitForTypeAsync(second, "layout"));
        await SubscribeAsync(second, "uptime.seconds");
        Assert.True(await WaitForTypeAsync(second, "telemetry"));
    }

    [Fact]
    public async Task Malformed_messages_do_not_drop_the_connection()
    {
        using var socket = await ConnectAsync();
        await SendTextAsync(socket, "not json");
        await SendTextAsync(socket, "{\"type\":\"subscribe\"}");
        await SendTextAsync(socket, "{\"type\":\"action\"}");
        await SendTextAsync(socket, "[1,2,3]");
        await SubscribeAsync(socket, "uptime.seconds");
        Assert.True(await WaitForTypeAsync(socket, "telemetry"));
        Assert.Equal(WebSocketState.Open, socket.State);
    }

    [Fact]
    public async Task Oversized_messages_close_the_socket()
    {
        using var socket = await ConnectAsync();
        var big = "{\"type\":\"heartbeat\",\"pad\":\"" + new string('x', 70 * 1024) + "\"}";
        await SendTextAsync(socket, big);
        var buffer = new byte[16 * 1024];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, timeout.Token);
        } while (result.MessageType != WebSocketMessageType.Close);

        Assert.Equal(WebSocketCloseStatus.MessageTooBig, result.CloseStatus);
    }

    [Fact]
    public async Task Bad_json_bodies_return_400()
    {
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{LoopbackPort}") };
        var webhook = await client.PostAsync("/api/v1/webhook/ci", new StringContent("{nope", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, webhook.StatusCode);
        var layout = await client.PutAsync("/api/v1/layout", new StringContent("{nope", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, layout.StatusCode);
    }

    [Fact]
    public void Corrupt_saved_layout_falls_back_to_the_default()
    {
        var dir = Path.Combine(Path.GetTempPath(), "deskpanel-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "layout.json"), "{\"schemaVersion\":1,\"pages\":");
            var store = new LayoutStore(dir, new SchemaValidator(ProtocolPaths.FindProtocolRoot()));
            Assert.Equal("home", store.Current["pages"]![0]!["id"]!.GetValue<string>());
            Assert.True(File.Exists(Path.Combine(dir, "layout.json.corrupt")));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private async Task<ClientWebSocket> ConnectAsync()
    {
        var expected = _agent!.Identity.CertSha256;
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {_token}");
        socket.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null &&
            Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant() == expected;
        await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{LanPort}/api/v1/ws"), CancellationToken.None);
        return socket;
    }

    private static Task SubscribeAsync(ClientWebSocket socket, params string[] metrics) =>
        SendTextAsync(socket, JsonSerializer.Serialize(new { type = "subscribe", seq = 1, pageId = "home", metricIds = metrics }));

    private static Task SendTextAsync(ClientWebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<bool> WaitForTypeAsync(ClientWebSocket socket, string type) =>
        await ReadUntilTypeAsync(socket, type, TimeSpan.FromSeconds(5)) is not null;

    private static async Task<JsonElement?> ReadUntilTypeAsync(ClientWebSocket socket, string type, TimeSpan wait)
    {
        using var timeout = new CancellationTokenSource(wait);
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, timeout.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return null;
                    }

                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                var root = JsonDocument.Parse(message.ToArray()).RootElement;
                if (root.TryGetProperty("type", out var t) && t.GetString() == type)
                {
                    return root.Clone();
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
