using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DeskPanel.Agent.Control;
using DeskPanel.Agent.Layout;
using DeskPanel.Agent.Telemetry;
using DeskPanel.Agent.Telemetry.Collectors;

namespace DeskPanel.Agent.Hosting;

public sealed class PhoneSessionHub
{
    private readonly ConcurrentDictionary<string, PhoneSession> _sessions = new();
    private readonly SubscriptionScheduler _scheduler;
    private readonly LayoutStore _layouts;
    private const int MaxMessageBytes = 64 * 1024;
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(2);
    private readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public PhoneSessionHub(SubscriptionScheduler scheduler, LayoutStore layouts, ActionRegistry? actions = null)
    {
        _scheduler = scheduler;
        _layouts = layouts;
        Actions = actions ?? new ActionRegistry();
    }

    public ActionRegistry Actions { get; }

    public int ActiveCount => _sessions.Count;

    /// <summary>This PC's pairing identity, sent to phones in helloAck.</summary>
    public Guid AgentDeviceId { get; set; }

    private Automation.WebhookStore? _webhooks;

    /// <summary>Pushes each new webhook value to the phones whose current page shows it.</summary>
    public Automation.WebhookStore? Webhooks
    {
        get => _webhooks;
        set
        {
            if (_webhooks is not null)
            {
                _webhooks.Changed -= OnWebhookChanged;
            }

            _webhooks = value;
            if (value is not null)
            {
                value.Changed += OnWebhookChanged;
            }
        }
    }

    private void OnWebhookChanged(string id, Automation.WebhookValue value)
    {
        var metricId = Automation.WebhookStore.MetricPrefix + id;
        var frame = new TelemetryFrame
        {
            Seq = 0,
            SampledAt = value.UpdatedAt,
            Metrics = [value.ToSample(metricId)]
        };
        _ = SendToAllAsync(frame, CancellationToken.None, session => _scheduler.IsSubscribed(session.ClientId, metricId));
    }

    public bool HasRecentHeartbeat(TimeSpan window)
    {
        var cutoff = DateTimeOffset.UtcNow - window;
        return _sessions.Values.Any(session => session.LastHeartbeat >= cutoff);
    }

    private static readonly HashSet<string> Decisions = new(StringComparer.Ordinal) { "allow", "deny", "alwaysAllow" };
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<string>> _approvals = new();

    /// <summary>Sends an approval prompt to every phone that has sent a heartbeat within the window.</summary>
    public void PublishApproval(Guid promptId, string source, string commandPreview, string risk, int timeoutSeconds, TimeSpan heartbeatWindow)
    {
        _approvals[promptId] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var payload = new
        {
            type = "approvalPrompt",
            promptId,
            source,
            commandPreview,
            risk,
            timeoutSeconds,
            supportsAlwaysAllow = source is "cursor" or "claude-code"
        };
        var cutoff = DateTimeOffset.UtcNow - heartbeatWindow;
        _ = SendToAllAsync(payload, CancellationToken.None, session => session.LastHeartbeat >= cutoff);
    }

    public async Task<string?> WaitForDecisionAsync(Guid promptId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!_approvals.TryGetValue(promptId, out var tcs))
        {
            return null;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        string? decision = null;
        try
        {
            decision = await tcs.Task.WaitAsync(linked.Token);
            return decision;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _approvals.TryRemove(promptId, out _);
            _ = SendToAllAsync(new { type = "approvalResolved", promptId, decision = decision ?? "timeout" }, CancellationToken.None);
        }
    }

    /// <summary>Accepts only the documented decisions; anything else is ignored and the prompt keeps waiting.</summary>
    public bool ResolveApproval(Guid promptId, string decision) =>
        Decisions.Contains(decision) &&
        _approvals.TryGetValue(promptId, out var tcs) &&
        tcs.TrySetResult(decision);

    public bool IsConnected(string tokenHash) => _sessions.Values.Any(s => s.TokenHash == tokenHash);

    /// <summary>Closes every live socket that authenticated with the given token.</summary>
    public void Disconnect(string tokenHash)
    {
        foreach (var session in _sessions.Values.Where(s => s.TokenHash == tokenHash).ToArray())
        {
            if (_sessions.TryRemove(session.ClientId, out _))
            {
                _scheduler.Unsubscribe(session.ClientId);
                session.Abort();
            }
        }
    }

