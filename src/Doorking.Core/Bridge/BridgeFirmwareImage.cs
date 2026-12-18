namespace Doorking.Core.Bridge;

public static class BridgeFirmwareImage
{
    // Both OTA slots in the bridge firmware partition table are 0x400000 bytes.
    public const int MaxBytes = 4 * 1024 * 1024;

    public static void ValidateSize(long length)
    {
        if (length <= 0 || length > MaxBytes)
        {
            throw new BridgeLanException("invalid_size",
                message: length <= 0 ? "Firmware image is empty." : "Choose a firmware file no larger than 4 MiB.");
        }
    }

    // Checks length before allocating and uses the same open file for the read.
    public static async Task<byte[]> ReadFileAsync(string path, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(path);
        var length = stream.Length;
        ValidateSize(length);
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (stream.ReadByte() != -1)
        {
            throw new IOException("The firmware file changed while it was being read.");
        }

        return bytes;
    }
}
