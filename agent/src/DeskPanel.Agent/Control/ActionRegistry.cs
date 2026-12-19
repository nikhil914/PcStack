namespace DeskPanel.Agent.Control;

public sealed class ActionRegistry
{
    private readonly Dictionary<string, Func<ActionArgs, bool>> _actions = new(StringComparer.Ordinal);

    public ActionRegistry()
    {
        Register("media.playPause", _ => true);
        Register("media.next", _ => true);
        Register("media.previous", _ => true);
        Register("mic.mute", _ => true);
        Register("agent.allow", _ => true);
        Register("agent.deny", _ => true);
    }

    public void Register(string actionId, Func<ActionArgs, bool> handler) => _actions[actionId] = handler;

    public bool TryInvoke(string actionId, ActionArgs args, out string? error)
    {
        if (actionId.Contains("..", StringComparison.Ordinal) ||
            actionId.Contains('/', StringComparison.Ordinal) ||
            actionId.Contains('\\', StringComparison.Ordinal) ||
            actionId.Contains(' ', StringComparison.Ordinal))
        {
            error = "Action IDs cannot contain paths or commands.";
            return false;
        }

        if (!_actions.TryGetValue(actionId, out var handler))
        {
            error = "Unknown actionId.";
            return false;
        }

        error = null;
        return handler(args);
    }
}

public sealed class ActionArgs
{
    public double? Level { get; set; }
    public bool? Muted { get; set; }
    public int? Brightness { get; set; }
}
