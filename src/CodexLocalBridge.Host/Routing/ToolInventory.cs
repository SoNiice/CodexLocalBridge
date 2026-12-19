using System.Text.Json;

namespace CodexLocalBridge.Host.Routing;

internal readonly record struct ToolInventory(int Total, int Native, int Namespaces, int Custom)
{
    public int Other => Total - Native - Namespaces - Custom;

    public static ToolInventory Read(JsonElement root)
    {
        if (!root.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array)
            return default;

        var native = 0;
        var namespaces = 0;
        var custom = 0;
        foreach (var tool in tools.EnumerateArray())
        {
            if (tool.ValueKind != JsonValueKind.Object || !tool.TryGetProperty("type", out var kind) || kind.ValueKind != JsonValueKind.String)
                continue;

            switch (kind.GetString())
            {
                case "function":
                    native++;
                    break;
                case "namespace":
                    namespaces++;
                    break;
                case "custom":
                    custom++;
                    break;
            }
        }

        return new ToolInventory(tools.GetArrayLength(), native, namespaces, custom);
    }
}
