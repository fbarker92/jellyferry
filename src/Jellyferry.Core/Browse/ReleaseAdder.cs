using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core.Library;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Adds releases to the debrid account and follows them until they can be played.
/// </summary>
public sealed class ReleaseAdder : IDisposable
{
    private const int MaxAttempts = 5;
    private const string NoVideo = "This release holds no video that can be streamed. Choose another one.";

    private static readonly TimeSpan _doubleClick = TimeSpan.FromMinutes(10);

    private readonly IDebridAdder _debrid;
    private readonly ReleaseSearch _search;
    private readonly TorrentFetcher _fetcher;
    private readonly TitleSorter _sorter;
    private readonly string _statePath;
    private readonly Action _onReady;
    private readonly ILogger _logger;
    private readonly TimeSpan _minInterval;
    private readonly Func<string?>? _language;
    private readonly Func<bool>? _selectSubtitles;
    private readonly SemaphoreSlim _adding = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private Dictionary<string, AddedRelease>? _added;
    private Task? _follower;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReleaseAdder"/> class.
    /// </summary>
    /// <param name="debrid">The debrid service.</param>
    /// <param name="search">Knows the releases that were found.</param>
    /// <param name="fetcher">Opens the sources' links.</param>
    /// <param name="sorter">Remembers the library of each title.</param>
    /// <param name="statePath">The file that remembers what was added.</param>
    /// <param name="onReady">Called when a release can be played.</param>
    /// <param name="minInterval">The shortest pause between two looks at the debrid service.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="language">Reads the two-letter code of the preferred language.</param>
    /// <param name="selectSubtitles">Reads whether to ask for the subtitle files too, where the service lets Jellyferry choose.</param>
    public ReleaseAdder(IDebridAdder debrid, ReleaseSearch search, TorrentFetcher fetcher, TitleSorter sorter, string statePath, Action onReady, TimeSpan minInterval, ILogger logger, Func<string?>? language = null, Func<bool>? selectSubtitles = null)
    {
        _debrid = debrid;
        _search = search;
        _fetcher = fetcher;
        _sorter = sorter;
        _statePath = statePath;
        _onReady = onReady;
        _minInterval = minInterval;
        _logger = logger;
        _language = language;
        _selectSubtitles = selectSubtitles;
    }

    /// <summary>
    /// Continues with releases that were not finished when the server stopped.
    /// </summary>
    public void Resume() => Follow();

    /// <summary>
    /// Lists what was added, newest first.
    /// </summary>
    /// <returns>The releases.</returns>
    public IReadOnlyList<AddedRelease> List()
    {
        lock (_lock)
        {
            return Load().Values.OrderByDescending(a => a.Added).ToList();
        }
    }

    /// <summary>
    /// Finds an addition.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <returns>The addition, or null.</returns>
    public AddedRelease? Find(string torrentId)
    {
        lock (_lock)
        {
            return Load().GetValueOrDefault(torrentId) ?? Load().Values.FirstOrDefault(a => a.LibraryId == torrentId);
        }
    }

    /// <summary>
    /// Gets the chosen titles by torrent ID, for the sync.
    /// </summary>
    /// <returns>The titles.</returns>
    public IReadOnlyDictionary<string, PickedTitle> GetPicks()
        => List().Where(a => a.State != TorrentState.Failed).DistinctBy(a => a.LibraryId ?? a.TorrentId).ToDictionary(a => a.LibraryId ?? a.TorrentId, a => a.Pick, StringComparer.Ordinal);

    /// <summary>
    /// Gets whose libraries the releases were added for by torrent ID, for the sync.
    /// </summary>
    /// <returns>The users of each torrent.</returns>
    public IReadOnlyDictionary<string, TorrentLibraries> GetLibraries()
        => List().Where(a => a.State != TorrentState.Failed).GroupBy(a => a.LibraryId ?? a.TorrentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new TorrentLibraries(g.SelectMany(GetLibraries).Distinct().ToList(), g.Any(a => !a.IsOurs)), StringComparer.Ordinal);

