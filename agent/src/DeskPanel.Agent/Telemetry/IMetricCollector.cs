namespace DeskPanel.Agent.Telemetry;

public enum CollectorPollMode
{
    Periodic,
    OnDemand
}

public interface IMetricCollector
{
    string CollectorId { get; }
    IReadOnlyCollection<string> MetricIds { get; }
    CollectorPollMode PollMode { get; }
    int InvocationCount { get; }
    IReadOnlyList<MetricSample> Sample();
}

public sealed class MetricSample
{
    public required string Id { get; init; }
    public required string Kind { get; init; }
    public object? Value { get; init; }
    public string? Unit { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public bool Available { get; init; } = true;
}

public abstract class MetricCollectorBase : IMetricCollector
{
    private int _invocations;

    public abstract string CollectorId { get; }
    public abstract IReadOnlyCollection<string> MetricIds { get; }
    public virtual CollectorPollMode PollMode => CollectorPollMode.Periodic;
    public int InvocationCount => _invocations;

    public IReadOnlyList<MetricSample> Sample()
    {
        Interlocked.Increment(ref _invocations);
        return SampleCore();
    }

    protected abstract IReadOnlyList<MetricSample> SampleCore();
}
