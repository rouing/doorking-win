using System.Net;
using System.Net.Http.Headers;
using Doorking.Core.Models;
using Doorking.Core.Network;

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

    /// <summary>Per-request override for the step-up replay buffer cap in bytes (default <see cref="MaxBufferedBodyBytes"/>).</summary>
    public static readonly HttpRequestOptionsKey<int> MaxBufferedBodyBytesOption = new("Doorking.Auth.MaxBufferedBodyBytes");

    /// <summary>Per-request deadline override (default <see cref="DefaultRequestTimeout"/>), covering response body buffering unless <see cref="StreamResponseOption"/> is <see langword="true"/>.</summary>
    public static readonly HttpRequestOptionsKey<TimeSpan> RequestTimeoutOption = new("Doorking.Auth.RequestTimeout");

    /// <summary>When <see langword="true"/>, returns successful responses once headers arrive so callers can stream the body without buffering it under the request deadline.</summary>
    public static readonly HttpRequestOptionsKey<bool> StreamResponseOption = new("Doorking.Auth.StreamResponse");

    private static readonly HashSet<string> UnauthenticatedPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/api/auth/lookup",
        "/api/invite/check",
        "/api/invite",
        "/api/password-reset/request",
        "/api/server-info",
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

    /// <summary>Default per-attempt send deadline when <see cref="RequestTimeoutOption"/> is not set on the request. Covers response body buffering unless <see cref="StreamResponseOption"/> is <see langword="true"/>.</summary>
    public TimeSpan DefaultRequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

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

        var maxBufferedBodyBytes = request.Options.TryGetValue(MaxBufferedBodyBytesOption, out var customMaxBytes)
            && customMaxBytes > 0
            ? customMaxBytes
            : MaxBufferedBodyBytes;
        var requestTimeout = request.Options.TryGetValue(RequestTimeoutOption, out var customTimeout)
            ? customTimeout
            : DefaultRequestTimeout;
        var streamResponse = request.Options.TryGetValue(StreamResponseOption, out var customStreamResponse)
            && customStreamResponse;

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
                    maxBufferedBodyBytes,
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
                    // Skip replay retry when request body exceeds the configured cap.
                    if (replacementContent is not null)
                    {
                        request.Content = replacementContent;
                    }

                    canRetryStepUp = false;
                }
            }
        }

        var clearAuthOnUnauthorized = !isUnauthenticated
            && originMatches
            && !string.IsNullOrWhiteSpace(state.Token);
        var response = await SendWithDeadlineAsync(
            request, requestTimeout, streamResponse, clearAuthOnUnauthorized, cancellationToken).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Forbidden && !isUnauthenticated && originMatches)
        {
            var errorBody = await TryReadApiErrorAsync(response, cancellationToken).ConfigureAwait(false);
            if (errorBody?.MustChangePassword == true)
            {
                // A late reply to an earlier sign-in says nothing about the current one.
                if (request.Headers.Authorization?.Parameter == _sessionStore.Current.Token)
                {
                    MustChangePasswordRequired?.Invoke(this, EventArgs.Empty);
                }

                return response;
            }

            var coordinator = StepUpCoordinator;
            if (errorBody?.StepUp == true
                && canRetryStepUp
                && coordinator is not null
                && request.Headers.Authorization?.Parameter is { } token)
            {
                var challenge = new StepUpChallenge(
                    state.ServerUrl,
                    errorBody.Error,
                    errorBody.HasPasskey,
                    errorBody.CanUsePassword);

                // The copy keeps the original token. Another sign-in since then must not send this user's request.
                if (await ConfirmIdentityAsync(coordinator, challenge, token, cancellationToken).ConfigureAwait(false)
                    && _sessionStore.Current.IsSignIn(challenge.ServerUrl, token))
                {
                    using var retryRequest = CloneRequest(request, bufferedContent, contentHeaders);

                    response.Dispose();
                    return await SendWithDeadlineAsync(
                        retryRequest, requestTimeout, streamResponse, clearAuthOnUnauthorized: true, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        return response;
    }

    /// <summary>Asks the user to confirm their identity. The question is cancelled if their sign-in ends meanwhile.</summary>
    private async Task<bool> ConfirmIdentityAsync(
        IStepUpCoordinator coordinator,
        StepUpChallenge challenge,
        string token,
        CancellationToken cancellationToken)
    {
        // Not disposed, because the store can still report a change on another thread while this ends.
        var ended = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ended.Token);

        void OnStateChanged(object? sender, SessionState state)
        {
            if (!state.IsSignIn(challenge.ServerUrl, token))
            {
                ended.Cancel();
            }
        }

        _sessionStore.StateChanged += OnStateChanged;
        try
        {
            return _sessionStore.Current.IsSignIn(challenge.ServerUrl, token)
                && await coordinator.RequestStepUpAsync(challenge, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ended.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _sessionStore.StateChanged -= OnStateChanged;
        }
    }

    // Ends only the sign-in that sent the request. A late reply must not sign out the next user.
    private async Task HandleUnauthorizedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = request.Headers.Authorization?.Parameter;
        if (string.IsNullOrWhiteSpace(token) || _sessionStore.Current.Token != token)
        {
            return;
        }

        var cleared = false;
        await _sessionStore.UpdateAsync(
            current =>
            {
                cleared = current.Token == token;
                return cleared ? current.WithoutAuth() : current;
            },
            cancellationToken).ConfigureAwait(false);
        if (cleared)
        {
            SessionExpired?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task<HttpResponseMessage> SendWithDeadlineAsync(
        HttpRequestMessage request,
        TimeSpan timeout,
        bool streamResponse,
        bool clearAuthOnUnauthorized,
        CancellationToken cancellationToken)
    {
        if (timeout == Timeout.InfiniteTimeSpan || timeout <= TimeSpan.Zero)
        {
            var unboundedResponse = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (clearAuthOnUnauthorized && unboundedResponse.StatusCode == HttpStatusCode.Unauthorized)
            {
                await HandleUnauthorizedAsync(request, cancellationToken).ConfigureAwait(false);
            }

            return unboundedResponse;
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        HttpResponseMessage? response = null;
        try
        {
            response = await base.SendAsync(request, linkedCts.Token).ConfigureAwait(false);
            if (clearAuthOnUnauthorized && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Clear auth before buffering so a stalled or broken 401 body cannot keep an expired session alive.
                await HandleUnauthorizedAsync(request, cancellationToken).ConfigureAwait(false);
            }

            if (!streamResponse || !response.IsSuccessStatusCode)
            {
                await response.Content.LoadIntoBufferAsync(linkedCts.Token).ConfigureAwait(false);
            }

            return response;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            response?.Dispose();
            throw new TaskCanceledException(
                $"The request timed out after {timeout.TotalSeconds:0.#} seconds.",
                new TimeoutException($"The request timed out after {timeout.TotalSeconds:0.#} seconds.", ex),
                cancellationToken);
        }
        catch
        {
            response?.Dispose();
            throw;
        }
    }

    private static async Task<(
        byte[]? Bytes,
        List<KeyValuePair<string, IEnumerable<string>>>? Headers,
        HttpContent? ReplacementContent)> TryBufferRequestContentAsync(
        HttpContent content,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long contentLength && contentLength > maxBytes)
        {
            return (null, null, null);
        }

        var headers = content.Headers.ToList();
        var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var transferred = false;
        try
        {
            using var buffer = new MemoryStream();
            var limitPlusOne = maxBytes < int.MaxValue ? maxBytes + 1L : maxBytes;
            var chunk = new byte[(int)Math.Min(16_384L, limitPlusOne)];

            while (true)
            {
                var remainingAllowed = limitPlusOne - buffer.Length;
                var toRead = (int)Math.Min(chunk.Length, remainingAllowed);
                var read = await stream.ReadAsync(chunk.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return (buffer.ToArray(), headers, null);
                }

                buffer.Write(chunk, 0, read);
                if (buffer.Length > maxBytes)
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

        return ApiErrorReader.Parse(bytes.AsSpan());
    }
}