    /// <summary>
    /// Adds the release with the most seeders for each resolution. If one is refused, the next one follows.
    /// </summary>
    /// <param name="query">What to look for.</param>
    /// <param name="resolutions">The wanted resolutions. The first one falls back to others, the rest are added only if they exist.</param>
    /// <param name="library">The library for the title, or null to leave an earlier choice as it is.</param>
    /// <param name="tried">Releases to leave out.</param>
    /// <param name="isPreferred">Whether the release should play instead of the ones that are there.</param>
    /// <param name="requester">Who adds it and for whom, or null for the libraries that are not anybody's own.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What was added.</returns>
    public async Task<IReadOnlyList<AddedRelease>> AddBestAsync(
        ReleaseQuery query,
        IReadOnlyList<int> resolutions,
        LibraryChoice? library,
        IReadOnlyList<string> tried,
        bool isPreferred,
        Requester? requester,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(resolutions);
        var result = await _search.FindAsync(query, cancellationToken).ConfigureAwait(false);
        var open = result.Releases.Where(r => !tried.Contains(_search.Get(r.Id).Release.Key)).ToList();
        var added = new List<AddedRelease>();
        Exception? problem = null;
        foreach (var resolution in resolutions.Distinct())
        {
            var used = tried.ToList();
            foreach (var release in ReleasePicker.Rank(open, resolution, added.Count > 0 || resolution != resolutions[0], _language?.Invoke()).Take(MaxAttempts))
            {
                used.Add(_search.Get(release.Id).Release.Key);
                try
                {
                    var request = new ReleaseRequest(query.Title.Id, query.Season, query.Episode, resolution, true, used);
                    added.Add(await AddAsync(release.Id, library, request, isPreferred, requester, cancellationToken).ConfigureAwait(false));
                    break;
                }
                catch (Exception ex) when (ex is BrowseException or DebridException { IsRefused: true })
                {
                    problem = ex;
                }
            }
        }

        if (added.Count == 0 && problem is null && result.Problems.Count > 0)
        {
            throw new BrowseException(string.Join(' ', result.Problems)) { NamesSource = true };
        }

        return added.Count > 0 ? added
            : throw new BrowseException(problem is not null ? "None of the releases could be added. " + problem.Message
                : tried.Count > 0 ? "There is no other release."
                : "No releases found." + (query.Title.IsShow ? " Try the whole season or another episode." : string.Empty));
    }

    /// <summary>
    /// Adds another release for what an earlier one was added for.
    /// </summary>
    /// <param name="torrentId">The torrent ID of the earlier one.</param>
    /// <param name="requester">Who adds it and for whom, or null for the libraries that are not anybody's own.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What was added.</returns>
    public async Task<AddedRelease> AddAnotherAsync(string torrentId, Requester? requester, CancellationToken cancellationToken)
    {
        var earlier = Find(torrentId);
        if (earlier?.Request is not { } request)
        {
            throw new BrowseException("Jellyferry does not know what this release was added for. Look the title up again.");
        }

        // Everything that was tried for the same thing, also by hand.
        var tried = List().Where(a => a.Request is { } r && (r.TitleId, r.Season, r.Episode) == (request.TitleId, request.Season, request.Episode))
            .SelectMany(a => a.Request!.Tried).Distinct().ToList();
        var added = (await AddBestAsync(CreateQuery(earlier.Pick, request), [request.Resolution], null, tried, true, new Requester(requester?.User, GetLibraries(earlier)), cancellationToken).ConfigureAwait(false))[0];
        if (GetLibraries(added).Contains(Guid.Empty))
        {
            _sorter.Set(new LibraryTitle(added.Pick.IsShow, added.Pick.Title, added.Pick.Year), null, isWanted: true);
        }

        return added;
    }

    /// <summary>
    /// Finds when a user changed to a torrent.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <returns>The time, or null.</returns>
    public DateTimeOffset? GetPreferred(string torrentId) => Find(torrentId)?.Preferred;

