namespace DeskPanel.Agent.Automation;

public sealed class RuleEngine
{
    public string? Evaluate(bool approvalWaiting, bool mediaActive, bool micActive)
    {
        if (approvalWaiting) return "home";
        if (micActive) return "home";
        if (mediaActive) return "home";
        return null;
    }
}
