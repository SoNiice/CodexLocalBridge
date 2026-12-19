using System.Buffers;

namespace CodexLocalBridge.Core.IO;

internal static class RequestBuffer
{
    // The returned memory owns an ordinary managed array, not a rented array. It remains
    // valid until all consumers (JSON parser and HttpContent) finish. No ToArray copy.
    public static async Task<ReadOnlyMemory<byte>> ReadAsync(Stream source, long? contentLength, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        if (contentLength > limit)
            throw new RequestTooLargeException();
        int capacity = contentLength is > 0 and <= 1024 * 1024 ? (int)contentLength.Value : 0;
        using var buffer = new MemoryStream(capacity);
        byte[] chunk = ArrayPool<byte>.Shared.Rent(BridgeLimits.BufferBytes);
        try
        {
            while (true)
            {
                int n = await source.ReadAsync(chunk.AsMemory(0, BridgeLimits.BufferBytes), ct);
                if (n == 0)
                    break;
                long needed = buffer.Length + n;
                if (needed > limit)
                    throw new RequestTooLargeException();
                if (needed > buffer.Capacity)
                    buffer.Capacity = (int)Math.Min(limit, Math.Max(needed, Math.Max(BridgeLimits.BufferBytes, (long)buffer.Capacity * 2)));
                buffer.Write(chunk, 0, n);
            }
            return new ReadOnlyMemory<byte>(buffer.GetBuffer(), 0, checked((int)buffer.Length));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }
}
