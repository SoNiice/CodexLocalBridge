using System.Text.Json;
using CodexLocalBridge.Management.Persistence;

namespace CodexLocalBridge.Management.Backend;

internal sealed class BackendPresetStore(string path)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _sync = new();

    public LlamaPreset[] List()
    {
        lock (_sync)
            return Read();
    }

    public LlamaPreset[] Save(LlamaPreset preset)
    {
        Validate(preset);
        lock (_sync)
        {
            var presets = Read().Where(entry => entry.Name != preset.Name).Append(preset).OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (presets.Length > 64)
                throw new ArgumentException("At most 64 presets can be stored.");
            Write(presets);
            return presets;
        }
    }

    public LlamaPreset[] Remove(string name)
    {
        lock (_sync)
        {
            var presets = Read().Where(entry => entry.Name != name).ToArray();
            Write(presets);
            return presets;
        }
    }

    private LlamaPreset[] Read()
    {
        if (!File.Exists(path))
            return [];
        var presets = JsonSerializer.Deserialize<LlamaPreset[]>(AtomicFile.Read(path, 256 * 1024), _json) ?? [];
        if (presets.Length > 64 || presets.Select(entry => entry.Name).Distinct(StringComparer.Ordinal).Count() != presets.Length)
            throw new InvalidDataException("Invalid preset store.");
        foreach (var preset in presets)
            Validate(preset);
        return presets;
    }

    private void Write(LlamaPreset[] presets) => AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(presets, _json));

    private static void Validate(LlamaPreset preset)
    {
        if (string.IsNullOrWhiteSpace(preset.Name) || preset.Name.Length > 80 || preset.Name.Any(char.IsControl) || preset.Options is null || preset.Options.Length is < 1 or > 64 || preset.Options.Any(option => option is null || !LlamaCommandOptions.IsPresetOption(option)) || preset.Options.Select(option => option.Name).Distinct(StringComparer.Ordinal).Count() != preset.Options.Length)
            throw new ArgumentException("Enter a preset name and a unique set of supported simple inference flags.");
    }
}
