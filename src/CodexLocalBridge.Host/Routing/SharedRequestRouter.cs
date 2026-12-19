using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexLocalBridge.Core.Compatibility;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Core.Telemetry;
using CodexLocalBridge.Host.Configuration;

namespace CodexLocalBridge.Host.Routing;

internal sealed class SharedRequestRouter
{
    private readonly CatalogStore _catalogs;
    private readonly RuntimeSettingsStore _settingsStore;
    private readonly BridgeForwarder _forwarder;
    private readonly ILogger _log;

    public SharedRequestRouter(CatalogStore catalogs, RuntimeSettingsStore settingsStore, BridgeForwarder forwarder, ILoggerFactory loggerFactory)
    {
        _catalogs = catalogs;
        _settingsStore = settingsStore;
        _forwarder = forwarder;
        _log = loggerFactory.CreateLogger("Bridge");
    }

    public async Task RouteAsync(HttpContext context, string endpoint, BridgeCatalog? requestCatalog = null)
    {
        var preparation = Stopwatch.StartNew();
        var encoding = context.Request.Headers["Content-Encoding"].ToString();
        if (encoding.Length != 0 && !encoding.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            await BridgeResponse.FailAsync(context, 415, "Shared bridge needs uncompressed JSON. Disable request compression for this provider.");
            return;
        }

        ReadOnlyMemory<byte> body;
        try
        {
            body = await RequestBuffer.ReadAsync(context.Request.Body, context.Request.ContentLength, BridgeLimits.RequestBytes, context.RequestAborted);
        }
        catch (RequestTooLargeException)
        {
            await BridgeResponse.FailAsync(context, 413, "Request too large.");
            return;
        }
        catch (BadHttpRequestException exception)
        {
            await BridgeResponse.FailAsync(context, exception.StatusCode, "Invalid or oversized request.");
            return;
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            _log.LogInformation("Client disconnected while reading shared request.");
            return;
        }
        catch (IOException)
        {
            _log.LogInformation("Shared request body could not be read.");
            await BridgeResponse.FailAsync(context, 400, "Incomplete request body.");
            return;
        }

        var originalBody = body;
        var originalBytes = body.Length;
        var catalog = requestCatalog ?? _catalogs.Current;
        var settings = _settingsStore.Current;
        string? model;
        bool local;
        var tools = default(ToolInventory);
        var inputItems = 0;
        ToolNamespaceCompatibility? toolNamespace = null;
        string? requestedEffort = null;
        string? appliedEffort = null;
        var adapter = "Cloud";

        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 256 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await BridgeResponse.FailAsync(context, 400, "Expected a JSON object.");
                return;
            }

            if (root.EnumerateObject().GroupBy(property => property.Name, StringComparer.OrdinalIgnoreCase).Any(group => group.Count() > 1))
            {
                await BridgeResponse.FailAsync(context, 400, "Duplicate top-level JSON property.");
                return;
            }

            model = ReadModel(root);
            if (model is null)
            {
                await BridgeResponse.FailAsync(context, 400, "Exactly one string model is required.");
                return;
            }

            local = catalog.IsLocal(model);
            requestedEffort = ReadEffort(root);
            appliedEffort = requestedEffort;
            tools = ToolInventory.Read(root);
            if (root.TryGetProperty("input", out var input))
                inputItems = input.ValueKind == JsonValueKind.Array ? input.GetArrayLength() : 1;

