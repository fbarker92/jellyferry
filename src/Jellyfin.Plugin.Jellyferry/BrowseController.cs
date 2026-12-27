using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The endpoints behind the browse page. Replies never hold magnets, links or source addresses.
/// </summary>
[ApiController]
[Route("Jellyferry/Browse")]
[Authorize(Policy = Policies.RequiresElevation)]
public class BrowseController : ControllerBase
{
    private const int ShownAdditions = 20;

    private readonly CinemetaCatalog _catalog;
    private readonly ReleaseSearch _search;
    private readonly ReleaseAdder _adder;

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseController"/> class.
    /// </summary>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="search">Searches the connected sources.</param>
    /// <param name="adder">Adds releases to the debrid account.</param>
    public BrowseController(CinemetaCatalog catalog, ReleaseSearch search, ReleaseAdder adder)
    {
        _catalog = catalog;
        _search = search;
        _adder = adder;
    }

    /// <summary>
    /// Lists titles.
    /// </summary>
    /// <param name="shows">Whether to list shows instead of movies.</param>
    /// <param name="search">The search, or nothing for popular titles.</param>
    /// <param name="skip">How many titles to skip.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The titles.</returns>
    [HttpGet("Titles")]
    public Task<ActionResult<IReadOnlyList<CatalogItem>>> GetTitles(
        [FromQuery] bool shows,
        [FromQuery, StringLength(200)] string? search,
        [FromQuery, Range(0, 100_000)] int skip,
        CancellationToken cancellationToken)
        => RunAsync(() => _catalog.ListAsync(shows, search, skip, cancellationToken));

    /// <summary>
    /// Gets one title.
    /// </summary>
    /// <param name="id">The IMDb ID.</param>
    /// <param name="shows">Whether it is a show.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The title.</returns>
    [HttpGet("Titles/{id}")]
    public Task<ActionResult<CatalogTitle>> GetTitle([FromRoute] string id, [FromQuery] bool shows, CancellationToken cancellationToken)
        => RunAsync(() => _catalog.GetTitleAsync(shows, id, cancellationToken));

    /// <summary>
    /// Finds releases of a title.
    /// </summary>
    /// <param name="id">The IMDb ID.</param>
    /// <param name="shows">Whether it is a show.</param>
    /// <param name="season">The season of a show.</param>
    /// <param name="episode">The episode, or nothing for the whole season.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The releases.</returns>
    [HttpGet("Titles/{id}/Releases")]
    public async Task<ActionResult<SearchResult>> GetReleases(
        [FromRoute] string id,
        [FromQuery] bool shows,
        [FromQuery, Range(0, 9999)] int? season,
        [FromQuery, Range(1, 9999)] int? episode,
        CancellationToken cancellationToken)
    {
        if (shows && season is null)
        {
            return Problem("Choose a season first.", statusCode: StatusCodes.Status400BadRequest);
        }

        return await RunAsync(async () =>
        {
            var title = await _catalog.GetTitleAsync(shows, id, cancellationToken).ConfigureAwait(false);
            return await _search.FindAsync(new ReleaseQuery(title, shows ? season : null, shows ? episode : null), cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a release from an earlier search to the debrid account.
    /// </summary>
    /// <param name="releaseId">The ID from the search result.</param>
    /// <param name="library">The library for the title, or nothing to leave an earlier choice as it is.</param>
    /// <returns>What was added.</returns>
    [HttpPost("Releases/{releaseId}/Add")]
    public Task<ActionResult<AddedRelease>> Add([FromRoute] string releaseId, [FromQuery] LibraryChoice? library)
    {
        // Not tied to the request: closing the page must not leave a half-added torrent.
        return RunAsync(() => _adder.AddAsync(releaseId, library, CancellationToken.None));
    }

    /// <summary>
    /// Lists the latest additions.
    /// </summary>
    /// <returns>The additions, newest first.</returns>
    [HttpGet("Added")]
    public ActionResult<IReadOnlyList<AddedRelease>> GetAdded() => _adder.List().Take(ShownAdditions).ToList();

    private async Task<ActionResult<T>> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is BrowseException or DebridException)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }
}
