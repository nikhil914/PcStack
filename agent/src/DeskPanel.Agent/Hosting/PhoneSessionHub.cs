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
    private readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public PhoneSessionHub(SubscriptionScheduler scheduler, LayoutStore layouts, ActionRegistry? actions = null)
    {
        _scheduler = scheduler;
        _layouts = layouts;
        Actions = actions ?? new ActionRegistry();
    }

    public ActionRegistry Actions { get; }

    public int ActiveCount => _sessions.Count;

    public bool HasRecentHeartbeat(TimeSpan window)
    {
        var cutoff = DateTimeOffset.UtcNow - window;
        return _sessions.Values.Any(session => session.LastHeartbeat >= cutoff);
    }

    private readonly Dictionary<Guid, TaskCompletionSource<string>> _approvals = new();

    public void PublishApproval(Guid promptId, string source, string commandPreview)
    {
        _approvals[promptId] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var payload = new
        {
            type = "approvalPrompt",
            promptId,
            source,
            commandPreview,
            risk = "medium",
            timeoutSeconds = 30,
            supportsAlwaysAllow = source is "cursor" or "claude-code"
        };
        foreach (var session in _sessions.Values)
        {
            _ = session.SendAsync(payload, _json, CancellationToken.None);
        }
    }

    public async Task<string?> WaitForDecisionAsync(Guid promptId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!_approvals.TryGetValue(promptId, out var tcs))
        {
            return null;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        try
        {
            return await tcs.Task.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _approvals.Remove(promptId);
        }
    }

    public void ResolveApproval(Guid promptId, string decision)
    {
        if (_approvals.TryGetValue(promptId, out var tcs))
        {
            tcs.TrySetResult(decision);
        }
    }

    public async Task HandleAsync(WebSocket socket, string clientId, CancellationToken cancellationToken)
    {
        var session = new PhoneSession(socket, clientId);
        _sessions[clientId] = session;
        try
        {
            await session.SendAsync(new
            {
                type = "helloAck",
                protocolVersion = 1,
                agentDeviceId = Guid.Empty,
                agentVersion = "0.1.0",
                os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
                heartbeatIntervalMs = 2000
            }, _json, cancellationToken);

            await session.SendAsync(new
            {
                type = "layout",
                revision = _layouts.Revision,
                layout = JsonSerializer.Deserialize<JsonElement>(_layouts.Current.ToJsonString())
            }, _json, cancellationToken);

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

                    message.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                await HandleMessage(session, Encoding.UTF8.GetString(message.ToArray()), cancellationToken);
            }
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

        foreach (var session in _sessions.Values)
        {
            await session.SendAsync(frame, _json, cancellationToken);
            if (_scheduler.ActiveMetricIds().Overlaps(["processes.cpu", "processes.ram"]))
            {
                var collector = _scheduler.Collectors.OfType<ProcessCollector>().FirstOrDefault();
                if (collector?.LastFrame is { } processes)
                {
                    processes.Seq = frame.Seq;
                    processes.SampledAt = frame.SampledAt;
                    await session.SendAsync(processes, _json, cancellationToken);
                }
            }
        }
    }

    public async Task BroadcastLayoutAsync(CancellationToken cancellationToken)
    {
        var payload = new
        {
            type = "layout",
            revision = _layouts.Revision,
            layout = JsonSerializer.Deserialize<JsonElement>(_layouts.Current.ToJsonString())
        };
        foreach (var session in _sessions.Values)
        {
            await session.SendAsync(payload, _json, cancellationToken);
        }
    }

    private async Task HandleMessage(PhoneSession session, string json, CancellationToken cancellationToken)
    {
        using var document = JsonDocument.Parse(json);
        var type = document.RootElement.GetProperty("type").GetString();
        switch (type)
        {
            case "hello":
                session.LastHeartbeat = DateTimeOffset.UtcNow;
                break;
            case "heartbeat":
                session.LastHeartbeat = DateTimeOffset.UtcNow;
                break;
            case "subscribe":
                var metrics = document.RootElement.GetProperty("metricIds")
                    .EnumerateArray()
                    .Select(x => x.GetString()!)
                    .ToArray();
                _scheduler.Subscribe(session.ClientId, metrics);
                if (metrics.Contains("display.brightness"))
                {
                    var brightness = _scheduler.SampleOnDemand("display.brightness");
                    await session.SendAsync(new TelemetryFrame
                    {
                        Seq = 0,
                        SampledAt = DateTimeOffset.UtcNow,
                        Metrics = brightness
                    }, _json, cancellationToken);
                }
                break;
            case "action":
                var actionId = document.RootElement.GetProperty("actionId").GetString() ?? "";
                var ok = Actions.TryInvoke(actionId, new ActionArgs(), out var error);
                await session.SendAsync(new
                {
                    type = "actionResult",
                    requestId = document.RootElement.GetProperty("requestId").GetString(),
                    actionId,
                    ok,
                    error
                }, _json, cancellationToken);
                break;
            case "approvalDecision":
                ResolveApproval(
                    document.RootElement.GetProperty("promptId").GetGuid(),
                    document.RootElement.GetProperty("decision").GetString() ?? "deny");
                break;
        }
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
        public DateTimeOffset LastHeartbeat { get; set; }

        public async Task SendAsync(object payload, JsonSerializerOptions json, CancellationToken cancellationToken)
        {
            if (_socket.State != WebSocketState.Open)
            {
                return;
            }

            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, json);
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
