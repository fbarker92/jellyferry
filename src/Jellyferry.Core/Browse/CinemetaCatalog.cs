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
/// Reads titles from Cinemeta, Stremio's public catalogue. It needs no key and is sent nothing but the search.
/// </summary>
public sealed partial class CinemetaCatalog
{
    private readonly HttpClient _httpClient;
    private readonly Uri _baseUrl;

    /// <summary>
    /// Initializes a new instance of the <see cref="CinemetaCatalog"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client.</param>
    /// <param name="baseUrl">The catalogue's address, ending in a slash.</param>
    public CinemetaCatalog(HttpClient httpClient, Uri baseUrl)
    {
        _httpClient = httpClient;
        _baseUrl = baseUrl;
    }

    /// <summary>
    /// Gets the public address.
    /// </summary>
    public static Uri DefaultBaseUrl { get; } = new("https://v3-cinemeta.strem.io/");

    /// <summary>
    /// Checks the form of an IMDb ID.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns>Whether it is valid.</returns>
    public static bool IsValidId(string? id) => id is not null && ImdbId().IsMatch(id);

    /// <summary>
    /// Lists popular titles, or the ones that match a search.
    /// </summary>
    /// <param name="isShow">Whether to list shows instead of movies.</param>
    /// <param name="search">The search, or null for popular titles.</param>
    /// <param name="skip">How many popular titles to skip.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The titles.</returns>
    public async Task<IReadOnlyList<CatalogItem>> ListAsync(bool isShow, string? search, int skip, CancellationToken cancellationToken)
    {
        var extra = !string.IsNullOrWhiteSpace(search) ? "/search=" + Uri.EscapeDataString(search.Trim())
            : skip > 0 ? "/skip=" + skip.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        var list = await GetAsync<ListDto>($"catalog/{TypeName(isShow)}/top{extra}.json", cancellationToken).ConfigureAwait(false);
        return (list?.Metas ?? [])
            .Where(m => IsValidId(m.Id) && !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => new CatalogItem(m.Id!, m.Name!, m.ReleaseInfo, SafePoster(m.Poster)))
            .ToList();
    }

    /// <summary>
    /// Gets one title.
    /// </summary>
    /// <param name="isShow">Whether it is a show.</param>
    /// <param name="id">The IMDb ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The details.</returns>
    public async Task<CatalogTitle> GetTitleAsync(bool isShow, string id, CancellationToken cancellationToken)
    {
        if (!IsValidId(id))
        {
            throw new BrowseException("The title's ID is not valid.");
        }

        var meta = (await GetAsync<MetaDto>($"meta/{TypeName(isShow)}/{id}.json", cancellationToken).ConfigureAwait(false))?.Meta;
        if (string.IsNullOrWhiteSpace(meta?.Name))
        {
            throw new BrowseException("The catalogue does not know this title.");
        }

        var year = FirstYear().Match(meta.ReleaseInfo ?? string.Empty);
        var episodes = (meta.Videos ?? [])
            .Where(v => v is { Season: >= 0, Episode: > 0 })
            .Select(v => new CatalogEpisode(v.Season!.Value, v.Episode!.Value, v.Name))
            .DistinctBy(e => (e.Season, e.Episode))
            .OrderBy(e => e.Season)
            .ThenBy(e => e.Episode)
            .ToList();
        return new CatalogTitle(
            id,
            isShow,
            meta.Name,
            year.Success ? int.Parse(year.Value, CultureInfo.InvariantCulture) : null,
            SafePoster(meta.Poster),
            meta.Description,
            episodes,
            IsAnime(meta));
    }

    [GeneratedRegex(@"^tt\d{5,12}\z")]
    private static partial Regex ImdbId();

    [GeneratedRegex(@"\d{4}")]
    private static partial Regex FirstYear();

    private static bool IsAnime(ItemDto meta)
        => meta.Genres?.Contains("Animation", StringComparer.OrdinalIgnoreCase) == true
            && meta.Country?.TrimStart().StartsWith("Japan", StringComparison.OrdinalIgnoreCase) == true;

    private static string TypeName(bool isShow) => isShow ? "series" : "movie";

    private static string? SafePoster(string? poster) => poster?.StartsWith("https://", StringComparison.Ordinal) == true ? poster : null;

    private async Task<T?> GetAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<T>(new Uri(_baseUrl, path), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new BrowseException("The catalogue could not be reached. Try again in a moment.", ex);
        }
    }

    private sealed record ListDto([property: JsonPropertyName("metas")] IReadOnlyList<ItemDto>? Metas);

    private sealed record MetaDto([property: JsonPropertyName("meta")] ItemDto? Meta);

    private sealed record ItemDto(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("releaseInfo")] string? ReleaseInfo,
        [property: JsonPropertyName("poster")] string? Poster,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("genres")] IReadOnlyList<string>? Genres,
        [property: JsonPropertyName("country")] string? Country,
        [property: JsonPropertyName("videos")] IReadOnlyList<VideoDto>? Videos);

    private sealed record VideoDto(
        [property: JsonPropertyName("season")] int? Season,
        [property: JsonPropertyName("episode")] int? Episode,
        [property: JsonPropertyName("name")] string? Name);
}
