using System.Text;

namespace CodexLocalBridge.Core.Telemetry;

internal sealed class InferenceMetricsObserver(bool streaming) : IDisposable
{
    private const int MaxFrameBytes = 512 * 1024;
    private const int MaxJsonBytes = 2 * 1024 * 1024;
    private readonly MemoryStream _buffer = new();
    private bool _overflow;
    private int _lineBytes;
    private bool _onlyCarriageReturn;

    public InferenceMetrics? Metrics
    {
        get; private set;
    }

    public void Observe(ReadOnlySpan<byte> bytes)
    {
        if (!streaming)
        {
            Append(bytes, MaxJsonBytes);
            return;
        }
        while (!bytes.IsEmpty)
        {
            var newline = bytes.IndexOf((byte)'\n');
            var linePart = newline < 0 ? bytes : bytes[..newline];
            if (linePart.Length > 0)
            {
                if (_lineBytes == 0)
                    _onlyCarriageReturn = linePart.Length == 1 && linePart[0] == '\r';
                else
                    _onlyCarriageReturn = false;
                _lineBytes = Math.Min(2, _lineBytes + linePart.Length);
                Append(linePart, MaxFrameBytes);
            }
            if (newline < 0)
                return;
            if (_lineBytes == 0 || _onlyCarriageReturn)
            {
                ParseFrame();
                _buffer.SetLength(0);
                _overflow = false;
            }
            else
            {
                Append("\n"u8, MaxFrameBytes);
            }
            _lineBytes = 0;
            _onlyCarriageReturn = false;
            bytes = bytes[(newline + 1)..];
        }
    }

    public void Complete()
    {
        if (streaming)
            ParseFrame();
        else if (!_overflow)
            ReadMetrics(_buffer.GetBuffer().AsSpan(0, (int)_buffer.Length));
    }

    public void Dispose()
    {
        Array.Clear(_buffer.GetBuffer());
        _buffer.Dispose();
    }

    private void Append(ReadOnlySpan<byte> bytes, int limit)
    {
        if (_overflow)
            return;
        if (_buffer.Length + bytes.Length > limit)
        {
            _overflow = true;
            _buffer.SetLength(0);
            return;
        }
        _buffer.Write(bytes);
    }

    private void ParseFrame()
    {
        if (_overflow || _buffer.Length == 0)
            return;
        var bytes = _buffer.GetBuffer().AsSpan(0, (int)_buffer.Length);
        if (bytes.IndexOf("\"usage\""u8) < 0 && bytes.IndexOf("\"timings\""u8) < 0)
            return;
        var text = Encoding.UTF8.GetString(bytes);
        var payload = string.Join('\n', text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.StartsWith("data:", StringComparison.Ordinal)).Select(line => line.Length > 5 && line[5] == ' ' ? line[6..] : line[5..]));
        Metrics = InferenceMetrics.TryRead(payload) ?? Metrics;
    }

    private void ReadMetrics(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IndexOf("\"usage\""u8) >= 0 || bytes.IndexOf("\"timings\""u8) >= 0)
            Metrics = InferenceMetrics.TryRead(Encoding.UTF8.GetString(bytes)) ?? Metrics;
    }
}
