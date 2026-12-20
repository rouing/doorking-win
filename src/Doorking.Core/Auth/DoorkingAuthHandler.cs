using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Doorking.Core.Models;

namespace Doorking.Core.Auth;

/// <summary>
/// Attaches origin-bound <c>Authorization: Bearer</c> tokens, adds <c>X-Client-Auth: bearer</c>
/// on sign-in/invite/SSO exchange endpoints, clears auth on <c>401</c>, signals forced password
/// changes on <c>403 { mustChangePassword: true }</c>, and coordinates interactive step-up retries
/// on <c>403 { stepUp: true }</c>.
/// </summary>
public sealed class DoorkingAuthHandler : DelegatingHandler
{
    public const string NoInteractiveStepUpHeader = "X-Doorking-No-Interactive-StepUp";
    public const int MaxBufferedBodyBytes = 256 * 1024;

    private static readonly HashSet<string> UnauthenticatedPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/auth/lookup",
        "/api/invite/check",
        "/api/invite",
        "/api/password-reset/request",
        "/api/server-info",
        "/api/sso/discover",
        "/api/sso/start",
        "/api/sso/native-exchange",
        "/api/sso/google-nonce",
        "/api/sso/google-id-token",
        "/api/social/start",
        "/api/social/native-exchange",
        "/api/social/google-nonce",
        "/api/social/google-id-token",
        "/api/passkey/options",
        "/api/passkey/session",
    };

    private static readonly HashSet<string> StepUpPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/me/step-up/options",
        "/api/me/step-up",
        "/api/me/step-up/biometric/options",
    };

    private static readonly HashSet<string> BearerIssuePaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/session",
        "/api/passkey/session",
        "/api/sso/native-exchange",
        "/api/sso/google-id-token",
        "/api/social/native-exchange",
        "/api/social/google-id-token",
        "/api/setup",
        "/api/invite",
    };

    private readonly ISessionStore _sessionStore;
    private int _clearingSession;

    public DoorkingAuthHandler(ISessionStore sessionStore, IStepUpCoordinator? stepUpCoordinator = null)
    {
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        StepUpCoordinator = stepUpCoordinator;
    }

    public DoorkingAuthHandler(
        ISessionStore sessionStore,
        HttpMessageHandler innerHandler,
        IStepUpCoordinator? stepUpCoordinator = null)
        : base(innerHandler)
    {
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        StepUpCoordinator = stepUpCoordinator;
    }

    public IStepUpCoordinator? StepUpCoordinator { get; set; }

    public event EventHandler? SessionExpired;
    public event EventHandler? MustChangePasswordRequired;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var skipInteractiveStepUp = request.Headers.Contains(NoInteractiveStepUpHeader);
        if (skipInteractiveStepUp)
        {
            request.Headers.Remove(NoInteractiveStepUpHeader);
        }

        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        var isUnauthenticated = IsUnauthenticatedRequest(request.Method, path);
        var state = _sessionStore.Current;
        var originMatches = ServerUrlHelper.OriginsMatch(request.RequestUri, state.ServerUrl);

        if (request.Headers.Authorization is null
            && !isUnauthenticated
            && originMatches
            && !string.IsNullOrWhiteSpace(state.Token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", state.Token);
        }

        if (request.Method == HttpMethod.Post
            && BearerIssuePaths.Contains(path)
            && !request.Headers.Contains("X-Client-Auth"))
        {
            request.Headers.TryAddWithoutValidation("X-Client-Auth", "bearer");
        }

        // Buffer request body before sending only when content exists on a body-bearing request
        // that is eligible for interactive 403 step-up retry.
        byte[]? bufferedContent = null;
        List<KeyValuePair<string, IEnumerable<string>>>? contentHeaders = null;
        var canRetryStepUp = false;

        if (!isUnauthenticated
            && originMatches
            && !skipInteractiveStepUp
            && StepUpCoordinator is not null)
        {
            canRetryStepUp = !StepUpPaths.Contains(path);
            if (canRetryStepUp
                && request.Content is not null
                && request.Method != HttpMethod.Get
                && request.Method != HttpMethod.Head)
            {
                var originalContent = request.Content;
                var (bytes, headers, replacementContent) = await TryBufferRequestContentAsync(
                    originalContent,
                    cancellationToken).ConfigureAwait(false);
                if (bytes is not null && headers is not null)
                {
                    bufferedContent = bytes;
                    contentHeaders = headers;
                    request.Content = CreateBufferedContent(bufferedContent, contentHeaders);
                    originalContent.Dispose();
                }
                else
                {
                    // Skip replay retry when request body exceeds the 256 KiB cap.
                    if (replacementContent is not null)
                    {
                        request.Content = replacementContent;
                    }

                    canRetryStepUp = false;
                }
            }
        }

        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized
            && !isUnauthenticated
            && originMatches
            && !string.IsNullOrWhiteSpace(state.Token))
        {
            await HandleUnauthorizedAsync(cancellationToken).ConfigureAwait(false);
            return response;
        }

        if (response.StatusCode == HttpStatusCode.Forbidden && !isUnauthenticated && originMatches)
        {
            var errorBody = await TryReadApiErrorAsync(response, cancellationToken).ConfigureAwait(false);
            if (errorBody?.MustChangePassword == true)
            {
                MustChangePasswordRequired?.Invoke(this, EventArgs.Empty);
                return response;
            }

            var coordinator = StepUpCoordinator;
            if (errorBody?.StepUp == true && canRetryStepUp && coordinator is not null)
            {
                var challenge = new StepUpChallenge(
                    errorBody.Error,
                    errorBody.HasPasskey,
                    errorBody.CanUsePassword);

                var confirmed = await coordinator.RequestStepUpAsync(challenge, cancellationToken).ConfigureAwait(false);
                if (confirmed)
                {
                    var retryState = _sessionStore.Current;
                    var retryOriginMatches = ServerUrlHelper.OriginsMatch(request.RequestUri, retryState.ServerUrl);
                    if (!retryOriginMatches || !retryState.HasToken)
                    {
                        return response;
                    }

                    using var retryRequest = CloneRequest(request, bufferedContent, contentHeaders);
                    retryRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", retryState.Token);

                    response.Dispose();
                    var retryResponse = await base.SendAsync(retryRequest, cancellationToken).ConfigureAwait(false);
                    if (retryResponse.StatusCode == HttpStatusCode.Unauthorized
                        && retryOriginMatches
                        && !string.IsNullOrWhiteSpace(retryState.Token))
                    {
                        await HandleUnauthorizedAsync(cancellationToken).ConfigureAwait(false);
                    }

                    return retryResponse;
                }
            }
        }

        return response;
    }

    private async Task HandleUnauthorizedAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _clearingSession, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (_sessionStore.Current.HasToken)
            {
                await _sessionStore.ClearAuthAsync(cancellationToken).ConfigureAwait(false);
                SessionExpired?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            Volatile.Write(ref _clearingSession, 0);
        }
    }

    private static async Task<(
        byte[]? Bytes,
        List<KeyValuePair<string, IEnumerable<string>>>? Headers,
        HttpContent? ReplacementContent)> TryBufferRequestContentAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is > MaxBufferedBodyBytes)
        {
            return (null, null, null);
        }

        var headers = content.Headers.ToList();
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var transferred = false;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[Math.Min(16_384, MaxBufferedBodyBytes + 1)];

            while (true)
            {
                var remainingAllowed = (MaxBufferedBodyBytes + 1) - (int)buffer.Length;
                var toRead = Math.Min(chunk.Length, remainingAllowed);
                var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return (buffer.ToArray(), headers, null);
                }

                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxBufferedBodyBytes)
                {
                    var replacement = new StreamContent(new PrefixedStream(buffer.ToArray(), stream));
                    foreach (var header in headers)
                    {
                        replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }

                    transferred = true;
                    return (null, null, replacement);
                }
            }
        }
        finally
        {
            if (!transferred)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed class PrefixedStream(byte[] prefix, Stream remainder) : Stream
    {
        private int _prefixOffset;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_prefixOffset < prefix.Length)
            {
                var toCopy = Math.Min(count, prefix.Length - _prefixOffset);
                Buffer.BlockCopy(prefix, _prefixOffset, buffer, offset, toCopy);
                _prefixOffset += toCopy;
                return toCopy;
            }

            return remainder.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            if (_prefixOffset < prefix.Length)
            {
                var toCopy = Math.Min(buffer.Length, prefix.Length - _prefixOffset);
                prefix.AsMemory(_prefixOffset, toCopy).CopyTo(buffer);
                _prefixOffset += toCopy;
                return toCopy;
            }

            return await remainder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            await ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                remainder.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await remainder.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal static bool IsUnauthenticatedRequest(HttpMethod method, string path)
    {
        if (method == HttpMethod.Post && string.Equals(path, "/api/session", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return UnauthenticatedPaths.Contains(path);
    }

    private static ByteArrayContent CreateBufferedContent(
        byte[] bytes,
        List<KeyValuePair<string, IEnumerable<string>>> headers)
    {
        var content = new ByteArrayContent(bytes);
        foreach (var header in headers)
        {
            content.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return content;
    }

    private static HttpRequestMessage CloneRequest(
        HttpRequestMessage original,
        byte[]? bufferedContent,
        List<KeyValuePair<string, IEnumerable<string>>>? contentHeaders)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy,
        };

        foreach (var header in original.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (bufferedContent is not null && contentHeaders is not null)
        {
            clone.Content = CreateBufferedContent(bufferedContent, contentHeaders);
        }

        return clone;
    }

    private static async Task<ApiErrorResponse?> TryReadApiErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var originalHeaders = response.Content.Headers.ToList();
        response.Content = CreateBufferedContent(bytes, originalHeaders);

        if (bytes.Length == 0 || bytes.Length > 16_384)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(bytes, DoorkingJsonContext.Default.ApiErrorResponse);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
