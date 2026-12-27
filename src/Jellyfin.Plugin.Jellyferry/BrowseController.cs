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
    private readonly Resolutions _resolutions;

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseController"/> class.
    /// </summary>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="search">Searches the connected sources.</param>
    /// <param name="adder">Adds releases to the debrid account.</param>
    /// <param name="resolutions">Knows the wanted resolutions.</param>
    public BrowseController(CinemetaCatalog catalog, ReleaseSearch search, ReleaseAdder adder, Resolutions resolutions)
    {
        _catalog = catalog;
        _search = search;
        _adder = adder;
        _resolutions = resolutions;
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
        return RunAsync(async () => HideTried(await _adder.AddAsync(releaseId, library, false, CancellationToken.None).ConfigureAwait(false)));
    }

    /// <summary>
    /// Adds the best release of a title for each resolution that somebody uses.
    /// </summary>
    /// <param name="id">The IMDb ID.</param>
    /// <param name="shows">Whether it is a show.</param>
    /// <param name="season">The season of a show.</param>
    /// <param name="episode">The episode, or nothing for the whole season.</param>
    /// <param name="library">The library for the title, or nothing to leave an earlier choice as it is.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What was added.</returns>
    [HttpPost("Titles/{id}/Add")]
    public async Task<ActionResult<IReadOnlyList<AddedRelease>>> AddBest(
        [FromRoute] string id,
        [FromQuery] bool shows,
        [FromQuery, Range(0, 9999)] int? season,
        [FromQuery, Range(1, 9999)] int? episode,
        [FromQuery] LibraryChoice? library,
        CancellationToken cancellationToken)
    {
        if (shows && season is null)
        {
            return Problem("Choose a season first.", statusCode: StatusCodes.Status400BadRequest);
        }

        return await RunAsync<IReadOnlyList<AddedRelease>>(async () =>
        {
            var title = await _catalog.GetTitleAsync(shows, id, cancellationToken).ConfigureAwait(false);
            var query = new ReleaseQuery(title, shows ? season : null, shows ? episode : null);
            var added = await _adder.AddBestAsync(query, _resolutions.GetAll(), library, [], false, CancellationToken.None).ConfigureAwait(false);
            return added.Select(HideTried).ToList();
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds another release for what an earlier one was added for.
    /// </summary>
    /// <param name="torrentId">The torrent ID of the earlier one.</param>
    /// <returns>What was added.</returns>
    [HttpPost("Added/{torrentId}/Another")]
    public Task<ActionResult<AddedRelease>> AddAnother([FromRoute] string torrentId)
        => RunAsync(async () => HideTried(await _adder.AddAnotherAsync(torrentId, CancellationToken.None).ConfigureAwait(false)));

    /// <summary>
    /// Lists the latest additions.
    /// </summary>
    /// <returns>The additions, newest first.</returns>
    [HttpGet("Added")]
    public ActionResult<IReadOnlyList<AddedRelease>> GetAdded() => _adder.List().Take(ShownAdditions).Select(HideTried).ToList();

    /// <summary>
    /// Leaves out the hashes of the releases that were tried.
    /// </summary>
    /// <param name="added">What was added.</param>
    /// <returns>What clients may see.</returns>
    internal static AddedRelease HideTried(AddedRelease added) => added with { Request = added.Request is null ? null : added.Request with { Tried = [] } };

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
