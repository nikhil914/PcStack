namespace DeskPanel.Agent.Control;

public sealed class ActionRegistry
{
    private readonly Dictionary<string, Func<ActionArgs, ActionOutcome>> _actions = new(StringComparer.Ordinal);

    public ActionRegistry()
    {
        Register("media.playPause", _ => PcControls.MediaKey(MediaKey.PlayPause));
        Register("media.next", _ => PcControls.MediaKey(MediaKey.Next));
        Register("media.previous", _ => PcControls.MediaKey(MediaKey.Previous));
        Register("volume.up", _ => PcControls.MediaKey(MediaKey.VolumeUp));
        Register("volume.down", _ => PcControls.MediaKey(MediaKey.VolumeDown));
        Register("volume.mute", args => PcControls.SetSpeakerMute(args.Muted));
        Register("volume.set", args => args.Level is { } level
            ? PcControls.SetSpeakerVolume(level)
            : ActionOutcome.Fail("volume.set needs a level between 0 and 1."));
        Register("mic.mute", args => PcControls.SetMicMute(args.Muted));
        Register("display.brightness", args => args.Brightness is { } value
            ? PcControls.SetBrightness(value)
            : args.Delta is { } delta
                ? PcControls.ChangeBrightness((int)Math.Round(delta * 100))
                : ActionOutcome.Fail("display.brightness needs brightness (0-100) or delta (-1 to 1)."));
        Register("display.brightnessUp", _ => PcControls.ChangeBrightness(10));
        Register("display.brightnessDown", _ => PcControls.ChangeBrightness(-10));
    }

    public IReadOnlyCollection<string> ActionIds => _actions.Keys;

    public void Register(string actionId, Func<ActionArgs, ActionOutcome> handler) => _actions[actionId] = handler;

    public void Register(string actionId, Func<ActionArgs, bool> handler) =>
        _actions[actionId] = args => handler(args) ? ActionOutcome.Success : ActionOutcome.Fail("Action failed.");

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

        ActionOutcome outcome;
        try
        {
            outcome = handler(args);
        }
        catch (Exception ex)
        {
            outcome = ActionOutcome.Fail(ex.Message);
        }

        error = outcome.Error;
        return outcome.Ok;
    }
}

public readonly record struct ActionOutcome(bool Ok, string? Error)
{
    public static ActionOutcome Success => new(true, null);
    public static ActionOutcome Fail(string error) => new(false, error.Length > 256 ? error[..256] : error);
    public static ActionOutcome NotSupported => Fail("Not supported on this PC.");
}

public sealed class ActionArgs
{
    public double? Level { get; set; }
    public bool? Muted { get; set; }
    public double? Delta { get; set; }
    public int? Brightness { get; set; }
}
