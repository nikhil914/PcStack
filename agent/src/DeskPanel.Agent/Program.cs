using DeskPanel.Agent;
using DeskPanel.Agent.Hosting;
using DeskPanel.Protocol;

if (args.Contains("--validate-protocol", StringComparer.OrdinalIgnoreCase))
{
    var protocolRoot = ProtocolPaths.FindProtocolRoot();
    var validator = new SchemaValidator(protocolRoot);
    var layoutPath = Path.Combine(protocolRoot, "examples", "layout.default.json");
    var outcome = validator.ValidateFile("https://deskpanel.local/schemas/layout.schema.json", layoutPath);
    if (!outcome.IsValid)
    {
        foreach (var error in outcome.Errors)
        {
            Console.Error.WriteLine(error);
        }

        return 1;
    }

    Console.WriteLine("Default layout matches the protocol schema.");
    return 0;
}

var options = new AgentOptions();
if (args.Contains("--no-tray", StringComparer.OrdinalIgnoreCase))
{
    options.EnableTray = false;
}

if (args.Contains("--no-mdns", StringComparer.OrdinalIgnoreCase))
{
    options.EnableMdns = false;
}

await using var agent = new AgentApplication(options);
await agent.StartAsync();
Console.WriteLine($"DeskPanel agent listening on http://127.0.0.1:{options.LoopbackPort} and https://0.0.0.0:{options.LanPort}");
Console.WriteLine($"Certificate SHA-256 {agent.Identity.CertSha256}");

#if WINDOWS
if (options.EnableTray && Environment.UserInteractive)
{
    TrayHost.Run(agent);
    return 0;
}
#endif

var exit = new TaskCompletionSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    exit.TrySetResult();
};
await exit.Task;
return 0;
