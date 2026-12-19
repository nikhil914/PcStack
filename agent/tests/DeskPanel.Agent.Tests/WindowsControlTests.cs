using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DeskPanel.Agent.Automation;
using DeskPanel.Agent.Control;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Telemetry.Collectors;

namespace DeskPanel.Agent.Tests;

public sealed class WindowsControlTests : IAsyncLifetime
{
    private const int LoopbackPort = 18835;
    private const int LanPort = 18836;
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

    [Theory]
    [InlineData("media.playPause")]
    [InlineData("volume.mute")]
    [InlineData("mic.mute")]
    [InlineData("display.brightnessUp")]
    public void Real_actions_say_when_this_pc_cannot_do_them(string actionId)
    {
        var ok = new ActionRegistry().TryInvoke(actionId, new ActionArgs(), out var error);
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.False(ok);
        Assert.Equal("Not supported on this PC.", error);
    }

    [Fact]
    public void Value_actions_need_their_argument()
    {
        var registry = new ActionRegistry();
        Assert.False(registry.TryInvoke("volume.set", new ActionArgs(), out var volumeError));
        Assert.Contains("level", volumeError);
        Assert.False(registry.TryInvoke("display.brightness", new ActionArgs(), out var brightnessError));
        Assert.Contains("brightness", brightnessError);
    }

    [Theory]
    [InlineData("ci", true)]
    [InlineData("build42", true)]
    [InlineData("CI", false)]
    [InlineData("a.b", false)]
    [InlineData("", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456", false)]
    public void Webhook_ids_are_short_lowercase_names(string id, bool valid) =>
        Assert.Equal(valid, WebhookStore.IsValidId(id));

    [Fact]
    public void Webhook_store_caps_the_number_of_ids_and_checks_values()
    {
        var store = new WebhookStore();
        for (var i = 0; i < WebhookStore.MaxWebhooks; i++)
        {
            Assert.Equal(WebhookPutResult.Stored, store.Put($"w{i}", new WebhookValue { TileValue = i }));
        }

        Assert.Equal(WebhookPutResult.Full, store.Put("onemore", new WebhookValue { TileValue = 1 }));
        Assert.Equal(WebhookPutResult.Stored, store.Put("w0", new WebhookValue { TileValue = "updated" }));
        Assert.Equal(WebhookPutResult.InvalidValue, store.Put("w1", new WebhookValue { TileValue = new string('x', 129) }));
        Assert.Equal("updated", store.Sample("webhook.w0")?.Value);
        Assert.Null(store.Sample("webhook.missing"));
    }

    [Fact]
    public async Task Webhook_route_rejects_bad_ids()
    {
        var response = await _loopback!.PostAsJsonAsync("/api/v1/webhook/Bad.Id", new { tileValue = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Subscribed_phone_gets_the_current_webhook_value_and_every_update()
    {
        await _loopback!.PostAsJsonAsync("/api/v1/webhook/ci", new { tileValue = "green" });
        using var phone = await ConnectPhoneAsync();
        await SendAsync(phone, JsonSerializer.Serialize(new { type = "subscribe", seq = 1, pageId = "home", metricIds = new[] { "webhook.ci" } }));
        Assert.Equal("green", await ReadWebhookValueAsync(phone, "webhook.ci"));

        await _loopback!.PostAsJsonAsync("/api/v1/webhook/ci", new { tileValue = "red" });
        Assert.Equal("red", await ReadWebhookValueAsync(phone, "webhook.ci"));
    }

    [Fact]
    public void Disk_and_audio_collectors_report_their_metrics()
    {
        Assert.Contains("disk.percent", new DiskCollector().MetricIds);
        var audio = new AudioCollector().Sample();
        Assert.Equal(["audio.volume", "audio.muted", "mic.muted"], audio.Select(m => m.Id));
        if (!OperatingSystem.IsWindows())
        {
            Assert.All(audio, m => Assert.False(m.Available));
            Assert.Null(NowPlaying.Read());
        }
    }

    private async Task<ClientWebSocket> ConnectPhoneAsync()
    {
        var token = _agent!.Tokens.Issue(Guid.NewGuid(), "Phone");
        var expected = _agent.Identity.CertSha256;
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
        socket.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null &&
            Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant() == expected;
        await socket.ConnectAsync(new Uri($"wss://127.0.0.1:{LanPort}/api/v1/ws"), CancellationToken.None);
        return socket;
    }

    private static Task SendAsync(ClientWebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<string?> ReadWebhookValueAsync(ClientWebSocket socket, string metricId)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, timeout.Token);
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            var root = JsonDocument.Parse(message.ToArray()).RootElement;
            if (root.GetProperty("type").GetString() != "telemetry")
            {
                continue;
            }

            foreach (var metric in root.GetProperty("metrics").EnumerateArray())
            {
                if (metric.GetProperty("id").GetString() == metricId)
                {
                    return metric.GetProperty("value").GetString();
                }
            }
        }
    }
}