    /// <summary>
    /// Adds a release from an earlier search.
    /// </summary>
    /// <param name="releaseId">The ID from the search result.</param>
    /// <param name="library">The library for the title, or null to leave an earlier choice as it is.</param>
    /// <param name="isPreferred">Whether the release should play instead of the ones that are there.</param>
    /// <param name="requester">Who adds it and for whom, or null for the libraries that are not anybody's own.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What was added.</returns>
    public Task<AddedRelease> AddAsync(string releaseId, LibraryChoice? library, bool isPreferred, Requester? requester, CancellationToken cancellationToken)
    {
        var (release, query) = _search.Get(releaseId);
        var resolution = ReleasePicker.ReadResolution(ReleaseMatcher.MatchName(release.Name)?.Quality);
        return AddAsync(releaseId, library, new ReleaseRequest(query.Title.Id, query.Season, query.Episode, resolution, false, [release.Key]), isPreferred, requester, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        _adding.Dispose();
    }

    private static IReadOnlyList<Guid> GetLibraries(AddedRelease added) => added.Libraries ?? Requester.Shared;

    private static bool IsOpen(AddedRelease added) => added.State is TorrentState.Working or TorrentState.WaitingForSelection;

    private static ReleaseQuery CreateQuery(PickedTitle pick, ReleaseRequest request)
        => new(new CatalogTitle(request.TitleId, pick.IsShow, pick.Title, pick.Year, null, null, []), request.Season, request.Episode);

    private async Task<AddedRelease> AddAsync(string releaseId, LibraryChoice? library, ReleaseRequest request, bool isPreferred, Requester? requester, CancellationToken cancellationToken)
    {
        var (release, query) = _search.Get(releaseId);
        var libraries = requester?.Libraries ?? Requester.Shared;
        DateTimeOffset? preferred = isPreferred ? DateTimeOffset.UtcNow : null;
        var pick = new PickedTitle(query.Title.Name, query.Title.Year, query.Title.IsShow, query.Season, query.Episode);

        // One at a time, so a double click cannot add a release twice.
        await _adding.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (magnet, file) = release.Magnet is not null ? (release.Magnet, null) : await _fetcher.FetchAsync(release.Link!, cancellationToken).ConfigureAwait(false);
            var hash = release.InfoHash ?? MagnetLink.FindHash(magnet);
            var known = hash is null ? null : await _debrid.FindAsync(hash, cancellationToken).ConfigureAwait(false);

            // Premiumize cannot look for a torrent, so a second click counts as known.
            known ??= List().FirstOrDefault(a => DebridService.Of(a.TorrentId) == DebridService.Premiumize && a.State != TorrentState.Failed && DateTimeOffset.UtcNow - a.Added < _doubleClick && a.Request is { Tried: [.., var last] } && last == release.Key)?.TorrentId;
            AddedRelease added;
            if (known is not null)
            {
                if (Find(known) is { } earlier)
                {
                    var isMoved = SetLibrary();
                    if (earlier.State != TorrentState.Failed && libraries.Except(GetLibraries(earlier)).Any())
                    {
                        // Somebody else wants it too.
                        Update(earlier.TorrentId, a => a with { Libraries = GetLibraries(a).Union(libraries).ToList() });
                        isMoved = true;
                    }

                    if (isPreferred)
                    {
                        Update(earlier.TorrentId, a => a with { Preferred = preferred });
                    }

                    if (isMoved && earlier.State == TorrentState.Ready)
                    {
                        _onReady();
                    }

                    if (earlier.State != TorrentState.Failed)
                    {
                        return Find(earlier.TorrentId)!;
                    }
                }

                added = new AddedRelease(known, release.Name, pick, DateTimeOffset.UtcNow, TorrentState.Working, 0, null, false, request, preferred, requester?.User, null, libraries);
            }
            else
            {
                var id = file is not null
                    ? await _debrid.AddFileAsync(file, cancellationToken).ConfigureAwait(false)
                    : await _debrid.AddMagnetAsync(magnet!, cancellationToken).ConfigureAwait(false);
                added = new AddedRelease(id, release.Name, pick, DateTimeOffset.UtcNow, TorrentState.Working, 0, null, true, request, preferred, requester?.User, null, libraries);
            }

            SetLibrary();
            Save(added);
            Follow();
            return added;
        }
        finally
        {
            _adding.Release();
        }

        bool SetLibrary() => _sorter.Set(new LibraryTitle(pick.IsShow, pick.Title, pick.Year), library, query.Title.IsAnime, library is null ? null : true);
    }

    private void Follow()
    {
        lock (_lock)
        {
            if (_follower is null or { IsCompleted: true } && Load().Values.Any(IsOpen))
            {
                var token = _stop.Token;
                _follower = Task.Run(() => FollowAsync(token), token);
            }
        }
    }

    private async Task FollowAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                List<AddedRelease> open;
                lock (_lock)
                {
                    open = Load().Values.Where(IsOpen).ToList();
                    if (open.Count == 0)
                    {
                        // Under the lock, so a release that is added now starts a new follower.
                        _follower = null;
                        return;
                    }
                }

                foreach (var added in open)
                {
                    await UpdateAsync(added, cancellationToken).ConfigureAwait(false);
                }

