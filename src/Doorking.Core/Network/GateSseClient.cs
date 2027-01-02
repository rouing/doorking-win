using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Doorking.Core.Auth;
using Doorking.Core.Models;

namespace Doorking.Core.Network;

public abstract record GateStreamEvent
{
    public sealed record JobUpdate(JobDto Job) : GateStreamEvent;
    public sealed record StatusUpdate(PortalStatusReply Status) : GateStreamEvent;
    public sealed record GateUpdate(GateEventPayload Gate, bool IsInitialOnConnect) : GateStreamEvent;
}

/// <summary>
/// Server-Sent Events client backed by <see cref="SseParser"/> with a 256 KiB per-event payload guard,
/// exponential backoff reconnect (2s -&gt; 5s -&gt; 10s -&gt; 30s), and immediate termination on HTTP 401/403/404.
/// </summary>
public sealed class GateSseClient
{
    public const int MaxEventPayloadBytes = 256 * 1024;

    public static readonly IReadOnlyList<TimeSpan> DefaultBackoffSchedule =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
    ];

    private readonly HttpClient _httpClient;
    private readonly ISessionStore _sessionStore;
    private readonly IReadOnlyList<TimeSpan> _backoffSchedule;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;

    public GateSseClient(
        HttpClient httpClient,
        ISessionStore sessionStore,
        IReadOnlyList<TimeSpan>? backoffSchedule = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _sessionStore = sessionStore ?? throw new ArgumentNullException(nameof(sessionStore));
        _backoffSchedule = backoffSchedule is { Count: > 0 } ? backoffSchedule : DefaultBackoffSchedule;
        _delayAsync = delayAsync ?? Task.Delay;
    }

    public async IAsyncEnumerable<GateStreamEvent> StreamGateEventsAsync(
        string phone,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var path = $"api/gates/{Uri.EscapeDataString(phone)}/events";
        var seenAnyGateEvent = false;
        await foreach (var item in StreamRawAsync(path, ct).ConfigureAwait(false))
        {
            if (string.Equals(item.EventType, "job", StringComparison.Ordinal))
            {
                var payload = TryDeserializeJob(item.Data);
                if (payload?.Job is not null)
                {
                    yield return new GateStreamEvent.JobUpdate(payload.Job);
                }
            }
            else if (string.Equals(item.EventType, "status", StringComparison.Ordinal))
            {
                var status = TryDeserializeStatus(item.Data);
                if (status is not null)
                {
                    yield return new GateStreamEvent.StatusUpdate(status);
                }
            }
            else if (string.Equals(item.EventType, "gate", StringComparison.Ordinal))
            {
                var payload = TryDeserializeGate(item.Data);
                if (payload is not null)
                {
                    var isInitial = !seenAnyGateEvent;
                    seenAnyGateEvent = true;
                    yield return new GateStreamEvent.GateUpdate(payload, isInitial);
                }
            }
        }
    }

    public async IAsyncEnumerable<PortalStatusReply> StreamPortalEventsAsync(
        string phone,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var path = $"api/portal/gates/{Uri.EscapeDataString(phone)}/events";
        await foreach (var item in StreamRawAsync(path, ct).ConfigureAwait(false))
        {
            if (string.Equals(item.EventType, "status", StringComparison.Ordinal))
            {
                var status = TryDeserializeStatus(item.Data);
                if (status is not null)
                {
                    yield return status;
                }
            }
        }
    }

    internal async IAsyncEnumerable<SseItem<string>> StreamRawAsync(
        string relativePath,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var backoffIndex = 0;

        while (!ct.IsCancellationRequested)
        {
            var url = ResolveEventsUrl(relativePath);
            HttpResponseMessage? response = null;
            var receivedAnyEvent = false;
            var shouldStop = false;

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                request.Headers.Add(DoorkingAuthHandler.NoInteractiveStepUpHeader, "1");
                request.Options.Set(DoorkingAuthHandler.RequestTimeoutOption, Timeout.InfiniteTimeSpan);

                try
                {
                    response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    yield break;
                }
                catch (Exception)
                {
                    response = null;
                }

                if (response is not null && IsTerminalStatus(response.StatusCode))
                {
                    shouldStop = true;
                }
                else if (response is not null && response.IsSuccessStatusCode)
                {
                    Stream? rawStream = null;
                    try
                    {
                        rawStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        yield break;
                    }
                    catch (Exception)
                    {
                        rawStream = null;
                    }

                    if (rawStream is not null)
                    {
                        await using var ownedRawStream = rawStream;
                        await using var guardedStream = new BoundedSseEventStream(ownedRawStream, MaxEventPayloadBytes);
                        var parser = SseParser.Create(guardedStream, ParseBoundedItem);
                        await using var enumerator = parser.EnumerateAsync(ct).GetAsyncEnumerator(ct);

                        while (true)
                        {
                            bool moved;
                            try
                            {
                                moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (ct.IsCancellationRequested)
                            {
                                yield break;
                            }
                            catch (Exception)
                            {
                                break;
                            }

                            if (!moved)
                            {
                                break;
                            }

                            receivedAnyEvent = true;
                            backoffIndex = 0;
                            yield return enumerator.Current;
                        }
                    }
                }
            }
            finally
            {
                response?.Dispose();
            }

            if (shouldStop || ct.IsCancellationRequested)
            {
                yield break;
            }

            var delay = _backoffSchedule[Math.Min(backoffIndex, _backoffSchedule.Count - 1)];
            if (!receivedAnyEvent && backoffIndex < _backoffSchedule.Count - 1)
            {
                backoffIndex++;
            }

            try
            {
                await _delayAsync(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                yield break;
            }
        }
    }

    private Uri ResolveEventsUrl(string relativePath)
    {
        var normalizedBase = ServerUrlHelper.NormalizeServerUrl(_sessionStore.Current.ServerUrl);
        if (string.IsNullOrEmpty(normalizedBase) || !Uri.TryCreate(normalizedBase + "/", UriKind.Absolute, out var baseUri))
        {
            throw new InvalidOperationException("Server URL is not configured.");
        }

        return new Uri(baseUri, relativePath.TrimStart('/'));
    }

    private static bool IsTerminalStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound;

    private static string ParseBoundedItem(string eventType, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxEventPayloadBytes)
        {
            throw new InvalidDataException($"SSE event payload exceeded {MaxEventPayloadBytes} bytes.");
        }

        return Encoding.UTF8.GetString(data);
    }

    private static JobEventPayload? TryDeserializeJob(string data)
    {
        try
        {
            return JsonSerializer.Deserialize(data, DoorkingJsonContext.Default.JobEventPayload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static PortalStatusReply? TryDeserializeStatus(string data)
    {
        try
        {
            return JsonSerializer.Deserialize(data, DoorkingJsonContext.Default.PortalStatusReply);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GateEventPayload? TryDeserializeGate(string data)
    {
        try
        {
            return JsonSerializer.Deserialize(data, DoorkingJsonContext.Default.GateEventPayload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Enforces a hard upper bound on bytes accumulated per SSE event (and per comment line)
    /// before <see cref="SseParser"/> buffers them into memory.
    /// </summary>
    private sealed class BoundedSseEventStream : Stream
    {
        private readonly Stream _inner;
        private readonly int _maxEventBytes;
        private int _eventBytes;
        private int _lineBytes;
        private bool _atLineStart = true;
        private bool _inCommentLine;
        private bool _previousLineWasEmpty;

        public BoundedSseEventStream(Stream inner, int maxEventBytes)
        {
            _inner = inner;
            _maxEventBytes = maxEventBytes;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            InspectSpan(buffer.AsSpan(offset, read));
            return read;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            InspectSpan(buffer.Span[..read]);
            return read;
        }

        private void InspectSpan(ReadOnlySpan<byte> span)
        {
            foreach (var b in span)
            {
                if (b == (byte)'\r')
                {
                    continue;
                }

                if (b == (byte)'\n')
                {
                    var isEmptyLine = _atLineStart;
                    if (isEmptyLine)
                    {
                        _eventBytes = 0;
                    }

                    _previousLineWasEmpty = isEmptyLine;
                    _atLineStart = true;
                    _inCommentLine = false;
                    _lineBytes = 0;
                    continue;
                }

                if (_atLineStart)
                {
                    _atLineStart = false;
                    _inCommentLine = b == (byte)':';
                    _previousLineWasEmpty = false;
                }

                _lineBytes++;
                if (_lineBytes > _maxEventBytes)
                {
                    throw new InvalidDataException($"SSE line exceeded {_maxEventBytes} bytes.");
                }

                if (!_inCommentLine)
                {
                    _eventBytes++;
                    if (_eventBytes > _maxEventBytes)
                    {
                        throw new InvalidDataException($"SSE event exceeded {_maxEventBytes} bytes.");
                    }
                }
            }

            _ = _previousLineWasEmpty;
        }

        public override void Flush() => _inner.Flush();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private bool _disposed;

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await _inner.DisposeAsync().ConfigureAwait(false);
            }

            await base.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }
}
