namespace CodexLocalBridge.Host.Configuration;

internal sealed class BridgeConfiguration
{
    public BridgeConfiguration(int port, Uri backend, bool requireCatalogChecksum, RuntimeSettings runtime, string? backendApiKey = null)
    {
        Port = port;
        Backend = backend;
        RequireCatalogChecksum = requireCatalogChecksum;
        Runtime = runtime;
        BackendApiKey = backendApiKey;
    }

    public int Port
    {
        get;
        set;
    }
    public Uri Backend
    {
        get; set;
    }
    public bool RequireCatalogChecksum
    {
        get; set;
    }
    public RuntimeSettings Runtime
    {
        get;
    }
    public string? BackendApiKey
    {
        get; set;
    }

    public Uri BackendRoot => new(Backend, "/");
    public string Origin => $"http://127.0.0.1:{Port}";

    public static BridgeConfiguration Load(IConfiguration configuration)
    {
        var port = configuration.GetValue("Bridge:Port", 47110);
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("Bridge port must be 1-65535.");

        var backend = ParseBackend(configuration["Bridge:Backend"] ?? "http://127.0.0.1:47100/v1/", port);
        var runtime = new RuntimeSettings(
            configuration["Bridge:NamespaceMode"] ?? (configuration.GetValue("Bridge:EnableGoalNamespace", true) ? "All" : "Disabled"),
            configuration["Bridge:ToolProfile"] ?? "Coding",
            configuration.GetValue("Bridge:FirstByteTimeoutSeconds", 1800),
            configuration.GetValue("Bridge:CloudFirstByteTimeoutSeconds", 600),
            configuration.GetValue("Diagnostics:LogHistoryItems", false));
        runtime.Validate();

        var apiKey = configuration["Bridge:BackendApiKey"];
        return new BridgeConfiguration(port, backend, configuration.GetValue("Bridge:RequireCatalogChecksum", false), runtime, string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim());
    }

    internal void WithPersisted(RuntimeSettings persisted)
    {
        var port = persisted.Port ?? Port;
        if (port is < 1 or > 65535)
            throw new InvalidOperationException("Bridge port must be 1-65535.");
        Port = port;
        if (!string.IsNullOrWhiteSpace(persisted.Backend))
            Backend = ParseBackend(persisted.Backend.Trim(), port);
        BackendApiKey = string.IsNullOrWhiteSpace(persisted.BackendApiKey) ? null : persisted.BackendApiKey.Trim();
        RequireCatalogChecksum = persisted.RequireCatalogChecksum ?? RequireCatalogChecksum;
    }

    internal static Uri ParseBackend(string value, int port)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var backend) ||
            (backend.Scheme != Uri.UriSchemeHttp && backend.Scheme != Uri.UriSchemeHttps) ||
            backend.AbsolutePath != "/v1/" || backend.Port == port ||
            backend.Port is < 1 or > 65535 || backend.UserInfo.Length != 0 || backend.Query.Length != 0 || backend.Fragment.Length != 0)
        {
            throw new InvalidOperationException("The llama-swap URL must be an http or https address with the /v1/ path on a port other than the bridge port.");
        }

        return backend;
    }
}
