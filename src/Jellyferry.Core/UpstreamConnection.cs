using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// One response from the debrid service, with a limit on how long it may stay silent.
/// </summary>
internal sealed class UpstreamConnection : IDisposable
{
    private readonly CancellationTokenSource _stall;
    private readonly TimeSpan _stallTimeout;
    private Stream? _body;

    private UpstreamConnection(HttpResponseMessage response, CancellationTokenSource stall, TimeSpan stallTimeout)
    {
        Response = response;
        _stall = stall;
        _stallTimeout = stallTimeout;
    }

    /// <summary>
    /// Gets the response.
    /// </summary>
    public HttpResponseMessage Response { get; }

    /// <summary>
    /// Gets a value indicating whether the response is the requested file, and not an error.
    /// </summary>
    public bool IsMedia
        => Response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable
            || (Response.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent && !IsWebPage);

    // A file host may answer a dead link with a normal web page.
    private bool IsWebPage => Response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json";

    /// <summary>
    /// Opens a connection and waits for the response headers.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="request">The request.</param>
    /// <param name="stallTimeout">How long the service may stay silent.</param>
    /// <param name="cancellationToken">The client's cancellation token.</param>
    /// <returns>The connection.</returns>
    public static async Task<UpstreamConnection> OpenAsync(HttpClient httpClient, HttpRequestMessage request, TimeSpan stallTimeout, CancellationToken cancellationToken)
    {
        var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            stall.CancelAfter(stallTimeout);
            var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false);
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
            return new UpstreamConnection(response, stall, stallTimeout);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stall.Dispose();
            throw new IOException("The debrid service did not answer in time.");
        }
        catch
        {
            stall.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Checks that this response continues a file exactly where an earlier one stopped.
    /// </summary>
    /// <param name="expected">The range that was asked for, with the file's full size.</param>
    /// <returns>Whether the bytes can be joined.</returns>
    public bool Continues(ContentRangeHeaderValue expected)
        => Response.StatusCode == HttpStatusCode.PartialContent
            && EqualityComparer<ContentRangeHeaderValue>.Default.Equals(Response.Content.Headers.ContentRange, expected);

    /// <summary>
    /// Reads the next bytes.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <param name="cancellationToken">The client's cancellation token.</param>
    /// <returns>The number of bytes, or 0 at the end.</returns>
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        // The limit covers reads only: a paused player may leave the connection idle for as long as it likes.
        try
        {
            _stall.CancelAfter(_stallTimeout);
            _body ??= await Response.Content.ReadAsStreamAsync(_stall.Token).ConfigureAwait(false);
            var count = await _body.ReadAsync(buffer, _stall.Token).ConfigureAwait(false);
            _stall.CancelAfter(Timeout.InfiniteTimeSpan);
            return count;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The debrid service stopped sending.");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Response.Dispose();
        _stall.Dispose();
    }
}
