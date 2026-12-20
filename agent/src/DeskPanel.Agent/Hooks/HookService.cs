using System.Collections.Concurrent;
using DeskPanel.Agent.Hosting;

namespace DeskPanel.Agent.Hooks;

public sealed class HookService
{
    private static readonly string[] HighRiskMarkers =
    [
        "rm -rf", "rm -fr", "rmdir /s", "del /s", "del /q", "remove-item", "format ", "mkfs", "dd if=",
        "git push --force", "git push -f", "git reset --hard", "git clean -fd", "drop table", "drop database",
        "curl ", "wget ", "invoke-webrequest", "iwr ", "| sh", "| bash", "| iex", "chmod -r", "chown -r", "shutdown", "reg delete"
    ];

    private static readonly string[] LowRiskPrefixes =
    [
        "ls", "dir", "pwd", "cat ", "type ", "echo ", "git status", "git diff", "git log", "npm test", "dotnet test",
        "./gradlew test", "gradlew test"
    ];

    private readonly PhoneSessionHub _hub;
    private readonly TimeSpan _heartbeatWindow;
    private readonly TimeSpan _timeout;
    private readonly ConcurrentDictionary<string, byte> _alwaysAllowed = new(StringComparer.Ordinal);

    public HookService(PhoneSessionHub hub, TimeSpan? heartbeatWindow = null, TimeSpan? timeout = null)
    {
        _hub = hub;
        _heartbeatWindow = heartbeatWindow ?? TimeSpan.FromSeconds(5);
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
    }

    public async Task<HookResponse> HandleAsync(string source, string commandPreview, CancellationToken cancellationToken)
    {
        var preview = Trim(commandPreview);
        if (preview.Length == 0)
        {
            return HookResponse.CreateFailOpen("noPhone");
        }

        if (_alwaysAllowed.ContainsKey(Key(source, preview)))
        {
            return HookResponse.Decided("alwaysAllow");
        }

        if (!_hub.HasRecentHeartbeat(_heartbeatWindow))
        {
            return HookResponse.CreateFailOpen("noPhone");
        }

        var promptId = Guid.NewGuid();
        _hub.PublishApproval(promptId, source, preview, Risk(preview), (int)_timeout.TotalSeconds, _heartbeatWindow);
        var decision = await _hub.WaitForDecisionAsync(promptId, _timeout, cancellationToken);
        if (decision is null)
        {
            return HookResponse.CreateFailOpen("timeout");
        }

        if (decision == "alwaysAllow")
        {
            _alwaysAllowed[Key(source, preview)] = 0;
        }

        return HookResponse.Decided(decision);
    }

    public static string Risk(string preview)
    {
        var lower = preview.ToLowerInvariant();
        if (HighRiskMarkers.Any(lower.Contains))
        {
            return "high";
        }

        return LowRiskPrefixes.Any(prefix => lower == prefix.Trim() || lower.StartsWith(prefix, StringComparison.Ordinal))
            ? "low"
            : "medium";
    }

    private static string Key(string source, string preview) => source + "\n" + preview;

    private static string Trim(string preview)
    {
        var clean = preview.Trim();
        return clean.Length > 2000 ? clean[..2000] : clean;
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

    public static HookResponse Decided(string decision) => new()
    {
        RoutedToPhone = true,
        FailOpen = false,
        Decision = decision,
        Permission = decision == "deny" ? "deny" : "allow"
    };
}
