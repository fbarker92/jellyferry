using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SearchResult = Jellyferry.Core.Browse.SearchResult;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The endpoints behind "Change source" in Jellyfin's menus.
/// </summary>
[ApiController]
[Route("Jellyferry/Sources/{itemId:guid}")]
[Authorize(Policy = Policies.RequiresElevation)]
public class SourceController : ControllerBase
{
    private readonly ILibraryManager _libraryManager;
    private readonly IMediaSourceManager _mediaSources;
    private readonly LibraryFolders _folders;
    private readonly TitleSorter _sorter;
    private readonly ReleaseSearch _search;
    private readonly ReleaseAdder _adder;
    private readonly Resolutions _resolutions;

    /// <summary>
    /// Initializes a new instance of the <see cref="SourceController"/> class.
    /// </summary>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="mediaSources">Knows the versions of a title.</param>
    /// <param name="folders">The library folders.</param>
    /// <param name="sorter">Knows the titles in the library.</param>
    /// <param name="search">Searches the connected sources.</param>
    /// <param name="adder">Adds releases to the debrid account.</param>
    /// <param name="resolutions">Knows the wanted resolution.</param>
    public SourceController(
        ILibraryManager libraryManager,
        IMediaSourceManager mediaSources,
        LibraryFolders folders,
        TitleSorter sorter,
        ReleaseSearch search,
        ReleaseAdder adder,
        Resolutions resolutions)
    {
        _libraryManager = libraryManager;
        _mediaSources = mediaSources;
        _folders = folders;
        _sorter = sorter;
        _search = search;
        _adder = adder;
        _resolutions = resolutions;
    }

    /// <summary>
    /// Gets the versions of a title.
    /// </summary>
    /// <param name="itemId">A movie, an episode or a season.</param>
    /// <returns>The versions, or 404 if the title does not stream from the debrid service.</returns>
    [HttpGet]
    public ActionResult<SourceInfo> GetSources([FromRoute] Guid itemId)
    {
        if (FindItem(itemId) is not { } item)
        {
            return NotFound();
        }

        var sources = item is Video ? VersionOrder.Sort(_mediaSources.GetStaticMediaSources(item, false), _resolutions.Get(User), _adder.GetPreferred) : [];
        return new SourceInfo(
            item.Name,
            sources.Select(s => new SourceVersion(s.Id, s.Name, VersionOrder.GetTorrentId(s))).ToList(),
            _adder.List().Where(a => a.State != TorrentState.Failed).Select(a => a.Name).ToList());
    }

    /// <summary>
    /// Finds releases that could take over.
    /// </summary>
    /// <param name="itemId">A movie, an episode or a season.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The releases, those in the wanted resolution first.</returns>
    [HttpGet("Releases")]
    public async Task<ActionResult<SearchResult>> GetReleases([FromRoute] Guid itemId, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _search.FindAsync(CreateQuery(itemId), cancellationToken).ConfigureAwait(false);
            return result with { Releases = ReleasePicker.Rank(result.Releases, _resolutions.Get(User), false, Plugin.Instance!.Configuration.PreferredLanguage) };
        }
        catch (BrowseException ex)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>
    /// Adds a release that plays from now on instead of the others in its resolution.
    /// </summary>
    /// <param name="itemId">The movie, episode or season.</param>
    /// <param name="releaseId">The ID from the search result.</param>
    /// <returns>What was added.</returns>
    [HttpPost("Releases/{releaseId}")]
    public async Task<ActionResult<AddedRelease>> Change([FromRoute] Guid itemId, [FromRoute] string releaseId)
    {
        if (FindItem(itemId) is null)
        {
            return NotFound();
        }

        try
        {
            return BrowseController.HideTried(await _adder.AddAsync(releaseId, null, true, BrowseAccess.GetId(User), CancellationToken.None).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is BrowseException or DebridException)
        {
            return Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private BaseItem? FindItem(Guid itemId)
        => _libraryManager.GetItemById(itemId) is { } item and (Movie or Episode or Season) && _folders.IsStreamed(item) ? item : null;

    private ReleaseQuery CreateQuery(Guid itemId)
    {
        var item = FindItem(itemId) ?? throw new BrowseException("This title does not stream from a debrid service.");
        var (series, season, episode) = item switch
        {
            Episode e => (e.Series, e.ParentIndexNumber, e.IndexNumber),
            Season s => (s.Series, s.IndexNumber, null),
            _ => ((Series?)null, (int?)null, (int?)null)
        };
        var owner = series ?? item;
        if (owner.GetProviderId(MediaBrowser.Model.Entities.MetadataProvider.Imdb) is not { } id || !CinemetaCatalog.IsValidId(id) || (item is not Movie && season is null))
        {
            throw new BrowseException("Jellyfin has not identified this title yet, so there is nothing to search for. Use Identify in this menu first.");
        }

        // The new release must get the same name, or it would not become a version of this title.
        var path = Path.GetRelativePath(_folders.Root, item.Path).Replace('\\', '/');
        var title = _sorter.FindByPath(path) ?? throw new BrowseException("Jellyferry does not know this title yet. Run the sync first.");
        return new ReleaseQuery(new CatalogTitle(id, title.IsShow, title.Name, title.Year, null, null, []), season, episode);
    }
}