            if (local)
            {
                _log.LogInformation("Shared local request bodyBytes={Bytes} inputItems={InputItems} tools={Tools} nativeFunctions={Functions} namespaceTools={Namespaces} customTools={Custom} otherTools={Other}", originalBytes, inputItems, tools.Total, tools.Native, tools.Namespaces, tools.Custom, tools.Other);
                if (endpoint != "responses")
                {
                    _log.LogWarning("Local remote compaction requested; unsupported. Use client-side compaction in a shared thread.");
                    await BridgeResponse.FailAsync(context, 400, "Remote compaction is not supported by this local backend.");
                    return;
                }

                try
                {
                    var policy = catalog.PolicyFor(model);
                    adapter = policy.Adapter;
                    settings = settings with
                    {
                        ToolProfile = policy.ToolProfile ?? settings.ToolProfile,
                        NamespaceMode = policy.NamespaceMode ?? settings.NamespaceMode
                    };
                    if (policy.Adapter != "Native")
                    {
                        var localRoot = JsonObject.Create(root)!;
                        toolNamespace = settings.NamespaceMode == "Disabled" ? null : new ToolNamespaceCompatibility(settings.NamespaceMode, settings.ToolProfile);
                        if (policy.Adapter == "Qwen4")
                        {
                            body = LocalCompatibility.AdaptMemory(body, model, out var effort, message => _log.LogInformation("{Compatibility}", message), localRoot, settings.LogHistoryItems, toolNamespace, forceQwen: true);
                            appliedEffort = effort == "native" ? requestedEffort : effort;
                            _log.LogInformation("Local reasoning effort={Effort}", effort);
                        }
                        else if (toolNamespace?.Adapt(localRoot, message => _log.LogInformation("{Compatibility}", message)) == true)
                        {
                            body = JsonSerializer.SerializeToUtf8Bytes(localRoot, new JsonSerializerOptions { MaxDepth = 256 });
                        }
                    }
                    else
                    {
                        _log.LogInformation("Local model uses native pass-through compatibility.");
                    }
                }
                catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
                {
                    _log.LogWarning("Local compatibility rejected request; type={Type}", exception.GetType().Name);
                    await BridgeResponse.FailAsync(context, 400, "Invalid local reasoning, history or namespace tool request for this model compatibility policy.");
                    return;
                }

                if (body.Length > BridgeLimits.RequestBytes)
                {
                    await BridgeResponse.FailAsync(context, 413, "Adapted request too large.");
                    return;
                }
            }
        }
        catch (JsonException)
        {
            await BridgeResponse.FailAsync(context, 400, "Invalid JSON.");
            return;
        }

        if (local)
        {
            await _forwarder.ForwardAsync(context, endpoint, false, settings, body, toolNamespace, originalBytes, model, originalBody, new RequestDetails(context.Request.Method, "/" + endpoint, adapter, settings.ToolProfile, settings.NamespaceMode, requestedEffort, appliedEffort, preparation.ElapsedMilliseconds));
            return;
        }

        if (!catalog.IsCloud(model))
        {
            await BridgeResponse.FailAsync(context, 400, "Model is not in the prepared catalog. No upstream request sent.");
            return;
        }

        var authorization = context.Request.Headers["Authorization"];
        if (authorization.Count != 1 || !AuthenticationHeaderValue.TryParse(authorization[0], out var auth) || !auth.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(auth.Parameter))
        {
            await BridgeResponse.FailAsync(context, 401, "Sign in to Codex before using a cloud model.");
            return;
        }

        _log.LogInformation("Shared cloud request bodyBytes={Bytes} inputItems={InputItems} tools={Tools}", originalBytes, inputItems, tools.Total);
        await _forwarder.ForwardAsync(context, endpoint, true, settings, body, originalBodyBytes: originalBytes, model: model, originalBody: originalBody, details: new RequestDetails(context.Request.Method, "/" + endpoint, adapter, null, null, requestedEffort, appliedEffort, preparation.ElapsedMilliseconds));
    }

    private static string? ReadEffort(JsonElement root)
    {
        JsonElement value;
        if ((root.TryGetProperty("reasoning", out var reasoning) && reasoning.ValueKind == JsonValueKind.Object && reasoning.TryGetProperty("effort", out value)) || root.TryGetProperty("reasoning_effort", out value))
        {
            var effort = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (effort is "none" or "off" or "minimal" or "low" or "medium" or "high" or "xhigh" or "persistent")
                return effort;
        }
        return null;
    }

    private static string? ReadModel(JsonElement root)
    {
        var keys = root.EnumerateObject().Where(property => property.Name.Equals("model", StringComparison.OrdinalIgnoreCase)).ToArray();
        return keys.Length == 1 && keys[0].NameEquals("model") && keys[0].Value.ValueKind == JsonValueKind.String ? keys[0].Value.GetString() : null;
    }
}
