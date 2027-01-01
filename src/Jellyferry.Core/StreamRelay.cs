using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using ContentRangeHeaderValue = System.Net.Http.Headers.ContentRangeHeaderValue;
using RangeHeaderValue = System.Net.Http.Headers.RangeHeaderValue;

namespace Jellyferry.Core;

/// <summary>
/// Streams a file from the debrid service through this server, replacing dead links and broken connections on the way.
/// </summary>
public sealed class StreamRelay : IDisposable
{
    private const int BufferSize = 128 * 1024;

    // A connection must deliver this much before its failure stops counting against the retry limit.
    private const int UsefulProgress = 1024 * 1024;

    // Waiting for a broken account is pointless when another one has the file.
    private const int AttemptsWithCopy = 2;

    private static readonly string[] _requestHeaders = [HeaderNames.Range, HeaderNames.IfRange];

    private static readonly string[] _contentHeaders =
    [
        HeaderNames.ContentType,
        HeaderNames.ContentLength,
        HeaderNames.ContentRange,
        HeaderNames.LastModified
    ];

    private readonly LinkCache _links;
    private readonly HttpClient _httpClient;
    private readonly RelayOptions _options;
    private readonly ILogger<StreamRelay> _logger;
    private readonly ConcurrencyLimiter _connections;
    private readonly StreamActivity _activity = new(TimeProvider.System);
    private readonly Func<string, IReadOnlyList<string>> _getCopies;
    private readonly ConcurrentDictionary<string, (string Copy, DateTimeOffset Until)> _detours = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamRelay"/> class.
    /// </summary>
    /// <param name="links">The resolved links.</param>
    /// <param name="httpClient">The HTTP client for media. It must have no overall timeout.</param>
    /// <param name="options">The limits.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="getCopies">Lists the same file in other accounts.</param>
    public StreamRelay(LinkCache links, HttpClient httpClient, RelayOptions options, ILogger<StreamRelay> logger, Func<string, IReadOnlyList<string>>? getCopies = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _links = links;
        _httpClient = httpClient;
        _options = options;
        _logger = logger;
        _getCopies = getCopies ?? (_ => []);
        _connections = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = MaxConnections,
            QueueLimit = 1000,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
    }

    /// <summary>
    /// Gets the most connections that can be open at once.
    /// </summary>
    public int MaxConnections => Math.Max(1, _options.MaxConnections);

    /// <summary>
    /// Gets the connections that are open now.
    /// </summary>
    public int OpenConnections => MaxConnections - (int)(_connections.GetStatistics()?.CurrentAvailablePermits ?? MaxConnections);

    /// <summary>
    /// Lists the files that were streamed in the last minutes.
    /// </summary>
    /// <returns>The files, the latest first.</returns>
    public IReadOnlyList<FileActivity> ListActivity()
        => _activity.List().Select(a => _detours.TryGetValue(a.FileId, out var detour) && detour.Until > DateTimeOffset.UtcNow ? a with { Service = DebridService.Of(detour.Copy) } : a).ToList();

