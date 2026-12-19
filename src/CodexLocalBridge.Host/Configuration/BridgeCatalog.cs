using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexLocalBridge.Core.IO;
using CodexLocalBridge.Management.Integration;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Host.Configuration;

internal sealed class BridgeCatalog
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly HashSet<string> _locals;
    private readonly HashSet<string> _clouds;
    private readonly IReadOnlyDictionary<string, ModelPolicy> _policies;

    private BridgeCatalog(string? sharedPrefix, byte[]? state, byte[]? catalog, string checksum, HashSet<string> locals, HashSet<string> clouds, IReadOnlyList<ModelCatalogEntry> models, IReadOnlyList<ModelRegistration> registrations, IReadOnlyDictionary<string, ModelPolicy> policies)
    {
        SharedPrefix = sharedPrefix;
        StateBytes = state;
        CatalogBytes = catalog;
        Checksum = checksum;
        _locals = locals;
        _clouds = clouds;
        Models = models;
        Registrations = registrations;
        _policies = policies;
    }

    public string? SharedPrefix
    {
        get;
    }
    public byte[]? StateBytes
    {
        get;
    }
    public byte[]? CatalogBytes
    {
        get;
    }
    public string Checksum
    {
        get;
    }
    public IReadOnlyList<ModelCatalogEntry> Models
    {
        get;
    }
    public IReadOnlyList<ModelRegistration> Registrations
    {
        get;
    }
    public int LocalCount => _locals.Count;
    public int CloudCount => _clouds.Count;
    public string Mode => SharedPrefix is null ? "local-transparent" : "shared-ready";

    public bool IsLocal(string model) => _locals.Contains(model);
    public bool IsCloud(string model) => _clouds.Contains(model);
    public ModelPolicy PolicyFor(string model) => _policies.GetValueOrDefault(model) ?? ModelPolicy.DefaultFor(model);
    public bool MatchesRoute(string route) => route.Length == 64 && SharedPrefix == "/codex/" + route + "/v1";

    public static BridgeCatalog Load(bool requireChecksum)
    {
        var files = new CodexStateFiles(AppPaths.CodexHome);
        using var fileLock = files.Acquire();
        files.Recover();
        return LoadDirectory(files.DirectoryPath, requireChecksum);
    }

    internal static BridgeCatalog LoadDirectory(string directory, bool requireChecksum)
    {
        try
        {
            var statePath = Path.Combine(directory, "state.json");
            var catalogPath = Path.Combine(directory, "models.json");
            return LoadBytes(File.Exists(statePath) ? AtomicFile.Read(statePath, BridgeLimits.StateBytes) : null,
                File.Exists(catalogPath) ? AtomicFile.Read(catalogPath, BridgeLimits.CatalogBytes) : null, requireChecksum);
        }
        catch (BridgeStateException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BridgeStateException("Bridge state/catalog could not be read. Restore a matching backup.", exception);
        }
    }

    internal static BridgeCatalog LoadBytes(byte[]? stateBytes, byte[]? catalog, bool requireChecksum)
    {
        var locals = new HashSet<string>(StringComparer.Ordinal);
        var clouds = new HashSet<string>(StringComparer.Ordinal);
        var policies = new Dictionary<string, ModelPolicy>(StringComparer.Ordinal);
        if (stateBytes is null && catalog is null)
            return new BridgeCatalog(null, null, null, "not-loaded", locals, clouds, [], [], policies);
        if (stateBytes is null || catalog is null)
            throw new BridgeStateException("Incomplete catalog state. Restore matching backups.");
        if (stateBytes.Length > BridgeLimits.StateBytes || catalog.Length > BridgeLimits.CatalogBytes)
            throw new BridgeStateException("Bridge state/catalog exceeds its size limit.");

        try
        {
            using var state = JsonDocument.Parse(stateBytes);
            var route = state.RootElement.GetProperty("route").GetString();
            if (route is null || route.Length != 64 || !route.All(Uri.IsHexDigit))
                throw new BridgeStateException("Invalid bridge route. Restore a matching backup.");

            foreach (var model in state.RootElement.GetProperty("localModels").EnumerateArray())
            {
                var id = model.GetString();
                if (string.IsNullOrWhiteSpace(id) || !locals.Add(id))
                    throw new BridgeStateException("Invalid or duplicate local model ID.");
            }

            var checksum = "unsealed";
            if (state.RootElement.TryGetProperty("catalogSha256", out var digest))
            {
                if (digest.ValueKind != JsonValueKind.String || !string.Equals(digest.GetString(), Convert.ToHexString(SHA256.HashData(catalog)), StringComparison.OrdinalIgnoreCase))
                    throw new BridgeStateException("Catalog checksum mismatch. Restore matching backups.");
                checksum = "verified";
            }
            else if (requireChecksum)
            {
                throw new BridgeStateException("Catalog checksum is missing. Seal the catalog before enforcing integrity.");
            }

            if (state.RootElement.TryGetProperty("modelPolicies", out var configured))
            {
                foreach (var property in configured.EnumerateObject())
                {
                    var policy = property.Value.Deserialize<ModelPolicy>(_json) ?? throw new JsonException("Missing model policy.");
                    policy.Validate();
                    policies.Add(property.Name, policy);
                }
            }

            using var parsed = JsonDocument.Parse(catalog);
            var models = new List<ModelCatalogEntry>();
            var registrations = new List<ModelRegistration>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in parsed.RootElement.GetProperty("models").EnumerateArray())
            {
                var id = entry.GetProperty("slug").GetString();
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    throw new BridgeStateException("Invalid or duplicate model slug in the catalog.");

                var isLocal = locals.Contains(id);
                if (!isLocal)
                    clouds.Add(id);
                else
                    registrations.Add(ModelRegistration.FromCatalog(JsonObject.Create(entry)!, true, policies.GetValueOrDefault(id) ?? ModelPolicy.DefaultFor(id)));
                models.Add(new ModelCatalogEntry(id, Text(entry, "display_name") ?? id, isLocal, Text(entry, "visibility"), Number(entry, "context_window"), Number(entry, "auto_compact_token_limit"), Text(entry, "default_reasoning_level")));
            }

            if (state.RootElement.TryGetProperty("disabledModels", out var disabled))
            {
                foreach (var property in disabled.EnumerateObject())
                {
                    if (!seen.Add(property.Name) || Text(property.Value, "slug") != property.Name)
                        throw new BridgeStateException("Invalid disabled local model entry.");
                    registrations.Add(ModelRegistration.FromCatalog(JsonObject.Create(property.Value)!, false, policies.GetValueOrDefault(property.Name) ?? ModelPolicy.DefaultFor(property.Name)));
                }
            }

            if (clouds.Count == 0 || !locals.All(id => models.Any(model => model.Id == id)) || !policies.Keys.All(id => registrations.Any(model => model.Id == id)))
                throw new BridgeStateException("Catalog must contain every enabled local model and at least one cloud model.");

            return new BridgeCatalog("/codex/" + route + "/v1", stateBytes, catalog, checksum, locals, clouds, models.ToArray(), registrations.ToArray(), policies);
        }
        catch (BridgeStateException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            throw new BridgeStateException($"Bridge state/catalog could not be loaded ({exception.GetType().Name}). Restore matching backups.", exception);
        }
    }

    private static string? Text(JsonElement element, string property) => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    private static int? Number(JsonElement element, string property) => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}
