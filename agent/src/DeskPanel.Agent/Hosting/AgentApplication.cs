using System.Net;
using System.Security.Authentication;
using System.Text.Json;
using DeskPanel.Agent.Automation;
using DeskPanel.Agent.Control;
using DeskPanel.Agent.Discovery;
using DeskPanel.Agent.Hooks;
using DeskPanel.Agent.Layout;
using DeskPanel.Agent.Pairing;
using DeskPanel.Agent.Security;
using DeskPanel.Agent.Telemetry;
using DeskPanel.Agent.Telemetry.Collectors;
using DeskPanel.Protocol;
using QRCoder;

namespace DeskPanel.Agent.Hosting;

public sealed class AgentApplication : IAsyncDisposable
{
    private readonly AgentOptions _options;
    private readonly WebApplication _app;
    private readonly MdnsBroadcaster? _mdns;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _telemetryLoop;

    public AgentApplication(AgentOptions options)
    {
        _options = options;
        Directory.CreateDirectory(options.DataDirectory);

        var identity = new IdentityStore(options.DataDirectory).LoadOrCreate();
        var tokens = new TokenStore(options.DataDirectory);
        var pairing = new PairingService(identity, tokens, options.LanPort);
        var protocolRoot = ProtocolPaths.FindProtocolRoot();
        var validator = new SchemaValidator(protocolRoot);
        var layouts = new LayoutStore(options.DataDirectory, validator);
        var scheduler = new SubscriptionScheduler(CollectorCatalog.CreateDefault());
        var actions = new ActionRegistry();
        var hub = new PhoneSessionHub(scheduler, layouts, actions);
        var hooks = new HookService(hub);
        var webhooks = new WebhookStore();
        hub.Webhooks = webhooks;
        hub.AgentDeviceId = identity.DeviceId;

        Identity = identity;
        Pairing = pairing;
        Scheduler = scheduler;
        Hub = hub;
        Layouts = layouts;
        Tokens = tokens;
        Hooks = hooks;
        Webhooks = webhooks;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, options.LoopbackPort);
            if (options.EnableLan)
            {
                kestrel.Listen(IPAddress.Any, options.LanPort, listen =>
                {
                    listen.UseHttps(https =>
                    {
                        https.ServerCertificate = identity.Certificate;
                        https.SslProtocols = SslProtocols.Tls13 | SslProtocols.Tls12;
                    });
                });
            }
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();