                // Cached releases are ready in seconds. Others can take hours, so look less often.
                var age = DateTimeOffset.UtcNow - open.Max(a => a.Added);
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(age.TotalSeconds / 10, _minInterval.TotalSeconds, 300)), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The server is stopping.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Stopped following added releases. They continue after the next restart or addition");
        }
    }

    private async Task UpdateAsync(AddedRelease added, CancellationToken cancellationToken)
    {
        try
        {
            var progress = await _debrid.GetProgressAsync(added.TorrentId, cancellationToken).ConfigureAwait(false);
            switch (progress.State)
            {
                case TorrentState.WaitingForSelection:
                    var videos = ReleaseMatcher.Match(added.Name, progress.Files).Select(f => f.File.Id).ToList();
                    if (videos.Count == 0)
                    {
                        await FailAsync(added, NoVideo, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    if (_selectSubtitles?.Invoke() == true)
                    {
                        videos = videos.Concat(progress.Files.Where(SubtitleMatcher.IsSubtitle).Select(f => f.Id)).ToList();
                    }

                    await _debrid.SelectFilesAsync(added.TorrentId, videos, cancellationToken).ConfigureAwait(false);
                    break;
                case TorrentState.Failed:
                    await FailAsync(added, $"{DebridService.Of(added.TorrentId).Name} could not fetch this release. Choose another one.", cancellationToken).ConfigureAwait(false);
                    break;
                case TorrentState.Ready when progress.Files.Count > 0 && ReleaseMatcher.Match(added.Name, progress.Files).Count == 0:
                    await FailAsync(added, NoVideo, cancellationToken).ConfigureAwait(false);
                    break;
                case TorrentState.Ready:
                    Update(added.TorrentId, a => a with { State = TorrentState.Ready, Percent = 100, LibraryId = progress.LibraryId });
                    _logger.LogInformation("Added torrent {TorrentId} is ready", added.TorrentId);
                    _onReady();
                    break;
                default:
                    Update(added.TorrentId, a => a with { Percent = progress.Percent });
                    break;
            }
        }
        catch (DebridException ex) when (ex.IsMissing)
        {
            Update(added.TorrentId, a => a with { State = TorrentState.Failed, Problem = $"It was removed from the {DebridService.Of(added.TorrentId).Name} account." });
        }
        catch (DebridException ex)
        {
            _logger.LogWarning("Could not check added torrent {TorrentId}, will try again: {Reason}", added.TorrentId, ex.Message);
        }
    }

    private async Task FailAsync(AddedRelease added, string problem, CancellationToken cancellationToken)
    {
        // Leave nothing useless behind, but never delete a torrent the user already had.
        if (added.IsOurs)
        {
            await _debrid.DeleteAsync(added.TorrentId, cancellationToken).ConfigureAwait(false);
        }

        Update(added.TorrentId, a => a with { State = TorrentState.Failed, Problem = problem });
        if (added.Request is not { IsAutomatic: true } request || request.Tried.Count >= MaxAttempts)
        {
            return;
        }

        try
        {
            await AddBestAsync(CreateQuery(added.Pick, request), [request.Resolution], null, request.Tried, added.Preferred is not null, new Requester(added.AddedBy, GetLibraries(added)), cancellationToken).ConfigureAwait(false);
            Update(added.TorrentId, a => a with { Problem = "This release did not work, so another one was added." });
        }
        catch (Exception ex) when (ex is BrowseException or DebridException)
        {
            _logger.LogWarning("Found no replacement for failed torrent {TorrentId}: {Reason}", added.TorrentId, ex.Message);
        }
    }

    private Dictionary<string, AddedRelease> Load()
    {
        if (_added is null)
        {
            try
            {
                _added = File.Exists(_statePath) ? JsonSerializer.Deserialize<Dictionary<string, AddedRelease>>(File.ReadAllBytes(_statePath)) ?? [] : [];
            }
            catch (JsonException)
            {
                _logger.LogWarning("The list of added releases is damaged, so it starts again empty");
                _added = [];
            }
        }

        return _added;
    }

    private void Update(string torrentId, Func<AddedRelease, AddedRelease> change)
    {
        lock (_lock)
        {
            Save(change(Load()[torrentId]));
        }
    }

    private void Save(AddedRelease added)
    {
        lock (_lock)
        {
            var all = Load();
            all[added.TorrentId] = added;
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllBytes(_statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(all));
            File.Move(_statePath + ".tmp", _statePath, true);
        }
    }
}
