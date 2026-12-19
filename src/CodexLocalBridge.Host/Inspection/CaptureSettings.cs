namespace CodexLocalBridge.Host.Inspection;

internal sealed record CaptureSettings(string Mode, int MaxBodyBytes, int Retention)
{
    public static CaptureSettings Default { get; } = new("Metadata", 1024 * 1024, 12);

    public void Validate()
    {
        if (Mode is not ("Disabled" or "Metadata" or "Local" or "All"))
            throw new ArgumentException("Choose a supported traffic capture mode.");
        if (MaxBodyBytes is < 65536 or > 2097152 || Retention is < 1 or > 32 || (long)MaxBodyBytes * Retention * 4 > 64L * 1024 * 1024)
            throw new ArgumentException("Capture limits must fit within the 64 MiB retained-body budget (64 KiB–2 MiB per body, 1–32 requests).");
    }
}
