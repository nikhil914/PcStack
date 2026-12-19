using System.Collections.Concurrent;

namespace DeskPanel.Agent.Automation;

public sealed class WebhookStore
{
    private readonly ConcurrentDictionary<string, WebhookValue> _values = new(StringComparer.Ordinal);

    public void Put(string id, WebhookValue value) => _values[id] = value;

    public bool TryGet(string id, out WebhookValue value) => _values.TryGetValue(id, out value!);
}

public sealed class WebhookValue
{
    public object? TileValue { get; set; }
    public string? Unit { get; set; }
    public string? PageId { get; set; }
}
