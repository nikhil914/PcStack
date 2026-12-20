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
            var lan = context.Connection.LocalPort == options.LanPort;
            context.Items["lan"] = lan;
            if (lan)
            {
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
                    if (string.IsNullOrWhiteSpace(token) || !tokens.TryGet(token, out _))
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        await context.Response.WriteAsJsonAsync(new { error = "unauthorized" });
                        return;
                    }
                }
            }
            else if (!IPAddress.IsLoopback(context.Connection.RemoteIpAddress ?? IPAddress.None))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next();
        });

        MapRoutes(_app, identity, pairing, layouts, hub, scheduler, hooks, webhooks, options);

        if (options.EnableMdns)
        {
            _mdns = new MdnsBroadcaster(identity.DeviceId, options.LanPort);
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
        AgentOptions options)
    {
        app.MapGet("/api/v1/health", () => Results.Json(new
        {
            ok = true,
            protocolVersion = 1,
            agentVersion = "0.1.2",
            os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux",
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
            var body = await ReadJsonAsync<PairStartBody>(context);
            if (body?.Phone is null)
            {
                return Results.BadRequest();
            }

            var started = pairing.Start(body.OneTimePairingToken, body.Phone.DeviceId, body.Phone.DisplayName);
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

            var result = pairing.Confirm(body.PairingSessionId, body.VerificationCode, body.Side);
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
            if (!outcome.IsValid)
            {
                return Results.BadRequest(new { errors = outcome.Errors });
            }

            await hub.BroadcastLayoutAsync(context.RequestAborted);
            return Results.Ok();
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

            webhooks.Put(id, body);
            return Results.Accepted();
        });

        app.MapPost("/api/v1/hooks/{source}", async (string source, HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var body = await ReadJsonAsync<HookBody>(context);
            var preview = body?.CommandPreview ?? "";
            var result = await hooks.HandleAsync(source, preview, context.RequestAborted);
            return Results.Json(result, Camel());
        });

        app.MapGet("/api/v1/app/apk", (HttpContext context) => Results.NotFound());

        app.Map("/api/v1/ws", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var clientId = Guid.NewGuid().ToString("N");
            await hub.HandleAsync(socket, clientId, context.RequestAborted);
        });

        app.MapGet("/", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            var code = pairing.CurrentVerificationCode ?? "------";
            var html = $$"""
                <!doctype html>
                <html lang="en">
                <head>
                  <meta charset="utf-8" />
                  <title>DeskPanel</title>
                  <style>
                    body { font-family: Segoe UI, sans-serif; background:#0b0d10; color:#e8edf2; margin:40px; }
                    img { background:#fff; padding:12px; border-radius:12px; }
                    code { font-size:32px; letter-spacing:0.2em; }
                    button { margin-top:16px; padding:8px 14px; }
                  </style>
                </head>
                <body>
                  <h1>DeskPanel</h1>
                  <p>Scan this QR code on the phone. Confirm the 6-digit code on both screens.</p>
                  <img src="/api/v1/pair/qr.png" alt="Pairing QR" width="240" height="240" />
                  <p>Verification code</p>
                  <code>{{code}}</code>
                  <form method="post" action="/pair/confirm-ui">
                    <button type="submit">Confirm on this PC</button>
                  </form>
                  <p><a href="/editor" style="color:#8ec8ff">Open layout editor</a></p>
                  <form method="post" action="/setup/firewall">
                    <button type="submit">Add Windows Firewall rule for port {{options.LanPort}}</button>
                  </form>
                </body>
                </html>
                """;
            return Results.Content(html, "text/html");
        });

        app.MapPost("/pair/confirm-ui", (HttpContext context) =>
        {
            if (IsLan(context))
            {
                return Results.NotFound();
            }

            pairing.ConfirmDesktop();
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

    private sealed class HookBody
    {
        public string Source { get; set; } = "";
        public string CommandPreview { get; set; } = "";
    }
}
