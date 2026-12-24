using System.Text.Json;
using Doorking.Core.Models;

namespace Doorking.Core.Bridge;

// One authenticated LAN session. Its owner serializes commands and logs out before disposing the client.
public sealed class BridgeLanSec2Session : IDisposable, IAsyncDisposable
{
    private readonly BridgeLanClient _client;
    private readonly string _host;
    private readonly string _cookie;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Sec2Cipher? _cipher;
    private int _disposed;

    internal BridgeLanSec2Session(BridgeLanClient client, string host, string cookie, Sec2Cipher cipher) =>
        (_client, _host, _cookie, _cipher) = (client, host, cookie, cipher);

    public bool IsOpen => _cipher is not null && Volatile.Read(ref _disposed) == 0;

    // Sends an encrypted provisioning command and invalidates the session on a restart reply.
    public async Task<byte[]> CommandAsync(byte[] json, CancellationToken ct = default)
    {
        var reply = await ExchangeAsync(json, BridgeLanClient.RequestTimeout, ct).ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(reply);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok))
            {
                throw new BridgeLanException("invalid_json");
            }

            if (ok.ValueKind != JsonValueKind.True)
            {
                var error = BridgeLanClient.Deserialize(reply, DoorkingJsonContext.Default.BridgeConfigureReply);
                throw new BridgeLanException(error.Error ?? "internal_error", error.Field);
            }

            if (root.TryGetProperty("restart", out var restart) && restart.ValueKind == JsonValueKind.True
                || root.TryGetProperty("restarting", out var restarting) && restarting.ValueKind == JsonValueKind.True)
            {
                Dispose();
            }

            return reply;
        }
        catch (JsonException)
        {
            throw new BridgeLanException("invalid_json");
        }
    }

    public async Task<BridgeConfigureReply> ConfigureAsync(
        BridgeConfigureRequest request, BridgeProvisionInfo info, CancellationToken ct = default)
    {
        BridgeLanClient.EnsureConfigureAllowed(request, info, sec2: true);
        var wireRequest = BridgeAdminHelpers.ForDirectProvisioning(request);
        var reply = await CommandAsync(
            JsonSerializer.SerializeToUtf8Bytes(wireRequest, DoorkingJsonContext.Default.BridgeConfigureRequest), ct).ConfigureAwait(false);
        return BridgeLanClient.Deserialize(reply, DoorkingJsonContext.Default.BridgeConfigureReply);
    }

    public Task FlashOtaAsync(byte[] bytes, string boardVariant, IProgress<BridgeLanOtaProgress>? progress = null, CancellationToken ct = default) =>
        _client.FlashOtaAsync(_host, bytes, boardVariant, progress, this, ct);

    internal async Task<byte[]> ExchangeAsync(byte[] json, TimeSpan timeout, CancellationToken ct)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new BridgeLanException("sec2_session_expired");
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _disposed) != 0)
            {
                InvalidateCipher();
                throw new BridgeLanException("sec2_session_expired");
            }

            var cipher = _cipher ?? throw new BridgeLanException("sec2_session_expired");
            try
            {
                var reply = await _client.PostSec2CommandAsync(_host, _cookie, cipher.Encrypt(json), timeout, ct).ConfigureAwait(false);
                return cipher.Decrypt(reply);
            }
            catch (Sec2Exception ex)
            {
                InvalidateCipher();
                throw new BridgeLanException(ex.Code);
            }
            catch (Exception ex) when (ex is BridgeLanException or OperationCanceledException)
            {
                InvalidateCipher();
                throw;
            }
        }
        finally
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                InvalidateCipher();
            }

            _gate.Release();

            // Zero-timeout non-blocking try-acquire: closes the race where Dispose() sets _disposed between the check above and _gate.Release().
            if (Volatile.Read(ref _disposed) != 0 && TryAcquireGate())
            {
                try
                {
                    InvalidateCipher();
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
    }

    // Idempotent; the bridge expires sessions whose logout cannot be delivered.
    public async Task LogoutAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var cipher = Interlocked.Exchange(ref _cipher, null);
            if (cipher is null)
            {
                return;
            }

            try
            {
                await _client.PostSec2CommandAsync(_host, _cookie, cipher.Encrypt("""{"op":"logout"}"""u8),
                    BridgeLanClient.RequestTimeout, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is BridgeLanException or Sec2Exception or ObjectDisposedException)
            {
                // Best-effort logout during teardown; bridge expires sessions automatically if undelivered.
                System.Diagnostics.Debug.WriteLine($"BridgeLanSec2Session.LogoutAsync ignored {ex.GetType().Name}: {ex.Message}");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // Helper avoids CA2016 when called from CommandAsync's finally block where forwarding ct would leak _cipher.
    private bool TryAcquireGate() => _gate.Wait(0);

    private void InvalidateCipher() => Interlocked.Exchange(ref _cipher, null)?.Dispose();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        // Zero-timeout non-blocking try-acquire: skip waiting if an exchange or logout is in flight; its finally block invalidates the cipher.
        if (!TryAcquireGate())
        {
            return;
        }

        try
        {
            InvalidateCipher();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            InvalidateCipher();
        }
        finally
        {
            _gate.Release();
        }
    }
}
