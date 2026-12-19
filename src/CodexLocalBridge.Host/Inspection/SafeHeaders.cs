namespace CodexLocalBridge.Host.Inspection;

internal static class SafeHeaders
{
    private static readonly HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase) { "Content-Type", "Content-Length", "Content-Encoding", "Accept", "Accept-Encoding", "Transfer-Encoding", "Cache-Control" };

    public static IReadOnlyDictionary<string, string> Read(IEnumerable<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers.Take(64))
        {
            var value = _allowed.Contains(header.Key) ? string.Join(", ", header.Value).Replace('\r', ' ').Replace('\n', ' ') : "[redacted]";
            result[header.Key] = value.Length > 1024 ? value[..1024] + "…" : value;
        }
        return result;
    }

    public static IReadOnlyDictionary<string, string> Read(IHeaderDictionary headers) => Read(headers.Select(header => new KeyValuePair<string, IEnumerable<string>>(header.Key, header.Value.ToArray()!)));
}
