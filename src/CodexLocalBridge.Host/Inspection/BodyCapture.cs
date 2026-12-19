using System.Text;

namespace CodexLocalBridge.Host.Inspection;

internal sealed class BodyCapture(int limit)
{
    private static readonly UTF8Encoding _strictUtf8 = new(false, true);
    private MemoryStream? _buffer;
    private long _observed;
    private bool _complete;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        _observed += bytes.Length;
        var remaining = limit - (int)(_buffer?.Length ?? 0);
        if (remaining <= 0 || bytes.IsEmpty)
            return;
        _buffer ??= new MemoryStream(Math.Min(limit, 16384));
        var count = Math.Min(remaining, bytes.Length);
        if (_buffer.Length + count > _buffer.Capacity)
            _buffer.Capacity = Math.Min(limit, Math.Max((int)_buffer.Length + count, _buffer.Capacity * 2));
        _buffer.Write(bytes[..count]);
    }

    public void Complete() => _complete = true;

    public CapturedBody Snapshot()
    {
        var length = (int)(_buffer?.Length ?? 0);
        var bytes = _buffer is null ? ReadOnlySpan<byte>.Empty : _buffer.GetBuffer().AsSpan(0, length);
        string? base64 = null;
        string text;
        try
        {
            text = _strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Encoding.UTF8.GetString(bytes);
            base64 = Convert.ToBase64String(bytes);
        }
        return new CapturedBody(text, _observed, length, _observed > length, _complete, base64);
    }

    public void Clear()
    {
        if (_buffer is not null)
        {
            Array.Clear(_buffer.GetBuffer());
            _buffer.Dispose();
            _buffer = null;
        }
    }
}
