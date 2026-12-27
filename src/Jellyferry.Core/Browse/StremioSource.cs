using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Reads releases from an add-on that speaks Stremio's protocol.
/// </summary>
public sealed partial class StremioSource : IReleaseSource
{
    private const string ManifestName = "manifest.json";
    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;
    private readonly string _name;

    /// <summary>
    /// Initializes a new instance of the <see cref="StremioSource"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="manifestUrl">The address of the add-on's manifest.</param>
    public StremioSource(HttpClient httpClient, Uri manifestUrl)
    {
        ArgumentNullException.ThrowIfNull(manifestUrl);
        _httpClient = httpClient;
        _baseUrl = manifestUrl.AbsoluteUri[..^ManifestName.Length];
        _name = manifestUrl.Host;
    }

    /// <summary>
    /// Checks whether an address is an add-on's manifest.
    /// </summary>
    /// <param name="url">The address.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsManifest(Uri url) => url?.AbsoluteUri.EndsWith("/" + ManifestName, StringComparison.OrdinalIgnoreCase) == true;

    /// <inheritdoc />
    public async Task<IReadOnlyList<Release>> FindAsync(ReleaseQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // The protocol has no search for a whole season, but packs are listed under each episode they hold.
        var path = query.Title.IsShow
            ? string.Create(CultureInfo.InvariantCulture, $"stream/series/{query.Title.Id}:{query.Season}:{query.Episode ?? 1}.json")
            : $"stream/movie/{query.Title.Id}.json";
        StreamsDto? reply;
        try
        {
            reply = await _httpClient.GetFromJsonAsync<StreamsDto>(new Uri(_baseUrl + path), cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new BrowseException("sent an invalid reply.", ex);
        }

        var streams = reply?.Streams ?? [];
        var releases = streams.Select(Read).OfType<Release>().ToList();
        if (releases.Count == 0 && streams.Any(s => s.Url is not null))
        {
            throw new BrowseException("sent ready-made links instead of torrents. Use its address without a debrid service set up in it.");
        }

        return releases;
    }

    [GeneratedRegex(@"💾\s*(?<n>\d+(?:\.\d+)?)\s*(?<u>[KMGT])i?B", RegexOptions.IgnoreCase)]
    private static partial Regex SizeText();

    [GeneratedRegex(@"👤\s*(?<n>\d{1,7})")]
    private static partial Regex SeedersText();

    private Release? Read(StreamDto stream)
    {
        if (MagnetLink.ReadHash(stream.InfoHash) is not { } hash)
        {
            return null;
        }

        // Add-ons put the release name on the first line, and the size and seeders behind symbols further down.
        var text = stream.Title ?? stream.Description ?? string.Empty;
        var name = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? stream.Hints?.FileName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var trackers = (stream.Sources ?? []).Where(s => s?.StartsWith("tracker:", StringComparison.Ordinal) == true).Select(s => s["tracker:".Length..]);
        var seeders = SeedersText().Match(text);
        return new Release(
            name,
            ReadSize(text) ?? stream.Hints?.VideoSize,
            seeders.Success ? int.Parse(seeders.Groups["n"].Value, CultureInfo.InvariantCulture) : null,
            _name,
            hash,
            MagnetLink.Create(hash, trackers),
            null);
    }

    private static long? ReadSize(string text)
    {
        var match = SizeText().Match(text);
        if (!match.Success || !double.TryParse(match.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var power = 1 + "KMGT".IndexOf(match.Groups["u"].Value.ToUpperInvariant(), StringComparison.Ordinal);
        return (long)(number * Math.Pow(1024, power));
    }

    private sealed record StreamsDto([property: JsonPropertyName("streams")] IReadOnlyList<StreamDto>? Streams);

    private sealed record StreamDto(
        [property: JsonPropertyName("title")] string? Title,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("infoHash")] string? InfoHash,
        [property: JsonPropertyName("url")] string? Url,
        [property: JsonPropertyName("sources")] IReadOnlyList<string>? Sources,
        [property: JsonPropertyName("behaviorHints")] HintsDto? Hints);

    private sealed record HintsDto(
        [property: JsonPropertyName("filename")] string? FileName,
        [property: JsonPropertyName("videoSize")] long? VideoSize);
}
