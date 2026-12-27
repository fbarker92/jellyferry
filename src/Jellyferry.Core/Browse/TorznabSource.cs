using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Reads releases from a Torznab indexer, such as a local indexer manager.
/// </summary>
public sealed class TorznabSource : IReleaseSource
{
    private static readonly XNamespace _torznab = "http://torznab.com/schemas/2015/feed";
    private readonly HttpClient _httpClient;
    private readonly Uri _url;

    /// <summary>
    /// Initializes a new instance of the <see cref="TorznabSource"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="url">The indexer's API address, including its key.</param>
    public TorznabSource(HttpClient httpClient, Uri url)
    {
        _httpClient = httpClient;
        _url = url;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Release>> FindAsync(ReleaseQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var caps = await GetAsync(new() { ["t"] = "caps" }, cancellationToken).ConfigureAwait(false);
        var title = query.Title;
        var byId = !title.IsShow && Supports(caps, "movie-search", "imdbid");
        Dictionary<string, string> parameters;
        if (byId)
        {
            parameters = new() { ["t"] = "movie", ["imdbid"] = title.Id };
        }
        else if (title.IsShow && Supports(caps, "tv-search", "season"))
        {
            parameters = new() { ["t"] = "tvsearch", ["q"] = title.Name, ["season"] = Text(query.Season) };
            if (query.Episode is not null)
            {
                parameters["ep"] = Text(query.Episode);
            }
        }
        else
        {
            var episode = query.Episode is null ? string.Empty : $"E{query.Episode:00}";
            var suffix = title.IsShow ? $" S{query.Season:00}{episode}" : title.Year is null ? string.Empty : " " + Text(title.Year);
            parameters = new() { ["t"] = "search", ["q"] = title.Name + suffix };
        }

        parameters["cat"] = title.IsShow ? "5000" : "2000";
        var feed = await GetAsync(parameters, cancellationToken).ConfigureAwait(false);

        // A text search also finds other titles.
        return feed.Descendants("item").Select(Read).OfType<Release>().Where(r => byId || ReleaseFilter.IsTitle(r.Name, title)).ToList();
    }

    private static string Text(int? number) => number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static bool Supports(XDocument caps, string search, string parameter)
        => caps.Descendants(search).Any(e =>
            (string?)e.Attribute("available") != "no"
            && ((string?)e.Attribute("supportedParams") ?? string.Empty).Split(',').Contains(parameter, StringComparer.OrdinalIgnoreCase));

    private Release? Read(XElement item)
    {
        var attributes = item.Elements(_torznab + "attr")
            .GroupBy(a => ((string?)a.Attribute("name") ?? string.Empty).ToLowerInvariant())
            .ToDictionary(g => g.Key, g => (string?)g.First().Attribute("value"));
        var name = ((string?)item.Element("title"))?.Trim();
        var addresses = new[] { attributes.GetValueOrDefault("magneturl"), (string?)item.Element("enclosure")?.Attribute("url"), (string?)item.Element("link") };
        var magnet = addresses.FirstOrDefault(a => MagnetLink.FindHash(a) is not null);
        var hash = MagnetLink.FindHash(magnet) ?? MagnetLink.ReadHash(attributes.GetValueOrDefault("infohash"));
        magnet ??= hash is null ? null : MagnetLink.Create(hash, []);

        // Links must lead back to the source itself, so a bad feed cannot make the server open other addresses.
        var link = magnet is not null ? null : addresses
            .Select(a => Uri.TryCreate(a, UriKind.Absolute, out var url) && TorrentFetcher.IsSameServer(url, _url) ? url : null)
            .FirstOrDefault(u => u is not null);
        if (string.IsNullOrEmpty(name) || (magnet is null && link is null))
        {
            return null;
        }

        var size = Number((string?)item.Element("size")) ?? Number(attributes.GetValueOrDefault("size")) ?? Number((string?)item.Element("enclosure")?.Attribute("length"));
        var seeders = Number(attributes.GetValueOrDefault("seeders"));
        return new Release(name, size > 0 ? size : null, (int?)Math.Min(seeders ?? -1, int.MaxValue) is >= 0 and var s ? s : null, _url.Host, hash, magnet, link);
    }

    private static long? Number(string? text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private async Task<XDocument> GetAsync(Dictionary<string, string> parameters, CancellationToken cancellationToken)
    {
        var query = string.Join('&', parameters.Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
        var address = new UriBuilder(_url) { Query = string.Join('&', new[] { _url.Query.TrimStart('?'), query }.Where(q => q.Length > 0)) }.Uri;
        try
        {
            var text = await _httpClient.GetStringAsync(address, cancellationToken).ConfigureAwait(false);
            var document = XDocument.Parse(text);
            return document.Root?.Name.LocalName != "error"
                ? document
                : throw new BrowseException($"refused the search (error {Number((string?)document.Root.Attribute("code"))}). Check its address and key.");
        }
        catch (XmlException ex)
        {
            throw new BrowseException("did not send a Torznab reply. Check its address.", ex);
        }
    }
}
