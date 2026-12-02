using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Doorking.Core.Auth;

namespace Doorking.WinUI.Services;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(SessionState))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;

public sealed class DpapiSessionStore : ISessionStore
{
    private static readonly byte[] Entropy = "DoorkingGate.Session.v1"u8.ToArray();

    private readonly string _filePath;
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private SessionState _current = new();

    public DpapiSessionStore(string? filePath = null)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            _filePath = filePath;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var folder = Path.Combine(localAppData, "DoorkingGate");
            _filePath = Path.Combine(folder, "session.dat");
        }
    }

    public SessionState Current
    {
        get
        {
            lock (_stateGate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<SessionState>? StateChanged;

    public async Task<SessionState> LoadAsync(CancellationToken ct = default)
    {
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var loaded = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(_filePath))
                {
                    return null;
                }

                var encrypted = File.ReadAllBytes(_filePath);
                if (encrypted.Length == 0)
                {
                    return null;
                }

                ct.ThrowIfCancellationRequested();
                var decrypted = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(decrypted);
                return JsonSerializer.Deserialize(json, SessionJsonContext.Default.SessionState) ?? new SessionState();
            }, ct).ConfigureAwait(false);

            if (loaded is null)
            {
                return Current;
            }

            lock (_stateGate)
            {
                _current = loaded;
            }

            StateChanged?.Invoke(this, loaded);
            return loaded;
        }
        catch (CryptographicException)
        {
            return Current;
        }
        catch (JsonException)
        {
            return Current;
        }
        catch (IOException)
        {
            return Current;
        }
        finally
        {
            _ioGate.Release();
        }
    }

    public async Task SaveAsync(SessionState state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var json = JsonSerializer.Serialize(state, SessionJsonContext.Default.SessionState);
                var plainBytes = Encoding.UTF8.GetBytes(json);
                ct.ThrowIfCancellationRequested();
                var encrypted = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);

                var tempPath = $"{_filePath}.tmp";
                File.WriteAllBytes(tempPath, encrypted);
                File.Move(tempPath, _filePath, overwrite: true);
            }, ct).ConfigureAwait(false);

            lock (_stateGate)
            {
                _current = state;
            }
        }
        finally
        {
            _ioGate.Release();
        }

        StateChanged?.Invoke(this, state);
    }

    public async Task ClearAuthAsync(CancellationToken ct = default)
    {
        var updated = Current with
        {
            Token = null,
            LastGatePhone = null,
            BiometricKeyId = null,
        };

        await SaveAsync(updated, ct).ConfigureAwait(false);
    }
}
