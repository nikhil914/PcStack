using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Pairing;
using DeskPanel.Agent.Security;

namespace DeskPanel.Agent.Tests;

public sealed class SecurityTests : IAsyncLifetime
{
    private const int LoopbackPort = 18805;
    private const int LanPort = 18806;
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
    public async Task Cross_site_form_post_to_confirm_is_rejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/pair/confirm-ui")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("sessionId", Guid.NewGuid().ToString())])
        };
        request.Headers.Add("Origin", "https://evil.example");
        var response = await _loopback!.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Cross_site_fetch_without_origin_is_rejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/setup/firewall");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        var response = await _loopback!.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Rebound_host_name_is_rejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/pair/qr");
        request.Headers.Host = "attacker.example";
        var response = await _loopback!.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Same_origin_and_script_posts_are_allowed()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhook/ci")
        {
            Content = JsonContent.Create(new { tileValue = "green" })
        };
        request.Headers.Add("Origin", $"http://127.0.0.1:{LoopbackPort}");
        Assert.Equal(HttpStatusCode.Accepted, (await _loopback!.SendAsync(request)).StatusCode);
        var script = await _loopback.PostAsJsonAsync("/api/v1/webhook/ci", new { tileValue = "red" });
        Assert.Equal(HttpStatusCode.Accepted, script.StatusCode);
    }

    [Fact]
    public async Task Api_writes_need_a_json_content_type()
    {
        var response = await _loopback!.PostAsync("/api/v1/webhook/ci", new StringContent("{\"tileValue\":1}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Pages_cannot_be_framed()
    {
        var response = await _loopback!.GetAsync("/");
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
    }

    [Fact]
    public async Task Status_shows_the_pending_phone_and_second_start_is_busy()
    {
        var token = _agent!.Pairing.CurrentQr().OneTimePairingToken;
        var first = _agent.Pairing.Start(token, Guid.NewGuid(), "Kitchen tablet");
        Assert.True(first.Success);

        var status = await _loopback!.GetFromJsonAsync<JsonElement>("/api/v1/pair/status");
        Assert.True(status.GetProperty("pending").GetBoolean());
        Assert.Equal("Kitchen tablet", status.GetProperty("phoneName").GetString());

        var next = _agent.Pairing.CurrentQr().OneTimePairingToken;
        Assert.NotEqual(token, next);
        var second = _agent.Pairing.Start(next, Guid.NewGuid(), "Someone else");
        Assert.True(second.IsBusy);
    }

    [Fact]
    public void Expired_token_is_refused_and_rotated()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var pairing = NewPairing(clock);
        var token = pairing.CurrentQr().OneTimePairingToken;
        clock.Advance(PairingService.TokenLifetime + TimeSpan.FromSeconds(1));
        Assert.False(pairing.Start(token, Guid.NewGuid(), "Phone").Success);
        Assert.NotEqual(token, pairing.CurrentQr().OneTimePairingToken);
    }

    [Fact]
    public void Repeated_bad_tokens_are_throttled()
    {
        var pairing = NewPairing(new ManualClock(DateTimeOffset.UtcNow));
        for (var i = 0; i < 5; i++)
        {
            pairing.Start("wrong", Guid.NewGuid(), "Phone", "10.0.0.9");
        }

        Assert.True(pairing.IsThrottled("10.0.0.9"));
        Assert.False(pairing.IsThrottled("10.0.0.10"));
    }

    [Fact]
    public void Desktop_confirm_needs_the_current_session_id()
    {
        var pairing = NewPairing(new ManualClock(DateTimeOffset.UtcNow));
        var started = pairing.Start(pairing.CurrentQr().OneTimePairingToken, Guid.NewGuid(), "Phone");
        Assert.Equal("expired", pairing.ConfirmDesktop(Guid.NewGuid()).Status);
        Assert.Equal("pendingPhone", pairing.ConfirmDesktop(started.SessionId).Status);
    }

    [Fact]
    public void Tokens_are_stored_as_hashes_and_old_files_are_migrated()
    {
        var dir = Path.Combine(_dataDir, "tokens");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "tokens.json"),
            "[{\"BearerToken\":\"legacy-token\",\"PhoneDeviceId\":\"bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb\",\"DisplayName\":\"Old\",\"Scopes\":[]}]");
        var store = new TokenStore(dir);
        Assert.True(store.TryGet("legacy-token", out _));
        var issued = store.Issue(Guid.NewGuid(), "New");
        var onDisk = File.ReadAllText(Path.Combine(dir, "tokens.json"));
        Assert.DoesNotContain("legacy-token", onDisk);
        Assert.DoesNotContain(issued, onDisk);
        Assert.True(new TokenStore(dir).TryGet(issued, out _));
    }

    private PairingService NewPairing(TimeProvider clock)
    {
        var dir = Path.Combine(_dataDir, Guid.NewGuid().ToString("N"));
        var identity = new IdentityStore(dir).LoadOrCreate();
        return new PairingService(identity, new TokenStore(dir), LanPort, clock);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
