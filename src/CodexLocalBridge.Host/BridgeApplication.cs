using System.Net;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Backend;
using CodexLocalBridge.Host.Configuration;
using CodexLocalBridge.Host.Dashboard;
using CodexLocalBridge.Host.Inspection;
using CodexLocalBridge.Host.Management;
using CodexLocalBridge.Host.Persistence;
using CodexLocalBridge.Host.Routing;
using CodexLocalBridge.Host.Security;
using CodexLocalBridge.Host.Telemetry;
using CodexLocalBridge.Host.Updates;
using CodexLocalBridge.Management.Backend;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host;

internal static class BridgeApplication
{
    public static WebApplication Build(string[] args, bool silent = false, BackendControl? backendControl = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(BridgeApplication).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory
        });

        var configuration = BridgeConfiguration.Load(builder.Configuration);
        var settings = new RuntimeSettingsStore(configuration.Runtime, Path.Combine(AppPaths.Settings, "runtime.json"));
        configuration.WithPersisted(settings.Current);
        var catalog = BridgeCatalog.Load(configuration.RequireCatalogChecksum);
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, configuration.Port);
            options.Limits.MaxRequestBodySize = BridgeLimits.RequestBytes;
        });
        builder.Services.AddSingleton(configuration);
        builder.Services.AddSingleton<BridgeRestartSignal>();
        builder.Services.AddSingleton(new CatalogStore(catalog));
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<BridgeStatistics>();
        builder.Services.AddSingleton<BackendMaintenance>();
        builder.Services.AddSingleton<BackendBenchmark>();
        builder.Services.AddSingleton(new BackendPresetStore(Path.Combine(AppPaths.Settings, "llama-presets.json")));
        builder.Services.AddSingleton(new BackendBackupSettings(Path.Combine(AppPaths.Settings, "backend-backups.json")));
        builder.Services.AddSingleton<LlamaHelpCache>();
        builder.Services.AddSingleton(services => new BackendAdministration(backendControl, configuration, services.GetRequiredService<BackendMaintenance>(), services.GetRequiredService<BackendBackupSettings>(), services.GetRequiredService<LlamaHelpCache>()));
        builder.Services.AddSingleton<BridgeForwarder>();
        builder.Services.AddSingleton<SharedRequestRouter>();
        builder.Services.AddSingleton<DashboardSession>();
        builder.Services.AddSingleton<DashboardProbe>();
        builder.Services.AddSingleton<BackendMonitor>();
        builder.Services.AddSingleton<TelemetrySampler>();
        builder.Services.AddSingleton<ModelDiscovery>();
        builder.Services.AddSingleton<CodexIntegrationService>();
        builder.Services.AddSingleton(services => new TrafficCaptureStore(Path.Combine(AppPaths.Settings, "capture.json"), services.GetRequiredService<ILogger<TrafficCaptureStore>>()));
        builder.Services.AddSingleton<RequestHistoryStore>();
        builder.Services.AddSingleton<GitHubUpdateService>();
        builder.Services.AddSingleton<BridgeUpdateControl>();
        builder.Services.AddHostedService<RequestHistoryStore>(services => services.GetRequiredService<RequestHistoryStore>());
        builder.Services.AddHostedService<TelemetrySampler>(services => services.GetRequiredService<TelemetrySampler>());
        builder.Services.AddHostedService<UpdateCheckLoop>();
        builder.Services.AddHttpClient("backend", client => client.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(CreateHttpHandler);
        builder.Services.AddHttpClient("probe", client => client.Timeout = Timeout.InfiniteTimeSpan).ConfigurePrimaryHttpMessageHandler(CreateHttpHandler);
        builder.Services.AddHttpClient("telemetry", client => client.Timeout = TimeSpan.FromSeconds(3)).ConfigurePrimaryHttpMessageHandler(CreateHttpHandler);
        if (silent)
            builder.Logging.ClearProviders();
        builder.Services.AddSingleton<ILoggerProvider>(_ => new BridgeFileLogger(AppPaths.Logs));
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Routing", LogLevel.None);

        var app = builder.Build();
        if (catalog.Checksum == "unsealed")
            app.Logger.LogWarning("Catalog has no stored checksum. Legacy state accepted; seal it in dashboard settings.");

        app.Use(async (context, next) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!LoopbackGuard.IsAllowed(context.Request, configuration.Port))
            {
                context.Response.StatusCode = 403;
                return;
            }
            if (LoopbackGuard.IsDashboardPath(context.Request.Path.Value))
                DashboardEndpoints.ApplySecurityHeaders(context.Response);
            if (HttpMethods.IsPost(context.Request.Method) && !LoopbackGuard.IsDashboardPath(context.Request.Path.Value))
            {
                using var lease = app.Services.GetRequiredService<BackendMaintenance>().TryEnterRequest();
                if (lease is null)
                {
                    await BridgeResponse.FailAsync(context, 503, "llama-swap maintenance is in progress. Retry after it completes.");
                    return;
                }
                await next(context);
                return;
            }
            await next(context);
        });

        app.MapBridgeEndpoints(configuration);
        app.MapDashboardEndpoints();
        app.MapManagementEndpoints();
        app.MapBackendEndpoints();
        app.MapUpdateEndpoints();
        app.Logger.LogInformation("Dashboard: {Address}/", configuration.Origin);
        return app;
    }

    public static string DashboardAddress(WebApplication app) => app.Services.GetRequiredService<BridgeConfiguration>().Origin + "/";

    public static Uri BackendAddress(WebApplication app) => app.Services.GetRequiredService<BridgeConfiguration>().Backend;

    public static Task<string> BackendActionAsync(WebApplication app, string action) => app.Services.GetRequiredService<BackendAdministration>().RunAsync(action);

    public static IDisposable BeginBackendMaintenance(WebApplication app) => app.Services.GetRequiredService<BackendMaintenance>().Enter();

    public static bool IsBusy(WebApplication app)
    {
        var settings = app.Services.GetRequiredService<RuntimeSettingsStore>().Current;
        var snapshot = app.Services.GetRequiredService<BridgeStatistics>().Snapshot(settings.NamespaceMode, settings.ToolProfile);
        return snapshot.Local.Active > 0 || snapshot.Cloud.Active > 0;
    }

    private static SocketsHttpHandler CreateHttpHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        AutomaticDecompression = DecompressionMethods.None
    };
}
