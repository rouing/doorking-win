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
            if (!File.Exists(_filePath))
            {
                return Current;
            }

            var encrypted = await File.ReadAllBytesAsync(_filePath, ct).ConfigureAwait(false);
            if (encrypted.Length == 0)
            {
                return Current;
            }

            var decrypted = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(decrypted);
            var loaded = JsonSerializer.Deserialize(json, SessionJsonContext.Default.SessionState) ?? new SessionState();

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
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(state, SessionJsonContext.Default.SessionState);
            var plainBytes = Encoding.UTF8.GetBytes(json);
            var encrypted = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);

            var tempPath = $"{_filePath}.tmp";
            await File.WriteAllBytesAsync(tempPath, encrypted, ct).ConfigureAwait(false);
            File.Move(tempPath, _filePath, overwrite: true);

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
