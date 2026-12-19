using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DeskPanel.Agent;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Pairing;
using DeskPanel.Agent.Security;
using DeskPanel.Agent.Telemetry;
using DeskPanel.Agent.Telemetry.Collectors;

namespace DeskPanel.Agent.Tests;

public sealed class Phase2AgentTests : IAsyncLifetime
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "deskpanel-tests", Guid.NewGuid().ToString("N"));
    private AgentApplication? _agent;
    private HttpClient? _loopback;

    public async Task InitializeAsync()
    {
        _agent = new AgentApplication(new AgentOptions
        {
            LoopbackPort = 18765,
            LanPort = 18766,
            DataDirectory = _dataDir,
            EnableMdns = false,
            EnableTray = false,
            TelemetryInterval = TimeSpan.FromMilliseconds(200)
        });
        await _agent.StartAsync();
        _loopback = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:18765") };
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
    public async Task Health_reports_lan_enabled()
    {
        var health = await _loopback!.GetFromJsonAsync<JsonElement>("/api/v1/health");
        Assert.True(health.GetProperty("ok").GetBoolean());
        Assert.True(health.GetProperty("lanEnabled").GetBoolean());
    }

    [Fact]
    public void Certificate_is_ecdsa_and_persistent()
    {
        var first = new IdentityStore(_dataDir).LoadOrCreate();
        var second = new IdentityStore(_dataDir).LoadOrCreate();
        Assert.Equal(first.CertSha256, second.CertSha256);
        Assert.Equal(64, first.CertSha256.Length);
        Assert.NotNull(first.Certificate.GetECDsaPublicKey());
    }

    [Fact]
    public async Task Pairing_qr_omits_bearer_token_and_handshake_issues_scoped_token()
    {
        var qr = await _loopback!.GetFromJsonAsync<QrPayload>("/api/v1/pair/qr", new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        Assert.NotNull(qr);
        Assert.Equal(64, qr!.CertSha256.Length);
        Assert.False(string.IsNullOrWhiteSpace(qr.OneTimePairingToken));

        Assert.Equal(_agent!.Identity.CertSha256, qr.CertSha256);
        using var lan = CreateLanClient(qr.CertSha256);
        var start = await lan.PostAsJsonAsync("/api/v1/pair/start", new
        {
            protocolVersion = 1,
            oneTimePairingToken = qr.OneTimePairingToken,
            phone = new
            {
                deviceId = Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),
                displayName = "Desk Phone",
                appVersion = "0.1.0",
                platform = "android"
            }
        });
        start.EnsureSuccessStatusCode();
        var started = await start.Content.ReadFromJsonAsync<JsonElement>();
        var sessionId = started.GetProperty("pairingSessionId").GetGuid();
        var code = started.GetProperty("verificationCode").GetString();

        var phoneConfirm = await lan.PostAsJsonAsync("/api/v1/pair/confirm", new
        {
            pairingSessionId = sessionId,
            verificationCode = code,
            side = "phone"
        });
        var pending = await phoneConfirm.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("pendingDesktop", pending.GetProperty("status").GetString());

        var desktop = _agent!.Pairing.ConfirmDesktop();
        Assert.Equal("paired", desktop.Status);
        Assert.False(string.IsNullOrWhiteSpace(desktop.BearerToken));

        using var authed = CreateLanClient(qr.CertSha256);
        authed.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", desktop.BearerToken);
        var layout = await authed.GetAsync("/api/v1/layout");
        Assert.Equal(HttpStatusCode.OK, layout.StatusCode);
    }

    [Fact]
    public async Task Lan_layout_rejects_missing_token()
    {
        using var lan = CreateLanClient(_agent!.Identity.CertSha256);
        var response = await lan.GetAsync("/api/v1/layout");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void Scheduler_does_not_invoke_unsubscribed_collectors()
    {
        var gpu = new CountingCollector("gpu", ["gpu.load"]);
        var cpu = new CountingCollector("cpu", ["cpu.total"]);
        var brightness = new CountingCollector("brightness", ["display.brightness"], CollectorPollMode.OnDemand);
        var scheduler = new SubscriptionScheduler([gpu, cpu, brightness]);

        scheduler.Subscribe("phone", ["cpu.total"]);
        scheduler.Tick();

        Assert.Equal(1, cpu.InvocationCount);
        Assert.Equal(0, gpu.InvocationCount);
        Assert.Equal(0, brightness.InvocationCount);
    }

    [Fact]
    public void Uptime_includes_a_positive_sleep_aware_tick_count()
    {
        var collector = new UptimeCollector();
        var sample = collector.Sample().Single();
        Assert.True(Convert.ToInt64(sample.Value) > 0);
        if (OperatingSystem.IsWindows())
        {
            Assert.InRange(Convert.ToInt64(sample.Value), Environment.TickCount64 / 1000 - 2, Environment.TickCount64 / 1000 + 2);
        }
    }

    private static HttpClient CreateLanClient(string expectedSha256)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert is null)
                {
                    return false;
                }

                var raw = cert.GetRawCertData();
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw))
                    .ToLowerInvariant();
                return hash == expectedSha256;
            }
        };
        return new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:18766") };
    }

    private sealed class CountingCollector : MetricCollectorBase
    {
        public CountingCollector(string id, string[] metrics, CollectorPollMode mode = CollectorPollMode.Periodic)
        {
            CollectorId = id;
            MetricIds = metrics;
            PollMode = mode;
        }

        public override string CollectorId { get; }
        public override IReadOnlyCollection<string> MetricIds { get; }
        public override CollectorPollMode PollMode { get; }

        protected override IReadOnlyList<MetricSample> SampleCore() =>
            MetricIds.Select(id => new MetricSample { Id = id, Kind = "number", Value = 1 }).ToList();
    }
}
