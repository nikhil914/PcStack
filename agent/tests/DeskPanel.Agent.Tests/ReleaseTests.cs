using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskPanel.Agent.Hosting;

namespace DeskPanel.Agent.Tests;

public sealed class ReleaseTests : IAsyncLifetime
{
    private const int LoopbackPort = 18845;
    private const int LanPort = 18846;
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
    public async Task Health_reports_the_version_from_the_version_file()
    {
        var expected = File.ReadAllText(Path.Combine(RepoRoot(), "VERSION")).Trim();
        Assert.Equal(expected, AgentInfo.Version);
        var health = await _loopback!.GetFromJsonAsync<JsonElement>("/api/v1/health");
        Assert.Equal(expected, health.GetProperty("agentVersion").GetString());
    }

    [Fact]
    public void Phones_are_told_the_real_agent_id()
    {
        Assert.NotEqual(Guid.Empty, _agent!.Hub.AgentDeviceId);
        Assert.Equal(_agent.Identity.DeviceId, _agent.Hub.AgentDeviceId);
    }

    [Fact]
    public async Task Saving_an_older_layout_revision_is_a_conflict()
    {
        var current = JsonNode.Parse(await _loopback!.GetStringAsync("/api/v1/layout"))!;
        var revision = current["revision"]!.GetValue<int>();

        current["revision"] = revision + 1;
        var first = await Put(current);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // A second editor tab still holding the old revision.
        var stale = await Put(current);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var body = await stale.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(revision + 1, body.GetProperty("revision").GetInt32());
    }

    private Task<HttpResponseMessage> Put(JsonNode layout) =>
        _loopback!.PutAsync("/api/v1/layout", new StringContent(layout.ToJsonString(), Encoding.UTF8, "application/json"));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VERSION")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("VERSION file not found above the test output.");
    }
}
