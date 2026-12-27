using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// Reads a Real-Debrid account through its REST API.
/// </summary>
public sealed class RealDebridProvider : IDebridProvider, IDisposable
{
    private const int PageSize = 1000;

    // The API allows 250 requests a minute, and refused requests count too, so stay below it.
    private const int RequestsPerMinute = 200;

    // Internal error, unreachable resource, hoster temporarily unavailable, service unavailable.
    // Rate limit errors are left out: retrying those at once makes them worse.
    private static readonly int[] _transientErrors = [-1, 6, 19, 25];

    private readonly HttpClient _httpClient;
    private readonly Func<RealDebridOptions> _options;
    private readonly SlidingWindowRateLimiter _rateLimiter = new(new SlidingWindowRateLimiterOptions
    {
        PermitLimit = RequestsPerMinute,
        Window = TimeSpan.FromMinutes(1),
        SegmentsPerWindow = 12,
        QueueLimit = 1000
    });

    /// <summary>
    /// Initializes a new instance of the <see cref="RealDebridProvider"/> class.
    /// </summary>
    /// <param name="httpClient">The HTTP client for API calls.</param>
    /// <param name="options">Reads the current settings.</param>
    public RealDebridProvider(HttpClient httpClient, Func<RealDebridOptions> options)
    {
        _httpClient = httpClient;
        _options = options;
    }

    /// <inheritdoc />
    public async Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken)
    {
        var user = await SendAsync<UserDto>(HttpMethod.Get, "user", null, cancellationToken).ConfigureAwait(false)
            ?? throw new DebridException("Real-Debrid returned an empty account.");
        return new DebridAccount(string.Equals(user.Type, "premium", StringComparison.Ordinal), user.Expiration);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
    {
        var torrents = new List<DebridTorrent>();
        var received = 0;
        int? total = null;
        for (var page = 1; ; page++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"torrents?page={page}&limit={PageSize}");
            var batch = await SendAsync<List<TorrentDto>>(HttpMethod.Get, path, null, cancellationToken, ReadTotal).ConfigureAwait(false) ?? [];
            received += batch.Count;
            torrents.AddRange(batch.Where(IsReady).Select(t => new DebridTorrent(t.Id, t.Filename, t.Bytes)));
            if (batch.Count < PageSize)
            {
                // A list that was cut short must not look like torrents were removed.
                return received >= (total ?? 0)
                    ? torrents
                    : throw new DebridException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Real-Debrid sent {received} of {total} torrents. The list is incomplete.")) { IsTransient = true };
            }
        }

        void ReadTotal(HttpResponseHeaders headers)
        {
            if (headers.TryGetValues("X-Total-Count", out var values)
                && int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                total = count;
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
    {
        var files = await GetSelectedFilesAsync(torrentId, cancellationToken).ConfigureAwait(false);
        return files.Select(f => new DebridFile(FileId.Create(torrentId, f.File.Id), f.File.Path, f.File.Bytes)).ToList();
    }

    /// <inheritdoc />
    public async Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken)
    {
        if (!FileId.TryParse(fileId, out var torrentId, out var index))
        {
            throw new DebridException("The file ID is not valid.");
        }

        var files = await GetSelectedFilesAsync(torrentId, cancellationToken).ConfigureAwait(false);
        var hosterLink = files.Where(f => f.File.Id == index).Select(f => f.Link).FirstOrDefault()
            ?? throw new DebridException("The file is no longer in the Real-Debrid account.");

        var form = new Dictionary<string, string> { ["link"] = hosterLink };
        var result = await SendAsync<UnrestrictDto>(HttpMethod.Post, "unrestrict/link", form, cancellationToken).ConfigureAwait(false);

        if (!Uri.TryCreate(result?.Download, UriKind.Absolute, out var link)
            || !(link.Scheme == Uri.UriSchemeHttps || (_options().AllowInsecureLinks && link.Scheme == Uri.UriSchemeHttp)))
        {
            throw new DebridException("Real-Debrid returned an unusable link.");
        }

        return link;
    }

    /// <inheritdoc />
    public void Dispose() => _rateLimiter.Dispose();

    private static bool IsReady(TorrentDto torrent) => string.Equals(torrent.Status, "downloaded", StringComparison.Ordinal);

    private async Task<List<(TorrentFileDto File, string Link)>> GetSelectedFilesAsync(string torrentId, CancellationToken cancellationToken)
    {
        var info = await SendAsync<TorrentDto>(HttpMethod.Get, "torrents/info/" + Uri.EscapeDataString(torrentId), null, cancellationToken).ConfigureAwait(false);
        if (info is null || !IsReady(info))
        {
            throw new DebridException("The torrent is not ready on Real-Debrid.");
        }

        // The API has no explicit file-to-link mapping. Links follow the order of the selected files,
        // unless Real-Debrid packed them into an archive, in which case the counts differ.
        var selected = info.Files.Where(f => f.Selected == 1).ToList();
        if (selected.Count != info.Links.Count)
        {
            throw new DebridException("The torrent's files are packed into an archive and cannot be streamed.") { IsUnplayable = true };
        }

        return selected.Zip(info.Links).ToList();
    }

    private async Task<T?> SendAsync<T>(HttpMethod method, string path, Dictionary<string, string>? form, CancellationToken cancellationToken, Action<HttpResponseHeaders>? readHeaders = null)
        where T : class
    {
        var options = _options();
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new DebridException("No Real-Debrid API key is set.");
        }

        using var lease = await _rateLimiter.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
        if (!lease.IsAcquired)
        {
            throw new DebridException("Too many requests are waiting for Real-Debrid.");
        }

        using var request = new HttpRequestMessage(method, new Uri(options.BaseUrl, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey.Trim());
        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(form);
        }

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            readHeaders?.Invoke(response.Headers);
            if (response.StatusCode == HttpStatusCode.NoContent)
            {
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                var code = await ReadErrorCodeAsync(response, cancellationToken).ConfigureAwait(false);
                throw new DebridException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Real-Debrid refused the request (HTTP {(int)response.StatusCode}, error code {code?.ToString(CultureInfo.InvariantCulture) ?? "none"})."))
                {
                    IsTransient = code is { } known ? _transientErrors.Contains(known) : (int)response.StatusCode >= 500
                };
            }

            return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new DebridException("Real-Debrid could not be reached or sent an invalid reply.", ex) { IsTransient = true };
        }
    }

    private static async Task<int?> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorDto>(cancellationToken).ConfigureAwait(false);
            return error?.ErrorCode;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record UserDto(
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("expiration")] DateTimeOffset? Expiration);

    private sealed record TorrentDto
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("filename")]
        public string Filename { get; init; } = string.Empty;

        [JsonPropertyName("bytes")]
        public long Bytes { get; init; }

        [JsonPropertyName("status")]
        public string Status { get; init; } = string.Empty;

        [JsonPropertyName("files")]
        public IReadOnlyList<TorrentFileDto> Files { get; init; } = [];

        [JsonPropertyName("links")]
        public IReadOnlyList<string> Links { get; init; } = [];
    }

    private sealed record TorrentFileDto(
        [property: JsonPropertyName("id")] int Id,
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("bytes")] long Bytes,
        [property: JsonPropertyName("selected")] int Selected);

    private sealed record UnrestrictDto([property: JsonPropertyName("download")] string? Download);

    private sealed record ErrorDto([property: JsonPropertyName("error_code")] int? ErrorCode);
}
