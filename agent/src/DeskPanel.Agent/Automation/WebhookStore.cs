using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskPanel.Agent.Telemetry;

namespace DeskPanel.Agent.Automation;

public enum WebhookPutResult
{
    Stored,
    InvalidId,
    InvalidValue,
    Full
}

/// <summary>Latest value posted to each webhook id. Phones show it on tiles whose config names that id.</summary>
public sealed partial class WebhookStore
{
    public const int MaxWebhooks = 64;
    public const string MetricPrefix = "webhook.";
    private readonly ConcurrentDictionary<string, WebhookValue> _values = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>Raised after a value is stored, with the webhook id.</summary>
    public event Action<string, WebhookValue>? Changed;

    public static bool IsValidId(string id) => IdPattern().IsMatch(id);

    public WebhookPutResult Put(string id, WebhookValue value)
    {
        if (!IsValidId(id))
        {
            return WebhookPutResult.InvalidId;
        }

        if (!value.IsValid())
        {
            return WebhookPutResult.InvalidValue;
        }

        lock (_gate)
        {
            if (!_values.ContainsKey(id) && _values.Count >= MaxWebhooks)
            {
                return WebhookPutResult.Full;
            }

            value.UpdatedAt = DateTimeOffset.UtcNow;
            _values[id] = value;
        }

        Changed?.Invoke(id, value);
        return WebhookPutResult.Stored;
    }

    public bool TryGet(string id, out WebhookValue value) => _values.TryGetValue(id, out value!);

    /// <summary>The metric sample a phone receives for <c>webhook.&lt;id&gt;</c>, or null for an unknown id.</summary>
    public MetricSample? Sample(string metricId)
    {
        if (!metricId.StartsWith(MetricPrefix, StringComparison.Ordinal) ||
            !_values.TryGetValue(metricId[MetricPrefix.Length..], out var value))
        {
            return null;
        }

        return value.ToSample(metricId);
    }

    [GeneratedRegex("^[a-z0-9]{1,32}$")]
    private static partial Regex IdPattern();
}

public sealed class WebhookValue
{
    public object? TileValue { get; set; }
    public string? Unit { get; set; }
    public string? PageId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    internal bool IsValid()
    {
        if (Unit is { Length: > 16 })
        {
            return false;
        }

        return TileValue switch
        {
            null => true,
            JsonElement { ValueKind: JsonValueKind.String } s => s.GetString()!.Length <= 128,
            JsonElement { ValueKind: JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False } => true,
            JsonElement => false,
            string s => s.Length <= 128,
            double or int or long or bool => true,
            _ => false
        };
    }

    internal MetricSample ToSample(string metricId)
    {
        object? value = TileValue switch
        {
            JsonElement { ValueKind: JsonValueKind.String } s => s.GetString(),
            JsonElement { ValueKind: JsonValueKind.Number } n => n.GetDouble(),
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            JsonElement => null,
            var other => other
        };
        var kind = value switch
        {
            bool => "boolean",
            double or int or long => "number",
            _ => "text"
        };
        return new MetricSample { Id = metricId, Kind = kind, Value = value, Unit = Unit, Available = value is not null };
    }
}
