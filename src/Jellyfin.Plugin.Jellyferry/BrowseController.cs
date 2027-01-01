using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The endpoints behind the browse page. Replies never hold magnets or links, and name sources only to administrators.
/// </summary>
[ApiController]
[Route("Jellyferry/Browse")]
[Authorize]
[TypeFilter(typeof(BrowseAccessFilter))]
public class BrowseController : ControllerBase
{
    private const int ShownAdditions = 20;
    private const string SourceProblem = "A release source is not working. Ask your administrator to check Jellyferry's settings.";

    private readonly CinemetaCatalog _catalog;
    private readonly ReleaseSearch _search;
    private readonly ReleaseAdder _adder;
    private readonly Resolutions _resolutions;
    private readonly TitleSorter _sorter;
    private readonly BrowseAccess _access;

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseController"/> class.
    /// </summary>
    /// <param name="catalog">The catalogue.</param>
    /// <param name="search">Searches the connected sources.</param>
    /// <param name="adder">Adds releases to the debrid account.</param>
    /// <param name="resolutions">Knows the wanted resolutions.</param>
    /// <param name="sorter">Knows which titles are hidden.</param>
    /// <param name="access">Knows who may add how much.</param>
    public BrowseController(CinemetaCatalog catalog, ReleaseSearch search, ReleaseAdder adder, Resolutions resolutions, TitleSorter sorter, BrowseAccess access)
    {
        _catalog = catalog;
        _search = search;
        _adder = adder;
        _resolutions = resolutions;
        _sorter = sorter;
        _access = access;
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
            var result = await _search.FindAsync(new ReleaseQuery(title, shows ? season : null, shows ? episode : null), cancellationToken).ConfigureAwait(false);
            return BrowseAccess.IsAdministrator(User) ? result : HideSources(result);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a release from an earlier search to the debrid account.
    /// </summary>
    /// <param name="releaseId">The ID from the search result.</param>
    /// <param name="library">The library for the title, or nothing to leave an earlier choice as it is. Only administrators can choose.</param>
    /// <returns>What was added.</returns>
    [HttpPost("Releases/{releaseId}/Add")]
    public async Task<ActionResult<AddedRelease>> Add([FromRoute] string releaseId, [FromQuery] LibraryChoice? library)
        => TakeFirst(await AddAsync(async () =>
        {
            CheckHidden(_search.Get(releaseId).Query.Title);
            return [await _adder.AddAsync(releaseId, GetChoice(library), false, _access.GetRequester(User), CancellationToken.None).ConfigureAwait(false)];
        }).ConfigureAwait(false));

    /// <summary>
    /// Adds the best release of a title for each resolution that somebody uses.
    /// </summary>
    /// <param name="id">The IMDb ID.</param>
    /// <param name="shows">Whether it is a show.</param>
    /// <param name="season">The season of a show.</param>
    /// <param name="episode">The episode, or nothing for the whole season.</param>
    /// <param name="library">The library for the title, or nothing to leave an earlier choice as it is. Only administrators can choose.</param>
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

        return await AddAsync(async () =>
        {
            var title = await _catalog.GetTitleAsync(shows, id, cancellationToken).ConfigureAwait(false);
            CheckHidden(title);
            var query = new ReleaseQuery(title, shows ? season : null, shows ? episode : null);
            return await _adder.AddBestAsync(query, _resolutions.GetAll(), GetChoice(library), [], false, _access.GetRequester(User), CancellationToken.None).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds another release for what an earlier one was added for.
    /// </summary>
    /// <param name="torrentId">The torrent ID of the earlier one.</param>
    /// <returns>What was added.</returns>
    [HttpPost("Added/{torrentId}/Another")]
    public async Task<ActionResult<AddedRelease>> AddAnother([FromRoute] string torrentId)
    {
        if (_adder.Find(torrentId) is not { } earlier || !IsVisible(earlier))
        {
            return NotFound();
        }

        return TakeFirst(await AddAsync(async () =>
        {
            CheckHidden(new CatalogTitle(string.Empty, earlier.Pick.IsShow, earlier.Pick.Title, earlier.Pick.Year, null, null, []));
            return [await _adder.AddAnotherAsync(torrentId, _access.GetRequester(User), CancellationToken.None).ConfigureAwait(false)];
        }).ConfigureAwait(false));
    }

    /// <summary>
    /// Lists the latest additions. Users see their own, administrators see all.
    /// </summary>
    /// <returns>The additions, newest first.</returns>
    [HttpGet("Added")]
    public ActionResult<IReadOnlyList<AddedRelease>> GetAdded() => _adder.List().Where(IsVisible).Take(ShownAdditions).Select(HideOthers).ToList();

    /// <summary>
    /// Leaves out the hashes of the releases that were tried.
    /// </summary>
    /// <param name="added">What was added.</param>
    /// <returns>What clients may see.</returns>
    internal static AddedRelease HideTried(AddedRelease added) => added with { Request = added.Request is null ? null : added.Request with { Tried = [] } };

    /// <summary>
    /// Leaves out everything that tells which sources are connected.
    /// </summary>
    /// <param name="result">The result of a search.</param>
    /// <returns>What users may see.</returns>
    internal static SearchResult HideSources(SearchResult result)
        => new(result.Releases.Select(r => r with { Source = string.Empty }).ToList(), result.Problems.Count > 0 ? [SourceProblem] : []);

    private static ActionResult<AddedRelease> TakeFirst(ActionResult<IReadOnlyList<AddedRelease>> added)
        => added.Value is { } value ? value[0] : added.Result!;

    private bool IsVisible(AddedRelease added)
        => BrowseAccess.IsAdministrator(User) || (BrowseAccess.GetId(User) is { } user && (added.AddedBy == user || added.Libraries?.Contains(user) == true));

    // Who else has it is nobody's business but the administrator's.
    private AddedRelease HideOthers(AddedRelease added)
        => BrowseAccess.IsAdministrator(User) ? HideTried(added) : HideTried(added) with { AddedBy = added.AddedBy == BrowseAccess.GetId(User) ? added.AddedBy : null, Libraries = null };

    // The library of a title is the same for everyone.
    private LibraryChoice? GetChoice(LibraryChoice? library) => BrowseAccess.IsAdministrator(User) ? library : null;

    private void CheckHidden(CatalogTitle title)
    {
        if (!BrowseAccess.IsAdministrator(User) && _sorter.Find(new LibraryTitle(title.IsShow, title.Name, title.Year))?.IsWanted == false)
        {
            throw new BrowseException("Your administrator has hidden this title, so it cannot be added.");
        }
    }

    // Adding is not tied to the request: closing the page must not leave a half-added torrent.
    private async Task<ActionResult<IReadOnlyList<AddedRelease>>> AddAsync(Func<Task<IReadOnlyList<AddedRelease>>> add)
    {
        if (!_access.TryTake(User, out var giveBack))
        {
            return Problem("You have reached your limit for the last 24 hours.", statusCode: StatusCodes.Status429TooManyRequests);
        }

        var start = DateTimeOffset.UtcNow;
        var isNew = false;
        try
        {
            var added = await add().ConfigureAwait(false);
            isNew = added.Any(a => a.Added >= start);
            // An addition can turn out to be there already, from somebody else.
            return added.Select(HideOthers).ToList();
        }
        catch (Exception ex) when (ex is BrowseException or DebridException)
        {
            return Explain(ex);
        }
        finally
        {
            // Nothing is counted if it failed or was there already.
            if (!isNew)
            {
                giveBack();
            }
        }
    }

    private ObjectResult Explain(Exception ex)
        => Problem(ex is BrowseException { NamesSource: true } && !BrowseAccess.IsAdministrator(User) ? SourceProblem : ex.Message, statusCode: StatusCodes.Status502BadGateway);

    private async Task<ActionResult<T>> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is BrowseException or DebridException)
        {
            return Explain(ex);
        }
    }
}
