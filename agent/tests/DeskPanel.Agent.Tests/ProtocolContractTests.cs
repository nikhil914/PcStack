using System.Text.Json.Nodes;
using DeskPanel.Protocol;

namespace DeskPanel.Agent.Tests;

public sealed class ProtocolContractTests
{
    private readonly string _protocolRoot = ProtocolPaths.FindProtocolRoot();
    private readonly SchemaValidator _validator;

    public ProtocolContractTests()
    {
        _validator = new SchemaValidator(_protocolRoot);
    }

    [Theory]
    [InlineData("https://deskpanel.local/schemas/layout.schema.json", "layout.default.json")]
    [InlineData("https://deskpanel.local/schemas/subscription.schema.json", "subscription.home.json")]
    [InlineData("https://deskpanel.local/schemas/action.schema.json", "action.media.json")]
    [InlineData("https://deskpanel.local/schemas/webhook.schema.json", "webhook.tile.json")]
    [InlineData("https://deskpanel.local/schemas/pairing.schema.json#/$defs/qrPayload", "pairing.qr.json")]
    [InlineData("https://deskpanel.local/schemas/pairing.schema.json#/$defs/pairStartRequest", "pairing.start-request.json")]
    [InlineData("https://deskpanel.local/schemas/pairing.schema.json#/$defs/pairStartResponse", "pairing.start-response.json")]
    [InlineData("https://deskpanel.local/schemas/telemetry.schema.json#/$defs/telemetryFrame", "telemetry.frame.json")]
    [InlineData("https://deskpanel.local/schemas/telemetry.schema.json#/$defs/processFrame", "processes.cpu.json")]
    [InlineData("https://deskpanel.local/schemas/hook.schema.json#/$defs/approvalPrompt", "hook.prompt.json")]
    [InlineData("https://deskpanel.local/schemas/websocket.schema.json#/$defs/clientHello", "websocket.hello.json")]
    public void Examples_match_schemas(string schemaId, string example)
    {
        var outcome = _validator.ValidateFile(schemaId, ExamplePath(example));
        Assert.True(outcome.IsValid, string.Join(Environment.NewLine, outcome.Errors));
    }

    [Fact]
    public void Default_layout_fits_the_twelve_by_six_grid()
    {
        var layout = JsonNode.Parse(File.ReadAllText(ExamplePath("layout.default.json")))!;
        Assert.Empty(LayoutGrid.FindProblems(layout));
    }

    [Fact]
    public void Action_schema_rejects_command_injection()
    {
        var node = JsonNode.Parse(
            """
            {
              "type": "action",
              "requestId": "dddddddd-dddd-4ddd-8ddd-dddddddddddd",
              "actionId": "macro.launch",
              "command": "calc.exe"
            }
            """)!;
        var outcome = _validator.Validate("https://deskpanel.local/schemas/action.schema.json", node);
        Assert.False(outcome.IsValid);
    }

    private string ExamplePath(string name)
    {
        var repoExample = Path.Combine(_protocolRoot, "examples", name);
        if (File.Exists(repoExample))
        {
            return repoExample;
        }

        return Path.Combine(AppContext.BaseDirectory, "examples", name);
    }
}
