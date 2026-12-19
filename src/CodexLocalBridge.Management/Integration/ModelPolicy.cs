namespace CodexLocalBridge.Management.Integration;

internal sealed record ModelPolicy(string Adapter, string? ToolProfile = null, string? NamespaceMode = null)
{
    public static ModelPolicy DefaultFor(string id) => new(id.StartsWith("qwen4:", StringComparison.OrdinalIgnoreCase) ? "Qwen4" : "Native");

    public void Validate()
    {
        if (Adapter is not ("Native" or "Namespace" or "Qwen4"))
            throw new ArgumentException("Choose a supported compatibility adapter.");
        if (ToolProfile is not (null or "Coding" or "Development" or "Full"))
            throw new ArgumentException("Choose a supported tool profile.");
        if (NamespaceMode is not (null or "All" or "GoalsOnly" or "Disabled"))
            throw new ArgumentException("Choose a supported namespace mode.");
    }
}