    public async Task HandleAsync(WebSocket socket, string clientId, CancellationToken cancellationToken, string? tokenHash = null)
    {
        var session = new PhoneSession(socket, clientId) { TokenHash = tokenHash };
        _sessions[clientId] = session;
        try
        {
            await session.SendAsync(new
            {
                type = "helloAck",
                protocolVersion = 1,
                agentDeviceId = AgentDeviceId,
                agentVersion = AgentInfo.Version,
                os = AgentInfo.Os,
                heartbeatIntervalMs = 2000
            }, _json, cancellationToken);

            await session.SendAsync(LayoutPayload(), _json, cancellationToken);

            var buffer = new byte[16 * 1024];
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, cancellationToken);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cancellationToken);
                        return;
                    }

                    if (message.Length + result.Count > MaxMessageBytes)
                    {
                        await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "message too large", cancellationToken);
                        return;
                    }

                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                await HandleMessage(session, Encoding.UTF8.GetString(message.ToArray()), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
        }
        finally
        {
            _sessions.TryRemove(clientId, out _);
            _scheduler.Unsubscribe(clientId);
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    public async Task BroadcastTelemetryAsync(CancellationToken cancellationToken)
    {
        var frame = _scheduler.Tick();
        if (frame is null)
        {
            return;
        }

        object? processes = null;
        var active = _scheduler.ActiveMetricIds();
        if (active.Overlaps(["processes.cpu", "processes.ram"]))
        {
            var collector = _scheduler.Collectors.OfType<ProcessCollector>().FirstOrDefault();
            var sort = active.Contains("processes.cpu") ? "cpu" : "ram";
            if (collector?.Frame(sort) is { } last)
            {
                processes = new ProcessFrame
                {
                    Seq = frame.Seq,
                    SampledAt = frame.SampledAt,
                    Sort = last.Sort,
                    Processes = last.Processes
                };
            }
        }

        await SendToAllAsync(frame, cancellationToken);
        if (processes is not null)
        {
            await SendToAllAsync(processes, cancellationToken);
        }
    }

    public Task BroadcastLayoutAsync(CancellationToken cancellationToken) =>
        SendToAllAsync(LayoutPayload(), cancellationToken);

    private object LayoutPayload() => new
    {
        type = "layout",
        revision = _layouts.Revision,
        layout = JsonSerializer.Deserialize<JsonElement>(_layouts.Current.ToJsonString())
    };

    private async Task SendToAllAsync(object payload, CancellationToken cancellationToken, Func<PhoneSession, bool>? filter = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, _json);
        var sessions = _sessions.Values.Where(session => filter is null || filter(session)).ToArray();
        await Task.WhenAll(sessions.Select(session => SendOrDropAsync(session, bytes, cancellationToken)));
    }

    private async Task SendOrDropAsync(PhoneSession session, byte[] bytes, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);
        try
        {
            await session.SendAsync(bytes, timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (_sessions.TryRemove(session.ClientId, out _))
            {
                _scheduler.Unsubscribe(session.ClientId);
                session.Abort();
            }
        }
    }

    private async Task HandleMessage(PhoneSession session, string json, CancellationToken cancellationToken)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !TryGetString(root, "type", out var type))
            {
                return;
            }

            switch (type)
            {
                case "hello":
                case "heartbeat":
                    session.LastHeartbeat = DateTimeOffset.UtcNow;
                    break;
                case "subscribe":
                    if (!root.TryGetProperty("metricIds", out var ids) || ids.ValueKind != JsonValueKind.Array)
                    {
                        return;
                    }

                    var metrics = ids.EnumerateArray()
                        .Where(x => x.ValueKind == JsonValueKind.String)
                        .Select(x => x.GetString()!)
                        .Distinct(StringComparer.Ordinal)
                        .Take(64)
                        .ToArray();
                    _scheduler.Subscribe(session.ClientId, metrics);
                    var immediate = new List<MetricSample>();
                    if (metrics.Contains("display.brightness"))
                    {
                        immediate.AddRange(_scheduler.SampleOnDemand("display.brightness"));
                    }

                    if (_webhooks is not null)
                    {
                        immediate.AddRange(metrics.Select(_webhooks.Sample).OfType<MetricSample>());
                    }

                    if (immediate.Count > 0)
                    {
                        await session.SendAsync(new TelemetryFrame
                        {
                            Seq = 0,
                            SampledAt = DateTimeOffset.UtcNow,
                            Metrics = immediate
                        }, _json, cancellationToken);
                    }

                    break;
                case "action":
                    if (!TryGetString(root, "actionId", out var actionId))
                    {
                        return;
                    }

                    TryGetString(root, "requestId", out var requestId);
                    var ok = Actions.TryInvoke(actionId, ReadArgs(root), out var error);
                    await session.SendAsync(new
                    {
                        type = "actionResult",
                        requestId,
                        actionId,
                        ok,
                        error
                    }, _json, cancellationToken);
                    break;
                case "approvalDecision":
                    if (root.TryGetProperty("promptId", out var prompt) &&
                        prompt.ValueKind == JsonValueKind.String &&
                        prompt.TryGetGuid(out var promptId) &&
                        TryGetString(root, "decision", out var decision))
                    {
                        ResolveApproval(promptId, decision);
                    }

                    break;
            }
        }
    }

    private static ActionArgs ReadArgs(JsonElement root)
    {
        var args = new ActionArgs();
        if (!root.TryGetProperty("args", out var element) || element.ValueKind != JsonValueKind.Object)
        {
            return args;
        }

        if (element.TryGetProperty("level", out var level) && level.TryGetDouble(out var l) && l is >= 0 and <= 1)
        {
            args.Level = l;
        }

        if (element.TryGetProperty("delta", out var delta) && delta.TryGetDouble(out var d) && d is >= -1 and <= 1)
        {
            args.Delta = d;
        }

        if (element.TryGetProperty("brightness", out var brightness) && brightness.TryGetInt32(out var b) && b is >= 0 and <= 100)
        {
            args.Brightness = b;
        }

        if (element.TryGetProperty("muted", out var muted) && muted.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            args.Muted = muted.GetBoolean();
        }

        return args;
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString() ?? "";
            return true;
        }

        value = "";
        return false;
    }

    private sealed class PhoneSession
    {
        private readonly WebSocket _socket;
        private readonly SemaphoreSlim _send = new(1, 1);

        public PhoneSession(WebSocket socket, string clientId)
        {
            _socket = socket;
            ClientId = clientId;
            LastHeartbeat = DateTimeOffset.UtcNow;
        }

        public string ClientId { get; }
        public string? TokenHash { get; init; }
        public DateTimeOffset LastHeartbeat { get; set; }

        public Task SendAsync(object payload, JsonSerializerOptions json, CancellationToken cancellationToken) =>
            SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload, json), cancellationToken);

        public void Abort() => _socket.Abort();

        public async Task SendAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            if (_socket.State != WebSocketState.Open)
            {
                throw new WebSocketException(WebSocketError.InvalidState);
            }

            await _send.WaitAsync(cancellationToken);
            try
            {
                await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
            }
            finally
            {
                _send.Release();
            }
        }
    }
}