        _app = builder.Build();
        _app.UseWebSockets();
        _app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;
                headers.XContentTypeOptions = "nosniff";
                headers.XFrameOptions = "DENY";
                headers.ContentSecurityPolicy = "frame-ancestors 'none'";
                headers["Referrer-Policy"] = "no-referrer";
                return Task.CompletedTask;
            });

            var lan = context.Connection.LocalPort == options.LanPort;
            context.Items["lan"] = lan;
            if (lan)
            {
                if (!options.AllowPublicNetworks && !NetworkScope.IsPrivate(context.Connection.RemoteIpAddress))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                var path = context.Request.Path.Value ?? "";
                var pairingPath = path.StartsWith("/api/v1/pair/start", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith("/api/v1/pair/confirm", StringComparison.OrdinalIgnoreCase)
                    || path.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase);
                if (!pairingPath)
                {
                    var header = context.Request.Headers.Authorization.ToString();
                    var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                        ? header["Bearer ".Length..]
                        : context.Request.Query["access_token"].ToString();
                    if (string.IsNullOrWhiteSpace(token) || !tokens.TryGet(token, out var phone))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        await context.Response.WriteAsJsonAsync(new { error = "unauthorized" });
                        return;
                    }

                    context.Items["phone"] = phone;
                }
            }
            else
            {
                var rejection = LoopbackGuard.Check(context, options.LoopbackPort);
                if (rejection is not null)
                {
                    context.Response.StatusCode = rejection.Value.Status;
                    await context.Response.WriteAsJsonAsync(new { error = rejection.Value.Reason });
                    return;
                }
            }

            await next();
        });

        MapRoutes(_app, identity, pairing, layouts, hub, scheduler, hooks, webhooks, tokens, options);

        if (options.EnableMdns)
        {
            _mdns = new MdnsBroadcaster(identity.DeviceId, options.LanPort, privateNetworksOnly: !options.AllowPublicNetworks);
        }

        _telemetryLoop = Task.Run(() => TelemetryLoop(hub, options.TelemetryInterval, _cts.Token));
    }

    public AgentIdentity Identity { get; }
    public PairingService Pairing { get; }
    public SubscriptionScheduler Scheduler { get; }
    public PhoneSessionHub Hub { get; }
    public LayoutStore Layouts { get; }
    public TokenStore Tokens { get; }
    public HookService Hooks { get; }
    public WebhookStore Webhooks { get; }
    public AgentOptions Options => _options;

    public async Task StartAsync()
    {
        await _app.StartAsync();
        _mdns?.Start();
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        try
        {
            await _telemetryLoop;
        }
        catch (OperationCanceledException)
        {
        }

        await _app.StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _mdns?.Dispose();
        _cts.Dispose();
        await _app.DisposeAsync();
    }

    private static void MapRoutes(
        WebApplication app,
        AgentIdentity identity,
        PairingService pairing,
        LayoutStore layouts,
        PhoneSessionHub hub,
        SubscriptionScheduler scheduler,
        HookService hooks,
        WebhookStore webhooks,
        TokenStore tokens,
        AgentOptions options)
    {
        app.MapGet("/api/v1/health", () => Results.Json(new
        {
            ok = true,
            protocolVersion = 1,
            agentVersion = AgentInfo.Version,
            os = AgentInfo.Os,
            lanEnabled = options.EnableLan
        }));

        app.MapGet("/api/v1/pair/qr", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            return Results.Json(pairing.CurrentQr(), Camel());
        });

        app.MapGet("/api/v1/pair/qr.png", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var json = JsonSerializer.Serialize(pairing.CurrentQr(), Camel());
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(json, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data);
            return Results.File(png.GetGraphic(8), "image/png");
        });

        app.MapPost("/api/v1/pair/start", async (HttpContext context) =>
        {
            var client = ClientKey(context);
            if (pairing.IsThrottled(client))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            var body = await ReadJsonAsync<PairStartBody>(context);
            if (body?.Phone is null)
            {
                return Results.BadRequest();
            }

            var started = pairing.Start(body.OneTimePairingToken, body.Phone.DeviceId, body.Phone.DisplayName, client);
            if (started.IsBusy)
            {
                return Results.Conflict(new { error = "anotherPairingInProgress" });
            }

            if (!started.Success)
            {
                return Results.Unauthorized();
            }

            return Results.Json(new
            {
                pairingSessionId = started.SessionId,
                verificationCode = started.VerificationCode,
                expiresAt = started.ExpiresAt
            }, Camel());
        });

        app.MapPost("/api/v1/pair/confirm", async (HttpContext context) =>
        {
            var client = ClientKey(context);
            if (pairing.IsThrottled(client))
            {
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            }

            var body = await ReadJsonAsync<PairConfirmBody>(context);
            if (body is null)
            {
                return Results.BadRequest();
            }

            if (IsLan(context) && !string.Equals(body.Side, "phone", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest();
            }

            if (!IsLan(context) && !string.Equals(body.Side, "desktop", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest();
            }

            var result = IsLan(context)
                ? pairing.Confirm(body.PairingSessionId, body.VerificationCode, body.Side, client)
                : pairing.ConfirmDesktop(body.PairingSessionId);
            return Results.Json(result, Camel());
        });

        app.MapGet("/api/v1/layout", () => Results.Text(layouts.Current.ToJsonString(), "application/json"));

        app.MapPut("/api/v1/layout", async (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            System.Text.Json.Nodes.JsonNode? node;
            try
            {
                node = await System.Text.Json.Nodes.JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { errors = new[] { "Body is not valid JSON." } });
            }

            if (node is null)
            {
                return Results.BadRequest(new { errors = new[] { "Body is empty." } });
            }

            var outcome = layouts.Replace(node);
            if (outcome.Conflict)
            {
                return Results.Json(new { errors = outcome.Errors, revision = layouts.Revision }, statusCode: StatusCodes.Status409Conflict);
            }

            if (!outcome.IsValid)
            {
                return Results.BadRequest(new { errors = outcome.Errors });
            }

            await hub.BroadcastLayoutAsync(context.RequestAborted);
            return Results.Ok(new { revision = layouts.Revision });
        });

        app.MapGet("/api/v1/diagnostics", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            return Results.Json(new
            {
                collectors = scheduler.Collectors.Select(c => new
                {
                    c.CollectorId,
                    c.InvocationCount,
                    pollMode = c.PollMode.ToString()
                }),
                activeMetrics = scheduler.ActiveMetricIds(),
                phones = hub.ActiveCount
            });
        });

        app.MapPost("/api/v1/webhook/{id}", async (string id, HttpContext context) =>
        {
            var body = await ReadJsonAsync<WebhookValue>(context);
            if (body is null)
            {
                return Results.BadRequest();
            }

            return webhooks.Put(id, body) switch
            {
                WebhookPutResult.Stored => Results.Accepted(),
                WebhookPutResult.InvalidId => Results.BadRequest(new { error = "Webhook ids are 1 to 32 lowercase letters or digits." }),
                WebhookPutResult.Full => Results.Json(new { error = $"At most {WebhookStore.MaxWebhooks} webhooks." }, statusCode: StatusCodes.Status409Conflict),
                _ => Results.BadRequest(new { error = "tileValue must be a string up to 128 characters, a number or true/false; unit up to 16 characters." })
            };
        });

        app.MapPost("/api/v1/hooks/{source}", async (string source, HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            if (!HookAdapters.Sources.Contains(source))
            {
                return Results.NotFound(new { error = "Unknown hook source. Use claude-code, cursor or opencode." });
            }

            System.Text.Json.Nodes.JsonObject? body;
            try
            {
                body = await System.Text.Json.Nodes.JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted)
                    as System.Text.Json.Nodes.JsonObject;
            }
            catch (JsonException)
            {
                body = null;
            }

            if (body is null)
            {
                return Results.BadRequest(new { error = "Body must be a JSON object." });
            }

            var result = await hooks.HandleAsync(source, HookAdapters.Preview(body), context.RequestAborted);
            var response = HookAdapters.Format(source, result);
            return response is null ? Results.Ok() : Results.Json(response, Camel());
        });

        app.Map("/api/v1/ws", async (HttpContext context) =>
        {
            if (!IsLan(context))
            {
                // Browsers let any site open a WebSocket to 127.0.0.1, so phones use the LAN port only.
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var phone = context.Items["phone"] as PairedPhone;
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var clientId = Guid.NewGuid().ToString("N");
            if (phone is not null)
            {
                tokens.MarkSeen(phone.TokenHash);
            }

            await hub.HandleAsync(socket, clientId, context.RequestAborted, phone?.TokenHash);
        });

        app.MapGet("/api/v1/phones", (HttpContext context) =>
            IsLan(context)
                ? Results.NotFound()
                : Results.Json(tokens.List().Select(p => new
                {
                    id = TokenStore.PublicId(p),
                    name = p.DisplayName,
                    pairedAt = p.PairedAt,
                    lastSeen = p.LastSeen,
                    connected = hub.IsConnected(p.TokenHash)
                }), Camel()));

        app.MapPost("/api/v1/phones/{id}/rename", async (string id, HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var body = await ReadJsonAsync<RenameBody>(context);
            var name = body?.Name?.Trim() ?? "";
            if (name.Length is 0 or > 64)
            {
                return Results.BadRequest(new { error = "Name must be 1 to 64 characters." });
            }

            return tokens.Rename(id, name) ? Results.NoContent() : Results.NotFound();
        });

        app.MapPost("/api/v1/phones/{id}/revoke", (string id, HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var revoked = tokens.Revoke(id);
            if (revoked is null)
            {
                return Results.NotFound();
            }

            hub.Disconnect(revoked.TokenHash);
            return Results.NoContent();
        });

        app.MapGet("/api/v1/pair/status", (HttpContext context) =>
            IsLan(context) ? Results.NotFound() : Results.Json(pairing.Status(), Camel()));

        app.MapGet("/", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            return Results.Content(SettingsPage.Render(options.LanPort), "text/html");
        });

        app.MapPost("/pair/confirm-ui", async (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            if (Guid.TryParse(form["sessionId"], out var sessionId))
            {
                pairing.ConfirmDesktop(sessionId);
            }

            return Results.Redirect("/");
        });

        app.MapPost("/pair/cancel-ui", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            pairing.Cancel();
            return Results.Redirect("/");
        });

        app.MapPost("/setup/firewall", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var result = FirewallHelper.TryAddInboundRule(options.LanPort);
            return Results.Text(result, "text/plain");
        });

        app.MapGet("/editor", (HttpContext context) => ServeEditor(context, "index.html"));
        app.MapGet("/assets/{file}", (HttpContext context, string file) => ServeEditor(context, Path.Combine("assets", file)));
    }

    private static IResult ServeEditor(HttpContext context, string relative)
    {
        if (IsLan(context))
        {
            return Results.NotFound();
        }

        var editorIndex = FindEditorIndex();
        if (editorIndex is null)
        {
            return Results.Content("Layout editor build is missing. Run scripts/build.ps1.", "text/plain");
        }

        var root = Path.GetDirectoryName(editorIndex)!;
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return Results.NotFound();
        }

        var contentType = path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ? "text/javascript"
            : path.EndsWith(".css", StringComparison.OrdinalIgnoreCase) ? "text/css"
            : "text/html";
        return Results.File(path, contentType);
    }

    private static string? FindEditorIndex()
    {
        var bundled = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "editor", "index.html"),
            Path.Combine(AppContext.BaseDirectory, "editor", "dist", "index.html")
        };
        foreach (var candidate in bundled)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "editor", "dist", "index.html");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private static bool IsLan(HttpContext context) => context.Items["lan"] as bool? == true;

    private static string ClientKey(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static JsonSerializerOptions Camel() => new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static async Task TelemetryLoop(PhoneSessionHub hub, TimeSpan interval, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            try
            {
                await hub.BroadcastTelemetryAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Telemetry tick failed: {ex.Message}");
            }
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext context) where T : class
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, Camel(), context.RequestAborted);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class PairStartBody
    {
        public int ProtocolVersion { get; set; }
        public string OneTimePairingToken { get; set; } = "";
        public PhoneBody? Phone { get; set; }
    }

    private sealed class PhoneBody
    {
        public Guid DeviceId { get; set; }
        public string DisplayName { get; set; } = "";
        public string AppVersion { get; set; } = "";
        public string Platform { get; set; } = "";
    }

    private sealed class PairConfirmBody
    {
        public Guid PairingSessionId { get; set; }
        public string VerificationCode { get; set; } = "";
        public string Side { get; set; } = "";
    }

    private sealed class RenameBody
    {
        public string? Name { get; set; }
    }
}
