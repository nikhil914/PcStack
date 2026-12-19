using System.Diagnostics;
using System.Security.Cryptography;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Telemetry;

namespace DeskPanel.Agent.Tests;

public sealed class Phase6RegressionTests
{
    [Fact]
    public async Task Failed_reconnects_do_not_grow_handles_unbounded()
    {
        var process = Process.GetCurrentProcess();
        process.Refresh();
        var before = process.HandleCount;

        for (var i = 0; i < 500; i++)
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromMilliseconds(40) };
            try
            {
                await client.GetAsync("https://127.0.0.1:1/api/v1/health");
            }
            catch (Exception)
            {
            }
        }

        process.Refresh();
        Assert.True(process.HandleCount - before < 80, $"handles grew from {before} to {process.HandleCount}");
    }

    [Fact]
    public async Task Mismatched_certificate_pin_is_rejected_before_token_use()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "deskpanel-tests", Guid.NewGuid().ToString("N"));
        await using var agent = new AgentApplication(new AgentOptions
        {
            LoopbackPort = 18785,
            LanPort = 18786,
            DataDirectory = dataDir,
            EnableMdns = false,
            EnableTray = false
        });
        await agent.StartAsync();

        var requestReachedServer = false;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                var hash = Convert.ToHexString(SHA256.HashData(cert!.GetRawCertData())).ToLowerInvariant();
                return hash == new string('0', 64);
            }
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1:18786") };
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", new string('a', 64));
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            var response = await client.GetAsync("/api/v1/layout");
            requestReachedServer = response.IsSuccessStatusCode || (int)response.StatusCode > 0;
        });
        Assert.False(requestReachedServer);
        await agent.StopAsync();
    }

    [Fact]
    public void Lazy_polling_records_zero_gpu_and_brightness_invocations_without_subscribers()
    {
        var gpu = new CountingCollector("gpu", ["gpu.load"]);
        var brightness = new CountingCollector("brightness", ["display.brightness"], CollectorPollMode.OnDemand);
        var processes = new CountingCollector("processes", ["processes.cpu"]);
        var cpu = new CountingCollector("cpu", ["cpu.total"]);
        var scheduler = new SubscriptionScheduler([gpu, brightness, processes, cpu]);
        scheduler.Subscribe("phone", ["cpu.total"]);
        scheduler.Tick();
        Assert.Equal(1, cpu.InvocationCount);
        Assert.Equal(0, gpu.InvocationCount);
        Assert.Equal(0, brightness.InvocationCount);
        Assert.Equal(0, processes.InvocationCount);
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
            MetricIds.Select(metric => new MetricSample { Id = metric, Kind = "number", Value = 1 }).ToList();
    }
}
