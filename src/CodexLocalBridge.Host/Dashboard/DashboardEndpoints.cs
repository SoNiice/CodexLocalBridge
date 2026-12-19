using System.Text.Json;
using System.Text.Json.Serialization;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Host.Inspection;
using CodexLocalBridge.Host.Persistence;
using CodexLocalBridge.Host.Security;
using CodexLocalBridge.Host.Telemetry;

namespace CodexLocalBridge.Host.Dashboard;

internal static class DashboardEndpoints
{
    private static readonly JsonSerializerOptions _settingsJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void MapDashboardEndpoints(this WebApplication app)
    {
        MapAsset(app, "/", "index.html", "text/html; charset=utf-8");
        MapAsset(app, "/dashboard.css", "dashboard.css", "text/css; charset=utf-8");
        MapAsset(app, "/dashboard.js", "dashboard.js", "text/javascript; charset=utf-8");
        MapAsset(app, "/configuration-studio.js", "configuration-studio.js", "text/javascript; charset=utf-8");
        MapAsset(app, "/favicon.svg", "favicon.svg", "image/svg+xml");

        app.MapGet("/api/dashboard/snapshot", (BridgeConfiguration configuration, CatalogStore catalogs, RuntimeSettingsStore store, BridgeStatistics statistics, TelemetrySampler sampler, DashboardSession session, RequestHistoryStore history, TrafficCaptureStore captures) =>
        {
            var catalog = catalogs.Current;
            sampler.Touch();
            var settings = store.Current;
            return Results.Json(new
            {
                version = BridgeLimits.Version,
                mode = catalog.Mode,
                catalogChecksum = catalog.Checksum,
                port = configuration.Port,
                backend = configuration.Backend.AbsoluteUri,
                backendUi = new Uri(configuration.BackendRoot, "ui/").AbsoluteUri,
                requireCatalogChecksum = configuration.RequireCatalogChecksum,
                backendApiKeySet = !string.IsNullOrWhiteSpace(configuration.BackendApiKey),
                settings = settings with
                {
                    BackendApiKey = null
                },
                configuredSettings = store.Initial with
                {
                    BackendApiKey = null
                },
                models = catalog.Models,
                statistics = statistics.Snapshot(settings.NamespaceMode, settings.ToolProfile),
                telemetry = sampler.Snapshot,
                history = history.Snapshot(),
                captureSettings = captures.Settings,
                sessionToken = session.Token
            });
        });

        app.MapPost("/api/dashboard/settings", UpdateSettingsAsync);
        app.MapPost("/api/dashboard/settings/reset", ResetSettings);

        MapProbe(app, "native");
        MapProbe(app, "goals");
        MapProbe(app, "agents");
    }

    public static void ApplySecurityHeaders(HttpResponse response)
    {
        response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self' http://127.0.0.1:*; font-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; object-src 'none'";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
        response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    }

