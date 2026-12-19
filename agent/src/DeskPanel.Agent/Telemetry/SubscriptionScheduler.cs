namespace DeskPanel.Agent.Telemetry;

public sealed class SubscriptionScheduler
{
    private readonly IReadOnlyList<IMetricCollector> _collectors;
    private readonly Dictionary<string, HashSet<string>> _subscriptions = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private long _sequence;

    public SubscriptionScheduler(IEnumerable<IMetricCollector> collectors)
    {
        _collectors = collectors.ToList();
    }

    public IReadOnlyList<IMetricCollector> Collectors => _collectors;

    public void Subscribe(string clientId, IEnumerable<string> metricIds)
    {
        lock (_gate)
        {
            _subscriptions[clientId] = new HashSet<string>(metricIds, StringComparer.Ordinal);
        }
    }

    public void Unsubscribe(string clientId)
    {
        lock (_gate)
        {
            _subscriptions.Remove(clientId);
        }
    }

    public bool IsSubscribed(string clientId, string metricId)
    {
        lock (_gate)
        {
            return _subscriptions.TryGetValue(clientId, out var ids) && ids.Contains(metricId);
        }
    }

    public IReadOnlySet<string> ActiveMetricIds()
    {
        lock (_gate)
        {
            return _subscriptions.Values.SelectMany(x => x).ToHashSet(StringComparer.Ordinal);
        }
    }

    public TelemetryFrame? Tick()
    {
        var active = ActiveMetricIds();
        if (active.Count == 0)
        {
            return null;
        }

        var samples = new List<MetricSample>();
        foreach (var collector in _collectors)
        {
            if (collector.PollMode != CollectorPollMode.Periodic)
            {
                continue;
            }

            if (!collector.MetricIds.Any(active.Contains))
            {
                continue;
            }

            samples.AddRange(collector.Sample().Where(sample => active.Contains(sample.Id)));
        }

        return new TelemetryFrame
        {
            Seq = Interlocked.Increment(ref _sequence),
            SampledAt = DateTimeOffset.UtcNow,
            Metrics = samples
        };
    }

    public IReadOnlyList<MetricSample> SampleOnDemand(string metricId)
    {
        var collector = _collectors.FirstOrDefault(c => c.MetricIds.Contains(metricId));
        return collector is null ? [] : collector.Sample();
    }
}

public sealed class TelemetryFrame
{
    public string Type { get; init; } = "telemetry";
    public long Seq { get; init; }
    public DateTimeOffset SampledAt { get; init; }
    public IReadOnlyList<MetricSample> Metrics { get; init; } = [];
}
