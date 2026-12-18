namespace Doorking.Core.Bridge;

// Owns the cipher for an already-serialized BLE control channel.
public sealed class BridgeBleSec2Channel : IDisposable
{
    private Sec2Cipher? _cipher;

    public bool IsAuthenticated => _cipher is not null;

    public void SetCipher(Sec2Cipher cipher) => Interlocked.Exchange(ref _cipher, cipher)?.Dispose();

    public async Task<byte[]> ExchangeAsync(byte[] json, Func<byte[], CancellationToken, Task<byte[]>> send, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cipher = _cipher ?? throw new BridgeBleException("auth_required", "Unlock Security 2 first.");
        try
        {
            return cipher.Decrypt(await send(cipher.Encrypt(json), ct).ConfigureAwait(false));
        }
        catch (Sec2Exception ex)
        {
            Dispose();
            throw new BridgeBleException(ex.Code, ex.Message);
        }
        catch (Exception ex) when (ex is not BridgeBleException { Code: "closed" })
        {
            // If a reply was missed, the two nonce counters can no longer be trusted.
            Dispose();
            throw;
        }
    }

    public void Dispose() => Interlocked.Exchange(ref _cipher, null)?.Dispose();
}