    /// <summary>
    /// Relays one request. The caller must already have checked the signature.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <param name="context">The HTTP context.</param>
    /// <returns>A task that ends with the response.</returns>
    public async Task RelayAsync(string fileId, HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var aborted = context.RequestAborted;
        try
        {
            using var permit = await AcquireAsync(aborted).ConfigureAwait(false);
            if (permit is not { IsAcquired: true })
            {
                _logger.LogWarning("Refused file {FileId}: all {Limit} debrid connections are in use", fileId, _options.MaxConnections);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "10";
                return;
            }

            using var activity = _activity.Open(fileId);
            await SendAsync(fileId, context, activity, aborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            _logger.LogDebug("The client left while streaming file {FileId}", fileId);
        }
        catch (DebridException ex)
        {
            _logger.LogWarning("Could not stream file {FileId}: {Reason}", fileId, ex.Message);
            Fail(context);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _connections.Dispose();

    private static void CopyHeaders(HttpResponseMessage source, HttpResponse target)
    {
        target.StatusCode = (int)source.StatusCode;
        foreach (var name in _contentHeaders)
        {
            if (source.Content.Headers.TryGetValues(name, out var values))
            {
                target.Headers[name] = string.Join(", ", values);
            }
        }

        if (source.Headers.ETag is { } etag)
        {
            target.Headers[HeaderNames.ETag] = etag.ToString();
        }

        target.Headers[HeaderNames.AcceptRanges] = "bytes";
        target.Headers[HeaderNames.CacheControl] = "no-store";
    }

    /// <summary>
    /// Works out which bytes of the file a response holds, or null if a broken response could not be continued.
    /// </summary>
    private static ContentRangeHeaderValue? GetRange(HttpResponseMessage response)
    {
        var headers = response.Content.Headers;
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return headers.ContentLength is > 0 and var length ? new ContentRangeHeaderValue(0, length - 1, length) : null;
        }

        return headers.ContentRange is { HasRange: true, HasLength: true } range ? range : null;
    }

    private static void Fail(HttpContext context)
    {
        if (context.Response.HasStarted)
        {
            // Cut the connection, so a short body is never mistaken for a complete one.
            context.Abort();
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status502BadGateway;
    }

    private async Task<RateLimitLease?> AcquireAsync(CancellationToken aborted)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(aborted);
        timeout.CancelAfter(_options.QueueTimeout);
        try
        {
            return await _connections.AcquireAsync(1, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!aborted.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task SendAsync(string fileId, HttpContext context, StreamActivity.Connection activity, CancellationToken aborted)
    {
        var isHead = HttpMethods.IsHead(context.Request.Method);
        var attempts = new Attempts(_options);
        var connection = await OpenAsync(fileId, CreateFirstRequest, null, attempts, aborted).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            CopyHeaders(connection.Response, context.Response);
            if (connection.Response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                context.Response.ContentLength = 0;
                return;
            }

            if (isHead)
            {
                return;
            }

            var range = GetRange(connection.Response);
            var remaining = connection.Response.Content.Headers.ContentLength;
            while (remaining is not 0)
            {
                var count = 0;
                string? failure = null;
                try
                {
                    count = await connection.ReadAsync(buffer, aborted).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or HttpRequestException)
                {
                    // The exception text can name the upstream host, so keep only its type.
                    failure = ex.GetType().Name;
                }

                if (count > 0)
                {
                    await context.Response.Body.WriteAsync(buffer.AsMemory(0, count), aborted).ConfigureAwait(false);
                    remaining -= count;
                    attempts.AddProgress(count);
                    activity.AddBytes(count);
                    continue;
                }

                if (remaining is null && failure is null)
                {
                    return;
                }

                if (remaining is null || range is null)
                {
                    throw new DebridException("The stream broke and cannot be continued.");
                }

                var next = new ContentRangeHeaderValue(range.To!.Value - remaining.Value + 1, range.To.Value, range.Length!.Value);
                _logger.LogInformation("The stream for file {FileId} broke ({Failure}); continuing at byte {Offset}", fileId, failure ?? "early end", next.From);
                activity.AddInterruption();
                connection.Dispose();
                connection = await OpenAsync(fileId, link => CreateNextRequest(link, next), next, attempts, aborted).ConfigureAwait(false);
            }
        }
        catch (IOException) when (!aborted.IsCancellationRequested)
        {
            // Only writes to the client can end up here, and there is nobody left to answer.
            context.Abort();
        }
        finally
        {
            connection.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }

        HttpRequestMessage CreateFirstRequest(Uri link)
        {
            var request = new HttpRequestMessage(isHead ? HttpMethod.Head : HttpMethod.Get, link);
            foreach (var name in _requestHeaders)
            {
                if (context.Request.Headers.TryGetValue(name, out var value))
                {
                    request.Headers.TryAddWithoutValidation(name, value.ToString());
                }
            }

            return request;
        }

        static HttpRequestMessage CreateNextRequest(Uri link, ContentRangeHeaderValue range)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, link);
            request.Headers.Range = new RangeHeaderValue(range.From, range.To);
            return request;
        }
    }

    /// <summary>
    /// Opens a connection to the file, or to its copy in another account if this one fails.
    /// </summary>
    private async Task<UpstreamConnection> OpenAsync(
        string fileId,
        Func<Uri, HttpRequestMessage> createRequest,
        ContentRangeHeaderValue? expected,
        Attempts attempts,
        CancellationToken aborted)
    {
        // A player opens many connections, and not each of them should wait for the same failure.
        var copies = _getCopies(fileId);
        var isDetour = _detours.TryGetValue(fileId, out var detour) && copies.Count > 0 && detour.Until > DateTimeOffset.UtcNow;
        DebridException? problem = null;
        attempts.Limit = copies.Count > 0 ? AttemptsWithCopy : int.MaxValue;
        if (!isDetour)
        {
            _detours.TryRemove(fileId, out _);
            try
            {
                return await OpenOneAsync(fileId, createRequest, expected, attempts, aborted).ConfigureAwait(false);
            }
            catch (DebridException ex)
            {
                problem = ex;
            }
        }

        foreach (var copy in copies.OrderByDescending(c => isDetour && c == detour.Copy))
        {
            try
            {
                attempts.Reset();
                var connection = await OpenOneAsync(copy, createRequest, expected, attempts, aborted).ConfigureAwait(false);
                if (!isDetour || detour.Copy != copy)
                {
                    _logger.LogWarning("File {FileId} plays from {Service} for now: {Reason}", fileId, DebridService.Of(copy).Name, problem?.Message ?? "the other copy failed");
                    _detours[fileId] = (copy, DateTimeOffset.UtcNow + _options.DetourTime);
                }

                return connection;
            }
            catch (DebridException ex)
            {
                problem ??= ex;
            }
        }

        if (isDetour)
        {
            // The copy failed too. Perhaps the first account is back.
            _detours.TryRemove(fileId, out _);
            attempts.Reset();
            return await OpenOneAsync(fileId, createRequest, expected, attempts, aborted).ConfigureAwait(false);
        }

        throw problem!;
    }

    /// <summary>
    /// Opens a connection to one file, getting a new link after each failure.
    /// </summary>
    private async Task<UpstreamConnection> OpenOneAsync(
        string fileId,
        Func<Uri, HttpRequestMessage> createRequest,
        ContentRangeHeaderValue? expected,
        Attempts attempts,
        CancellationToken aborted)
    {
        while (true)
        {
            await attempts.StartAsync(aborted).ConfigureAwait(false);

            Uri link;
            try
            {
                link = await _links.GetAsync(fileId, aborted).ConfigureAwait(false);
            }
            catch (DebridException ex) when (ex.IsTransient && attempts.CanRetry)
            {
                _logger.LogInformation("Retrying the link for file {FileId}: {Reason}", fileId, ex.Message);
                continue;
            }

            string failure;
            try
            {
                using var request = createRequest(link);
                var connection = await UpstreamConnection.OpenAsync(_httpClient, request, _options.StallTimeout, aborted).ConfigureAwait(false);
                if (connection.IsMedia && (expected is null || connection.Continues(expected)))
                {
                    return connection;
                }

                var isOtherFile = connection.IsMedia;
                failure = "HTTP " + ((int)connection.Response.StatusCode).ToString(CultureInfo.InvariantCulture);
                connection.Dispose();
                if (isOtherFile)
                {
                    _links.Invalidate(fileId, link);
                    throw new DebridException("The file changed on the debrid service, so the stream cannot be continued.");
                }
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                failure = ex.GetType().Name;
            }

            _links.Invalidate(fileId, link);
            if (!attempts.CanRetry)
            {
                throw new DebridException("The debrid service failed repeatedly, last with " + failure + ".");
            }

            _logger.LogInformation("The link for file {FileId} failed ({Failure}); getting a new one", fileId, failure);
        }
    }

    /// <summary>
    /// Counts failures in a row, and spaces out the retries.
    /// </summary>
    private sealed class Attempts(RelayOptions options)
    {
        private int _started;
        private long _progress;

        public int Limit { get; set; } = int.MaxValue;

        public bool CanRetry => _started < Math.Min(Limit, options.MaxAttempts);

        public void Reset()
        {
            _started = 0;
            _progress = 0;
        }

        public void AddProgress(int count)
        {
            _progress += count;
            if (_progress >= UsefulProgress)
            {
                _started = 0;
            }
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            if (!CanRetry)
            {
                throw new DebridException("The debrid service keeps dropping the connection.");
            }

            _progress = 0;
            _started++;
            if (_started > 2)
            {
                await Task.Delay(options.RetryDelay * Math.Pow(2, _started - 3), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
