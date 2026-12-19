using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexLocalBridge.Management.Integration;

internal sealed class CatalogEditor
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { MaxDepth = 256 };
    private readonly JsonObject _state;
    private readonly JsonObject _catalog;
    private readonly JsonArray _entries;
    private readonly JsonArray _localIds;
    private readonly JsonObject _disabled;
    private readonly JsonObject _policies;

    private CatalogEditor(JsonObject state, JsonObject catalog)
    {
        _state = state;
        _catalog = catalog;
        _entries = catalog["models"]?.AsArray() ?? throw new InvalidDataException("Catalog has no model list.");
        _localIds = state["localModels"]?.AsArray() ?? throw new InvalidDataException("State has no local model list.");
        if (state["disabledModels"] is null)
            state["disabledModels"] = new JsonObject();
        if (state["modelPolicies"] is null)
            state["modelPolicies"] = new JsonObject();
        _disabled = state["disabledModels"]!.AsObject();
        _policies = state["modelPolicies"]!.AsObject();
    }

    public static CatalogEditor Load(CodexFilesSnapshot snapshot)
    {
        if (snapshot.State is null || snapshot.Catalog is null)
            throw new InvalidOperationException("Prepare a catalog before editing it.");
        var state = Parse(snapshot.State);
        if (state["catalogSha256"] is { } digest && !string.Equals(digest.GetValue<string>(), Convert.ToHexString(SHA256.HashData(snapshot.Catalog)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Catalog checksum mismatch. Restore a matching backup.");
        return new CatalogEditor(state, Parse(snapshot.Catalog));
    }

    public static CatalogEditor Prepare(byte[] nativeCache)
    {
        var source = Parse(nativeCache);
        var entries = source["models"]?.AsArray() ?? throw new InvalidDataException("Codex native model cache has no models.");
        var slugs = entries.OfType<JsonObject>().Select(entry => entry["slug"]?.GetValue<string>()).ToArray();
        if (slugs.Length != entries.Count || slugs.Any(string.IsNullOrWhiteSpace) || slugs.Distinct(StringComparer.OrdinalIgnoreCase).Count() != slugs.Length || !entries.OfType<JsonObject>().Any(entry => entry["slug"]?.GetValue<string>().StartsWith("gpt-", StringComparison.Ordinal) == true && entry["visibility"]?.GetValue<string>() == "list"))
            throw new InvalidDataException("Unexpected native model cache. Open a signed-in cloud Codex chat first.");

        var catalog = new JsonObject { ["models"] = entries.DeepClone() };
        foreach (var model in catalog["models"]!.AsArray().OfType<JsonObject>())
        {
            if (model["supported_reasoning_levels"] is not JsonArray levels)
                continue;
            for (var index = levels.Count - 1; index >= 0; index--)
                if (levels[index]?["effort"]?.GetValue<string>() == "persistent")
                    levels.RemoveAt(index);
            if (model["default_reasoning_level"]?.GetValue<string>() != "persistent")
                continue;
            var fallback = levels.OfType<JsonObject>().FirstOrDefault(level => level["effort"]?.GetValue<string>() == "high") ?? levels.OfType<JsonObject>().FirstOrDefault();
            if (fallback is null)
                model.Remove("default_reasoning_level");
            else
                model["default_reasoning_level"] = fallback["effort"]?.DeepClone();
        }

        var state = new JsonObject
        {
            ["route"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(),
            ["localModels"] = new JsonArray(),
            ["goalMode"] = "Classic",
            ["created"] = DateTimeOffset.UtcNow.ToString("O")
        };
        return new CatalogEditor(state, catalog);
    }

    public string Route => _state["route"]?.GetValue<string>() ?? throw new InvalidDataException("Catalog has no provider route.");

    public void Upsert(ModelRegistration registration)
    {
        registration.Validate();
        var id = registration.Id;
        var isLocal = _localIds.Any(node => node?.GetValue<string>() == id);
        var existing = _entries.OfType<JsonObject>().FirstOrDefault(entry => string.Equals(entry["slug"]?.GetValue<string>(), id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && (!isLocal || existing["slug"]?.GetValue<string>() != id))
            throw new InvalidOperationException("Model ID conflicts with an existing catalog entry.");
        if (_disabled.Any(pair => pair.Key != id && string.Equals(pair.Key, id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Model ID conflicts with a disabled entry.");
        var previous = existing ?? _disabled[id] as JsonObject;
        var maximumPriority = _entries.OfType<JsonObject>().Select(entry => entry["priority"]?.GetValue<int>() ?? 0).DefaultIfEmpty(0).Max();
        var replacement = registration.ToCatalogEntry(previous, checked(maximumPriority + 1));
        if (existing is not null)
            _entries.Remove(existing);
        for (var index = _localIds.Count - 1; index >= 0; index--)
            if (_localIds[index]?.GetValue<string>() == id)
                _localIds.RemoveAt(index);
        _disabled.Remove(id);
        if (registration.Enabled)
        {
            _entries.Add(replacement);
            _localIds.Add(JsonValue.Create(id));
        }
        else
        {
            _disabled[id] = replacement;
        }
        _policies[id] = JsonSerializer.SerializeToNode(registration.Policy, _json);
    }

    public void Remove(string id)
    {
        if (_localIds.Any(node => node?.GetValue<string>() == id))
        {
            var entry = _entries.OfType<JsonObject>().Single(model => model["slug"]?.GetValue<string>() == id);
            _entries.Remove(entry);
            for (var index = _localIds.Count - 1; index >= 0; index--)
                if (_localIds[index]?.GetValue<string>() == id)
                    _localIds.RemoveAt(index);
        }
        else if (!_disabled.ContainsKey(id))
        {
            throw new InvalidOperationException("This model is not registered as local.");
        }
        _disabled.Remove(id);
        _policies.Remove(id);
    }

    public CodexFilesSnapshot Build(byte[]? config)
    {
        var catalog = JsonSerializer.SerializeToUtf8Bytes(_catalog, _json);
        _state["catalogSha256"] = Convert.ToHexString(SHA256.HashData(catalog));
        _state["version"] = "0.5.0";
        return new CodexFilesSnapshot(JsonSerializer.SerializeToUtf8Bytes(_state, _json), catalog, config);
    }

    public CodexFilesSnapshot Seal(CodexFilesSnapshot snapshot)
    {
        _state["catalogSha256"] = Convert.ToHexString(SHA256.HashData(snapshot.Catalog!));
        return snapshot with
        {
            State = JsonSerializer.SerializeToUtf8Bytes(_state, _json)
        };
    }

    private static JsonObject Parse(byte[] bytes) => JsonNode.Parse(bytes, documentOptions: new JsonDocumentOptions { MaxDepth = 256 }) as JsonObject ?? throw new InvalidDataException("Expected a JSON object.");
}
