using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskPanel.Agent.Hooks;
using DeskPanel.Agent.Hosting;
using DeskPanel.Protocol;

namespace DeskPanel.Agent.Tests;

public sealed class ApprovalHookTests : IAsyncLifetime
{
    private const int LoopbackPort = 18825;
    private const int LanPort = 18826;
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
        _loopback = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{LoopbackPort}"), Timeout = TimeSpan.FromSeconds(60) };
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
    [InlineData("allow", "allow")]
    [InlineData("deny", "deny")]
    public async Task Claude_code_gets_the_phone_decision_in_its_own_format(string answer, string expected)
    {
        using var phone = await ConnectPhoneAsync();
        var call = _loopback!.PostAsJsonAsync("/api/v1/hooks/claude-code", new
        {
            hook_event_name = "PreToolUse",
            tool_name = "Bash",
            tool_input = new { command = "npm test" },
            cwd = "/work"
        });

        var prompt = await ReadUntilTypeAsync(phone, "approvalPrompt");
        Assert.Equal("npm test", prompt.GetProperty("commandPreview").GetString());
        await AnswerAsync(phone, prompt, answer);

        var response = await call;
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var output = body.GetProperty("hookSpecificOutput");
        Assert.Equal("PreToolUse", output.GetProperty("hookEventName").GetString());
        Assert.Equal(expected, output.GetProperty("permissionDecision").GetString());
    }

    [Fact]
    public async Task Cursor_gets_permission_and_an_unknown_answer_is_never_allow()
    {
        using var phone = await ConnectPhoneAsync();
        var call = _loopback!.PostAsJsonAsync("/api/v1/hooks/cursor", new
        {
            hook_event_name = "beforeShellExecution",
            command = "rm -rf build",
            cwd = "/work"
        });

        var prompt = await ReadUntilTypeAsync(phone, "approvalPrompt");
        Assert.Equal("high", prompt.GetProperty("risk").GetString());
        await AnswerAsync(phone, prompt, "allowed");
        await Task.Delay(300);
        await AnswerAsync(phone, prompt, "deny");

        var body = await (await call).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("deny", body.GetProperty("permission").GetString());
    }

    [Fact]
    public async Task No_phone_means_no_opinion_right_away()
    {
        var started = DateTime.UtcNow;
        var claude = await _loopback!.PostAsJsonAsync("/api/v1/hooks/claude-code", new { tool_name = "Bash", tool_input = new { command = "ls" } });
        Assert.Equal(HttpStatusCode.OK, claude.StatusCode);
        Assert.Equal("", await claude.Content.ReadAsStringAsync());

        var cursor = await _loopback!.PostAsJsonAsync("/api/v1/hooks/cursor", new { command = "ls" });
        Assert.Equal("{}", (await cursor.Content.ReadAsStringAsync()).Trim());
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Unknown_sources_are_rejected()
    {
        var response = await _loopback!.PostAsJsonAsync("/api/v1/hooks/somebody", new { commandPreview = "ls" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Always_allow_skips_the_phone_for_the_same_command()
    {
        using var phone = await ConnectPhoneAsync();
        var first = _loopback!.PostAsJsonAsync("/api/v1/hooks/cursor", new { command = "npm run lint" });
        var prompt = await ReadUntilTypeAsync(phone, "approvalPrompt");
        await AnswerAsync(phone, prompt, "alwaysAllow");
        Assert.Equal("allow", (await (await first).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("permission").GetString());

        var second = await _loopback!.PostAsJsonAsync("/api/v1/hooks/cursor", new { command = "npm run lint" });
        Assert.Equal("allow", (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("permission").GetString());
    }

    [Fact]
    public async Task Unanswered_prompts_time_out_and_tell_the_phone()
    {
        var scheduler = new DeskPanel.Agent.Telemetry.SubscriptionScheduler([]);
        var layouts = new DeskPanel.Agent.Layout.LayoutStore(Path.Combine(_dataDir, "hub"), new SchemaValidator(ProtocolPaths.FindProtocolRoot()));
        var hub = new PhoneSessionHub(scheduler, layouts);
        var id = Guid.NewGuid();
        hub.PublishApproval(id, "cursor", "ls", "low", 1, TimeSpan.FromSeconds(5));
        Assert.Null(await hub.WaitForDecisionAsync(id, TimeSpan.FromMilliseconds(50), CancellationToken.None));
        Assert.False(hub.ResolveApproval(id, "allow"));
    }

    [Fact]
    public async Task Prompts_sent_to_phones_match_the_protocol_schema()
    {
        using var phone = await ConnectPhoneAsync();
        var call = _loopback!.PostAsJsonAsync("/api/v1/hooks/claude-code", new { tool_name = "Edit", tool_input = new { file_path = "a.txt" } });
        var prompt = await ReadUntilTypeAsync(phone, "approvalPrompt");
        var validator = new SchemaValidator(ProtocolPaths.FindProtocolRoot());
        var outcome = validator.Validate("https://deskpanel.local/schemas/hook.schema.json#/$defs/approvalPrompt", JsonNode.Parse(prompt.GetRawText())!);
        Assert.True(outcome.IsValid, string.Join(Environment.NewLine, outcome.Errors));
        await AnswerAsync(phone, prompt, "deny");
        await call;
    }

    [Fact]
    public void Previews_come_from_each_tool_payload()
    {
        Assert.Equal("git status", HookAdapters.Preview(JsonNode.Parse("{\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"git status\"}}")!.AsObject()));
        Assert.Equal("dir", HookAdapters.Preview(JsonNode.Parse("{\"command\":\"dir\"}")!.AsObject()));
        Assert.Equal("Write {\"file_path\":\"a.txt\"}", HookAdapters.Preview(JsonNode.Parse("{\"tool_name\":\"Write\",\"tool_input\":{\"file_path\":\"a.txt\"}}")!.AsObject()));
        Assert.Equal("npm test", HookAdapters.Preview(JsonNode.Parse("{\"source\":\"opencode\",\"commandPreview\":\"npm test\"}")!.AsObject()));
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
        await SendAsync(socket, JsonSerializer.Serialize(new { type = "heartbeat", seq = 1, sentAt = DateTimeOffset.UtcNow }));
        await Task.Delay(200);
        return socket;
    }

    private static Task AnswerAsync(ClientWebSocket socket, JsonElement prompt, string decision) =>
        SendAsync(socket, JsonSerializer.Serialize(new
        {
            type = "approvalDecision",
            promptId = prompt.GetProperty("promptId").GetString(),
            decision
        }));

    private static Task SendAsync(ClientWebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonElement> ReadUntilTypeAsync(ClientWebSocket socket, string type)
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
            if (root.TryGetProperty("type", out var t) && t.GetString() == type)
            {
                return root.Clone();
            }
        }
    }
}
