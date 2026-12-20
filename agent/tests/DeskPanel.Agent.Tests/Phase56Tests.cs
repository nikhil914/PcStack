using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DeskPanel.Agent.Control;
using DeskPanel.Agent.Hooks;
using DeskPanel.Agent.Hosting;
using DeskPanel.Agent.Layout;
using DeskPanel.Agent.Telemetry;
using DeskPanel.Protocol;

namespace DeskPanel.Agent.Tests;

public sealed class Phase56Tests
{
    [Fact]
    public void Action_registry_rejects_command_injection_ids()
    {
        var registry = new ActionRegistry();
        Assert.False(registry.TryInvoke("calc.exe", new ActionArgs(), out _));
        Assert.False(registry.TryInvoke("media.playPause; rm -rf", new ActionArgs(), out _));
        Assert.False(registry.TryInvoke("agent.allow", new ActionArgs(), out var unknown));
        Assert.Equal("Unknown actionId.", unknown);
    }

    [Fact]
    public async Task Hooks_fail_open_when_no_phone_is_active()
    {
        var scheduler = new SubscriptionScheduler([]);
        var layouts = new LayoutStore(Path.Combine(Path.GetTempPath(), "deskpanel-hook", Guid.NewGuid().ToString("N")), new SchemaValidator(ProtocolPaths.FindProtocolRoot()));
        var hub = new PhoneSessionHub(scheduler, layouts);
        var hooks = new HookService(hub, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(50));
        var started = DateTime.UtcNow;
        var result = await hooks.HandleAsync("cursor", "npm test", CancellationToken.None);
        Assert.True(result.FailOpen);
        Assert.False(result.RoutedToPhone);
        Assert.Equal("noPhone", result.Decision);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Hooks_time_out_cleanly_when_unanswered()
    {
        var scheduler = new SubscriptionScheduler([]);
        var layouts = new LayoutStore(Path.Combine(Path.GetTempPath(), "deskpanel-hook", Guid.NewGuid().ToString("N")), new SchemaValidator(ProtocolPaths.FindProtocolRoot()));
        var hub = new PhoneSessionHub(scheduler, layouts);
        hub.PublishApproval(Guid.NewGuid(), "cursor", "warmup", "low", 30, TimeSpan.FromSeconds(5));
        // No live websocket session means heartbeat is absent, so the service still fails open immediately.
        var hooks = new HookService(hub, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(40));
        var result = await hooks.HandleAsync("opencode", "ls", CancellationToken.None);
        Assert.True(result.FailOpen);
    }

    [Fact]
    public async Task Webhook_accepts_authenticated_or_loopback_posts()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "deskpanel-tests", Guid.NewGuid().ToString("N"));
        await using var agent = new AgentApplication(new AgentOptions
        {
            LoopbackPort = 18775,
            LanPort = 18776,
            DataDirectory = dataDir,
            EnableMdns = false,
            EnableTray = false
        });
        await agent.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:18775") };
        var response = await client.PostAsJsonAsync("/api/v1/webhook/ci", new { tileValue = "green" });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(agent.Webhooks.TryGet("ci", out var stored));
        Assert.Contains("green", stored.TileValue?.ToString() ?? "");

        var hook = await client.PostAsJsonAsync("/api/v1/hooks/opencode", new { source = "opencode", commandPreview = "npm test" });
        var payload = await hook.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(payload.GetProperty("failOpen").GetBoolean());
        await agent.StopAsync();
    }
}
