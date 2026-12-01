using System.Runtime.CompilerServices;
using System.Text;

namespace Doorking.Core.Helpers;

/// <summary>
/// Incrementally extracts JPEG frames (<c>0xFF 0xD8</c> through <c>0xFF 0xD9</c>) from an
/// MJPEG HTTP response stream, supporting multipart boundary framing, arbitrary chunk
/// boundaries, garbage prefixes, and a hard per-frame memory cap.
/// </summary>
public static class MjpegStreamParser
{
    public const int DefaultMaxFrameBytes = 4 * 1024 * 1024; // 4 MiB
    private const int ReadChunkSize = 16 * 1024; // 16 KiB

    public static IAsyncEnumerable<byte[]> ReadFramesAsync(
        Stream stream,
        string? contentType = null,
        CancellationToken ct = default) =>
        ReadFramesAsync(stream, contentType, DefaultMaxFrameBytes, ct);

    public static async IAsyncEnumerable<byte[]> ReadFramesAsync(
        Stream stream,
        string? contentType,
        int maxFrameBytes,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxFrameBytes < 4)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFrameBytes), "Maximum frame size must be at least 4 bytes.");
        }

        var boundaryMarker = TryBuildBoundaryMarker(contentType);
        var readBuffer = new byte[ReadChunkSize];

        // Accumulate the current JPEG frame into a reusable array that grows up to maxFrameBytes.
        var frameBuffer = new byte[Math.Min(64 * 1024, maxFrameBytes)];
        var frameLength = 0;
        var inFrame = false;
        var prevWasFf = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var bytesRead = await stream.ReadAsync(readBuffer.AsMemory(), ct).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                yield break;
            }

            for (var i = 0; i < bytesRead; i++)
            {
                var b = readBuffer[i];

                if (!inFrame)
                {
                    if (prevWasFf)
                    {
                        if (b == 0xD8)
                        {
                            frameBuffer[0] = 0xFF;
                            frameBuffer[1] = 0xD8;
                            frameLength = 2;
                            inFrame = true;
                            prevWasFf = false;
                        }
                        else
                        {
                            prevWasFf = b == 0xFF;
                        }
                    }
                    else if (b == 0xFF)
                    {
                        prevWasFf = true;
                    }

                    continue;
                }

                // Currently inside a JPEG frame.
                if (frameLength >= maxFrameBytes)
                {
                    // Drop oversized / malformed frame so we never OOM, and allow resync on the next SOI.
                    inFrame = false;
                    frameLength = 0;
                    prevWasFf = b == 0xFF;
                    continue;
                }

                if (frameLength == frameBuffer.Length)
                {
                    var nextCapacity = (int)Math.Min((long)frameBuffer.Length * 2, maxFrameBytes);
                    Array.Resize(ref frameBuffer, nextCapacity);
                }

                frameBuffer[frameLength++] = b;

                if (prevWasFf && b == 0xD9)
                {
                    ct.ThrowIfCancellationRequested();
                    var completed = new byte[frameLength];
                    Buffer.BlockCopy(frameBuffer, 0, completed, 0, frameLength);

                    inFrame = false;
                    frameLength = 0;
                    prevWasFf = false;

                    yield return completed;
                    continue;
                }

                // If a multipart boundary line appears before EOI, the previous frame was truncated.
                if (boundaryMarker is not null
                    && b == (byte)'\n'
                    && EndsWithBoundaryLine(frameBuffer, frameLength, boundaryMarker))
                {
                    inFrame = false;
                    frameLength = 0;
                    prevWasFf = false;
                    continue;
                }

                prevWasFf = b == 0xFF;
            }
        }
    }

    internal static byte[]? TryBuildBoundaryMarker(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return null;
        }

        foreach (var rawPart in contentType.Split(';'))
        {
            var part = rawPart.Trim();
            if (!part.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = part["boundary=".Length..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1].Trim();
            }

            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            var prefix = value.StartsWith("--", StringComparison.Ordinal) ? value : "--" + value;
            return Encoding.ASCII.GetBytes(prefix);
        }

        return null;
    }

    private static bool EndsWithBoundaryLine(byte[] buffer, int length, byte[] boundaryMarker)
    {
        // Match either "\n--boundary\r\n" or "\n--boundary\n" (or "\r\n--boundary\r\n").
        var end = length - 1; // points to '\n'
        if (end > 0 && buffer[end - 1] == (byte)'\r')
        {
            end--;
        }

        var markerLen = boundaryMarker.Length;
        if (end < markerLen + 1)
        {
            return false;
        }

        var markerStart = end - markerLen;
        if (buffer[markerStart - 1] != (byte)'\n')
        {
            return false;
        }

        return buffer.AsSpan(markerStart, markerLen).SequenceEqual(boundaryMarker);
    }
}
