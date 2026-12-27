using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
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

    private readonly IDebridProvider _provider;
    private readonly StreamRelay _relay;
    private readonly UrlSigner _signer;
    private readonly RelayUrls _urls;
    private readonly IApplicationPaths _paths;

    /// <summary>
    /// Initializes a new instance of the <see cref="RelayController"/> class.
    /// </summary>
    /// <param name="provider">The debrid provider.</param>
    /// <param name="relay">The relay.</param>
    /// <param name="signer">The URL signer.</param>
    /// <param name="urls">Builds the relay URLs.</param>
    /// <param name="paths">Jellyfin's folders.</param>
    public RelayController(IDebridProvider provider, StreamRelay relay, UrlSigner signer, RelayUrls urls, IApplicationPaths paths)
    {
        _provider = provider;
        _relay = relay;
        _signer = signer;
        _urls = urls;
        _paths = paths;
    }

    /// <summary>
    /// Checks whether a media source points at the relay.
    /// </summary>
    /// <param name="path">The media source's path.</param>
    /// <returns>Whether it is a relay URL.</returns>
    internal static bool IsRelayPath(string? path)
        => path?.Contains(StreamPath, StringComparison.OrdinalIgnoreCase) == true;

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
    /// Lists the torrents in the account.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The torrents.</returns>
    [HttpGet("Torrents")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<IReadOnlyList<DebridTorrent>>> GetTorrents(CancellationToken cancellationToken)
        => await RunAsync(() => _provider.ListTorrentsAsync(cancellationToken)).ConfigureAwait(false);

    /// <summary>
    /// Lists the files of a torrent.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files.</returns>
    [HttpGet("Torrents/{torrentId}/Files")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public async Task<ActionResult<IReadOnlyList<DebridFile>>> GetFiles([FromRoute] string torrentId, CancellationToken cancellationToken)
        => await RunAsync(() => _provider.ListFilesAsync(torrentId, cancellationToken)).ConfigureAwait(false);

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

    /// <summary>
    /// Gets the folder that sync manages.
    /// </summary>
    /// <returns>The full path, as JSON.</returns>
    [HttpGet("Folder")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<string> GetFolder() => new JsonResult(SyncTask.GetRoot(_paths));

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
