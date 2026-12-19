using DeskPanel.Agent.Hosting;

namespace DeskPanel.Agent.Hooks;

public sealed class HookService
{
    private readonly PhoneSessionHub _hub;
    private readonly TimeSpan _heartbeatWindow;
    private readonly TimeSpan _timeout;

    public HookService(PhoneSessionHub hub, TimeSpan? heartbeatWindow = null, TimeSpan? timeout = null)
    {
        _hub = hub;
        _heartbeatWindow = heartbeatWindow ?? TimeSpan.FromSeconds(5);
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    public async Task<HookResponse> HandleAsync(string source, string commandPreview, CancellationToken cancellationToken)
    {
        if (!_hub.HasRecentHeartbeat(_heartbeatWindow))
        {
            return HookResponse.CreateFailOpen("noPhone");
        }

        var promptId = Guid.NewGuid();
        _hub.PublishApproval(promptId, source, commandPreview);
        var decision = await _hub.WaitForDecisionAsync(promptId, _timeout, cancellationToken);
        if (decision is null)
        {
            return HookResponse.CreateFailOpen("timeout");
        }

        return new HookResponse
        {
            RoutedToPhone = true,
            FailOpen = false,
            Decision = decision,
            Permission = decision == "deny" ? "deny" : "allow"
        };
    }
}

public sealed class HookResponse
{
    public bool RoutedToPhone { get; init; }
    public bool FailOpen { get; init; }
    public string Decision { get; init; } = "";
    public string? Permission { get; init; }

    public static HookResponse CreateFailOpen(string decision) => new()
    {
        RoutedToPhone = false,
        FailOpen = true,
        Decision = decision,
        Permission = null
    };
}
