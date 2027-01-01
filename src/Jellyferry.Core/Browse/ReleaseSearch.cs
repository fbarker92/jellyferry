using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core.Library;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Asks every connected source for releases, and remembers the answers so that only those can be added.
/// </summary>
public sealed class ReleaseSearch
{
    private const int MaxReleases = 200;
    private const int MaxRemembered = 10_000;
    private static readonly TimeSpan _lifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(30);

    // In the public domain, and every source with movies should know it.
    private static readonly ReleaseQuery _testQuery = new(new CatalogTitle("tt0063350", false, "Night of the Living Dead", 1968, null, null, []), null, null);

    private readonly HttpClient _httpClient;
    private readonly Func<IReadOnlyList<string>> _addresses;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, (Release Release, ReleaseQuery Query, DateTimeOffset Expires)> _found = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ReleaseSearch"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="addresses">Reads the addresses of the connected sources.</param>
    /// <param name="time">The clock.</param>
    public ReleaseSearch(HttpClient httpClient, Func<IReadOnlyList<string>> addresses, TimeProvider time)
    {
        _httpClient = httpClient;
        _addresses = addresses;
        _time = time;
    }

    /// <summary>
    /// Searches all sources.
    /// </summary>
    /// <param name="query">What to look for.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The releases and any problems.</returns>
    public async Task<SearchResult> FindAsync(ReleaseQuery query, CancellationToken cancellationToken)
    {
        var addresses = GetAddresses();
        if (addresses.Count == 0)
        {
            return new SearchResult([], ["No release source is connected yet. Add one in Jellyferry's settings."]);
        }

        var answers = await Task.WhenAll(addresses.Select((a, i) => AskAsync(a, i + 1, query, cancellationToken))).ConfigureAwait(false);
        var releases = answers.SelectMany(a => a.Releases)
            .Where(r => ReleaseFilter.HasEpisode(r.Name, query))
            .GroupBy(r => r.InfoHash ?? r.Link!.AbsoluteUri, StringComparer.Ordinal)
            .Select(g => g.MaxBy(r => r.Seeders ?? -1)!)
            .Select(r => (Release: r, Quality: ReleaseMatcher.MatchName(r.Name)?.Quality ?? string.Empty))
            .OrderByDescending(r => ReleasePicker.ReadResolution(r.Quality))
            .ThenByDescending(r => r.Release.Seeders ?? -1)
            .Take(MaxReleases)
            .Select(r => new FoundRelease(Remember(r.Release, query), r.Release.Name, r.Quality, r.Release.Size, r.Release.Seeders, r.Release.Source))
            .ToList();
        return new SearchResult(releases, answers.Select(a => a.Problem).OfType<string>().ToList());
    }

    /// <summary>
    /// Tests each source with a search.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome for each source.</returns>
    public async Task<IReadOnlyList<SourceCheck>> CheckAsync(CancellationToken cancellationToken)
        => await Task.WhenAll(GetAddresses().Select(async (address, i) =>
        {
            var (releases, problem) = await AskAsync(address, i + 1, _testQuery, cancellationToken).ConfigureAwait(false);
            return new SourceCheck(Uri.TryCreate(address.Trim(), UriKind.Absolute, out var url) && url.Host.Length > 0 ? url.Host : $"Source {i + 1}", releases.Count, problem);
        })).ConfigureAwait(false);

    /// <summary>
    /// Gets a release from an earlier search.
    /// </summary>
    /// <param name="id">The ID from the search result.</param>
    /// <returns>The release and what was searched for.</returns>
    public (Release Release, ReleaseQuery Query) Get(string id)
        => _found.TryGetValue(id, out var found) && found.Expires > _time.GetUtcNow()
            ? (found.Release, found.Query)
            : throw new BrowseException("This search is too old. Search again, then add the release.");

    private List<string> GetAddresses() => _addresses().Where(a => !string.IsNullOrWhiteSpace(a)).ToList();

    private string Remember(Release release, ReleaseQuery query)
    {
        var now = _time.GetUtcNow();
        foreach (var (key, _) in _found.Where(f => f.Value.Expires <= now).Concat(_found.Count >= MaxRemembered ? _found.OrderBy(f => f.Value.Expires).Take(MaxReleases) : []).ToList())
        {
            _found.TryRemove(key, out _);
        }

        var id = Guid.NewGuid().ToString("N");
        _found[id] = (release, query, now + _lifetime);
        return id;
    }

    private async Task<(IReadOnlyList<Release> Releases, string? Problem)> AskAsync(string address, int number, ReleaseQuery query, CancellationToken cancellationToken)
    {
        // Stremio's own links use another scheme for the same address.
        var text = address.Trim();
        text = text.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase) ? "https://" + text["stremio://".Length..] : text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            return ([], $"Source {number} is not a valid web address. Check Jellyferry's settings.");
        }

        IReleaseSource source = StremioSource.IsManifest(url) ? new StremioSource(_httpClient, url) : new TorznabSource(_httpClient, url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            return (await source.FindAsync(query, timeout.Token).ConfigureAwait(false), null);
        }
        catch (BrowseException ex)
        {
            return ([], $"{url.Host} {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            var status = ex.StatusCode is { } code ? $" (HTTP {(int)code})" : string.Empty;
            return ([], $"{url.Host} could not be reached{status}.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ([], $"{url.Host} took too long to answer.");
        }
    }
}
