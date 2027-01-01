using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The relay endpoint, and the admin endpoints that produce .strm contents.
/// </summary>
[ApiController]
[Route("Jellyferry")]
public class RelayController : ControllerBase
{
    /// <summary>
    /// The path that identifies relay URLs.
    /// </summary>
    internal const string StreamPath = "/Jellyferry/Stream/";

    private readonly DebridAccounts _accounts;
    private readonly StreamRelay _relay;
    private readonly UrlSigner _signer;
    private readonly RelayUrls _urls;

    /// <summary>
    /// Initializes a new instance of the <see cref="RelayController"/> class.
    /// </summary>
    /// <param name="accounts">The debrid accounts.</param>
    /// <param name="relay">The relay.</param>
    /// <param name="signer">The URL signer.</param>
    /// <param name="urls">Builds the relay URLs.</param>
    public RelayController(DebridAccounts accounts, StreamRelay relay, UrlSigner signer, RelayUrls urls)
    {
        _accounts = accounts;
        _relay = relay;
        _signer = signer;
        _urls = urls;
    }

    /// <summary>
    /// Checks whether a media source points at the relay.
    /// </summary>
    /// <param name="path">The media source's path.</param>
    /// <returns>Whether it is a relay URL.</returns>
    internal static bool IsRelayPath(string? path)
        => path?.Contains(StreamPath, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Reads the file ID from a relay URL.
    /// </summary>
    /// <param name="path">The path or URL of a media source.</param>
    /// <returns>The file ID, or null.</returns>
    internal static string? GetFileId(string? path)
        => IsRelayPath(path) ? path![(path!.IndexOf(StreamPath, StringComparison.OrdinalIgnoreCase) + StreamPath.Length)..].Split('?')[0] : null;

    /// <summary>
    /// Streams a file to Jellyfin itself or its ffmpeg process.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <param name="sig">The signature.</param>
    /// <returns>A task that ends with the response.</returns>
    [HttpGet("Stream/{fileId}")]
    [HttpHead("Stream/{fileId}")]
    [AllowAnonymous]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task Stream([FromRoute] string fileId, [FromQuery] string? sig)
    {
        // Clients never need this endpoint, so a leaked URL is useless from another machine.
        if (!IsSameMachine(HttpContext.Connection) || !_signer.Verify(fileId, sig))
        {
            Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await _relay.RelayAsync(fileId, HttpContext).ConfigureAwait(false);
    }

    /// <summary>
    /// Lists the torrents in the accounts.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The torrents.</returns>
    [HttpGet("Torrents")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<IReadOnlyList<DebridTorrent>>> GetTorrents(CancellationToken cancellationToken)
        => await RunAsync<IReadOnlyList<DebridTorrent>>(async () =>
        {
            var lists = await Task.WhenAll(_accounts.Active.Select(a => a.ListTorrentsAsync(cancellationToken))).ConfigureAwait(false);
            return lists.SelectMany(l => l).ToList();
        }).ConfigureAwait(false);

    /// <summary>
    /// Lists the files of a torrent.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files.</returns>
    [HttpGet("Torrents/{torrentId}/Files")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<IReadOnlyList<DebridFile>>> GetFiles([FromRoute] string torrentId, CancellationToken cancellationToken)
        => await RunAsync(() => _accounts.Get(torrentId).ListFilesAsync(torrentId, cancellationToken)).ConfigureAwait(false);

    /// <summary>
    /// Gets the text to put in a .strm file.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <returns>The signed relay URL.</returns>
    [HttpGet("Files/{fileId}/Strm")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult GetStrm([FromRoute] string fileId)
    {
        if (!FileId.TryParse(fileId, out _, out _))
        {
            return BadRequest();
        }

        return Content(_urls.Create(fileId), MediaTypeNames.Text.Plain);
    }

    private static bool IsSameMachine(ConnectionInfo connection)
        => connection.RemoteIpAddress is { } remote
            && (IPAddress.IsLoopback(remote) || remote.Equals(connection.LocalIpAddress));

    private async Task<ActionResult<T>> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action().ConfigureAwait(false));
        }
        catch (DebridException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