    private static void MapAsset(WebApplication app, string route, string file, string contentType)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "wwwroot", file);
        app.MapGet(route, () => File.Exists(path) ? Results.File(path, contentType) : Results.NotFound());
    }

    private static void MapProbe(WebApplication app, string kind)
    {
        app.MapPost("/api/dashboard/probe/" + kind, async (HttpContext context, DashboardSession session, DashboardProbe probe) =>
        {
            if (!session.Authorizes(context.Request))
                return Results.StatusCode(403);
            return Results.Json(await probe.RunAsync(kind, context.RequestAborted, context.Request.Query["model"].FirstOrDefault()));
        });
    }

    private static async Task<IResult> UpdateSettingsAsync(HttpContext context, DashboardSession session, RuntimeSettingsStore store, BridgeConfiguration configuration, BridgeRestartSignal restart)
    {
        if (!session.Authorizes(context.Request))
            return Results.StatusCode(403);
        if (!context.Request.HasJsonContentType())
            return Results.Json(new
            {
                error = "Expected application/json."
            }, statusCode: 415);

        try
        {
            var body = await RequestBuffer.ReadAsync(context.Request.Body, context.Request.ContentLength, 8192, context.RequestAborted);
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().GroupBy(property => property.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
                return Results.BadRequest(new
                {
                    error = "Expected one settings object without duplicate properties."
                });
            var settings = root.Deserialize<RuntimeSettings>(_settingsJson) ?? throw new JsonException("Missing settings.");
            if (!root.TryGetProperty("backendApiKey", out var apiKey) || apiKey.ValueKind == JsonValueKind.Null)
                settings = settings with
                {
                    BackendApiKey = store.Current.BackendApiKey
                };
            var error = ValidateSettingsChange(settings, configuration, context);
            if (error is not null)
                return error;
            store.Update(settings);
            return ApplySettingsChange(settings, configuration, restart, store);
        }
        catch (RequestTooLargeException)
        {
            return Results.StatusCode(413);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Results.Json(new
            {
                error = "Could not save persistent settings."
            }, statusCode: 500);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return Results.BadRequest(new
            {
                error = "Invalid settings. Select a supported mode/profile, timeout between 0 and 86400 seconds, port between 1 and 65535 and an http or https llama-swap URL ending in /v1/."
            });
        }
    }

    private static IResult ResetSettings(HttpContext context, DashboardSession session, RuntimeSettingsStore store, BridgeConfiguration configuration, BridgeRestartSignal restart)
    {
        if (!session.Authorizes(context.Request))
            return Results.StatusCode(403);
        try
        {
            var error = ValidateSettingsChange(store.Initial, configuration, context);
            if (error is not null)
                return error;
            store.Reset();
            return ApplySettingsChange(store.Initial, configuration, restart, store);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Results.Json(new
            {
                error = "Could not reset persistent settings."
            }, statusCode: 500);
        }
    }

    private static IResult? ValidateSettingsChange(RuntimeSettings settings, BridgeConfiguration configuration, HttpContext context)
    {
        if (!string.IsNullOrWhiteSpace(settings.Backend))
        {
            try
            {
                BridgeConfiguration.ParseBackend(settings.Backend.Trim(), settings.Port ?? configuration.Port);
            }
            catch (InvalidOperationException)
            {
                return Results.BadRequest(new
                {
                    error = "The llama-swap URL must be an http or https address with the /v1/ path on a port other than the bridge port."
                });
            }
        }

        var checksumChanged = settings.RequireCatalogChecksum is not null && settings.RequireCatalogChecksum != configuration.RequireCatalogChecksum;
        if (checksumChanged)
        {
            try
            {
                BridgeCatalog.Load(settings.RequireCatalogChecksum!.Value);
            }
            catch (BridgeStateException)
            {
                return Results.BadRequest(new
                {
                    error = "Switch the catalog checksum requirement only after sealing or restoring a matching catalog. Use the Codex integration controls."
                });
            }
        }

        var portChanged = settings.Port is not null && settings.Port != configuration.Port;
        if (portChanged || checksumChanged)
        {
            var statistics = context.RequestServices.GetRequiredService<BridgeStatistics>();
            var snapshot = statistics.Snapshot(settings.NamespaceMode, settings.ToolProfile);
            if (snapshot.Local.Active > 0 || snapshot.Cloud.Active > 0)
                return Results.Conflict(new
                {
                    error = "Wait for active inference to finish before changing the bridge port or checksum enforcement."
                });
        }

        return null;
    }

    private static IResult ApplySettingsChange(RuntimeSettings settings, BridgeConfiguration configuration, BridgeRestartSignal restart, RuntimeSettingsStore store)
    {
        var portChanged = settings.Port is not null && settings.Port != configuration.Port;
        var checksumChanged = settings.RequireCatalogChecksum is not null && settings.RequireCatalogChecksum != configuration.RequireCatalogChecksum;

        if (!string.IsNullOrWhiteSpace(settings.Backend))
            configuration.Backend = BridgeConfiguration.ParseBackend(settings.Backend.Trim(), configuration.Port);
        if (settings.BackendApiKey is not null)
            configuration.BackendApiKey = string.IsNullOrWhiteSpace(settings.BackendApiKey) ? null : settings.BackendApiKey.Trim();
        if (settings.RequireCatalogChecksum is not null)
            configuration.RequireCatalogChecksum = settings.RequireCatalogChecksum.Value;

        var restarting = portChanged || checksumChanged;
        if (restarting)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000);
                restart.Request();
            });
        }

        return Results.Json(new
        {
            settings = store.Current with
            {
                BackendApiKey = null
            },
            restart = restarting,
            restartPort = restarting ? settings.Port ?? configuration.Port : (int?)null
        });
    }
}
