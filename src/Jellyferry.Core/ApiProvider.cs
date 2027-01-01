using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// What the services with a JSON API have in common: the key, the rate limit, and replies that say themselves whether they are errors.
/// </summary>
public abstract class ApiProvider : IDebridAccount, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly Func<DebridOptions> _options;
    private readonly SlidingWindowRateLimiter _rateLimiter;

    /// <summary>
    /// Initializes a new instance of the <see cref="ApiProvider"/> class.
    /// </summary>
    /// <param name="service">The service.</param>
    /// <param name="httpClient">The HTTP client for API calls.</param>
    /// <param name="options">Reads the current settings.</param>
    /// <param name="requestsPerMinute">How many requests to send at most. Stay below the service's limit.</param>
    protected ApiProvider(DebridService service, HttpClient httpClient, Func<DebridOptions> options, int requestsPerMinute)
    {
        Service = service;
        _httpClient = httpClient;
        _options = options;
        _rateLimiter = new SlidingWindowRateLimiter(new SlidingWindowRateLimiterOptions
        {
            PermitLimit = requestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 12,
            QueueLimit = 1000
        });
    }

    /// <inheritdoc />
    public DebridService Service { get; }

    /// <summary>
    /// Gets the API key.
    /// </summary>
    protected string ApiKey => _options().ApiKey.Trim();

    /// <inheritdoc />
    public abstract Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<string?> FindAsync(string infoHash, CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<string> AddMagnetAsync(string magnet, CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<string> AddFileAsync(byte[] torrent, CancellationToken cancellationToken);

    /// <inheritdoc />
    public abstract Task<TorrentProgress> GetProgressAsync(string torrentId, CancellationToken cancellationToken);

    /// <inheritdoc />
    public Task SelectFilesAsync(string torrentId, IEnumerable<string> fileIds, CancellationToken cancellationToken)
        => throw new DebridException(Service.Name + " does not let files be chosen.");

    /// <inheritdoc />
    public abstract Task DeleteAsync(string torrentId, CancellationToken cancellationToken);

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Reads a property.
    /// </summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property.</param>
    /// <returns>The value, or null if it is missing or null.</returns>
    protected static JsonElement? Get(JsonElement? element, string name)
        => element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>
    /// Reads a list.
    /// </summary>
    /// <param name="element">The object with the list.</param>
    /// <param name="name">The name of the list.</param>
    /// <returns>The items.</returns>
    protected static IEnumerable<JsonElement> GetList(JsonElement? element, string name)
        => Get(element, name) is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray() : [];

    /// <summary>
    /// Reads a text or a number as text. The services are not strict about which of them an ID is.
    /// </summary>
    /// <param name="element">The object with the text.</param>
    /// <param name="name">The name of the text.</param>
    /// <returns>The text, or null.</returns>
    protected static string? GetText(JsonElement? element, string name) => Get(element, name) switch
    {
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: JsonValueKind.Number } number => number.GetRawText(),
        _ => null
    };

    /// <summary>
    /// Reads a number, also if it is sent as text.
    /// </summary>
    /// <param name="element">The object with the number.</param>
    /// <param name="name">The name of the number.</param>
    /// <returns>The number, or null.</returns>
    protected static double? GetNumber(JsonElement? element, string name)
        => double.TryParse(GetText(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>
    /// Reads a yes or no.
    /// </summary>
    /// <param name="element">The object with the answer.</param>
    /// <param name="name">The name of the answer.</param>
    /// <returns>Whether it is true.</returns>
    protected static bool IsTrue(JsonElement? element, string name) => Get(element, name) is { ValueKind: JsonValueKind.True };

    /// <summary>
    /// Reads a time in seconds since 1970.
    /// </summary>
    /// <param name="element">The object with the time.</param>
    /// <param name="name">The name of the time.</param>
    /// <returns>The time, or null.</returns>
    protected static DateTimeOffset? GetTime(JsonElement? element, string name)
        => GetNumber(element, name) is > 0 and < 1e11 and var seconds ? DateTimeOffset.FromUnixTimeSeconds((long)seconds) : null;

    /// <summary>
    /// Releases the rate limiter.
    /// </summary>
    /// <param name="disposing">Whether this is called by <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _rateLimiter.Dispose();
        }
    }

    /// <summary>
    /// Finds out whether a reply is an error.
    /// </summary>
    /// <param name="reply">The reply.</param>
    /// <returns>The error code, or null if all is well.</returns>
    protected abstract string? FindError(JsonElement reply);

    /// <summary>
    /// Explains an error code.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The error, or null if the code is not known.</returns>
    protected abstract DebridException? Explain(string code);

    /// <summary>
    /// Checks that a link may be used.
    /// </summary>
    /// <param name="link">The link as the service sent it.</param>
    /// <returns>The checked link.</returns>
    protected Uri ReadLink(string? link)
        => Uri.TryCreate(link, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || (_options().AllowInsecureLinks && url.Scheme == Uri.UriSchemeHttp))
            ? url
            : throw new DebridException(Service.Name + " returned an unusable link.");

    /// <summary>
    /// Creates the error for a torrent or file that is gone.
    /// </summary>
    /// <returns>The error.</returns>
    protected DebridException Missing() => new($"This is no longer in the {Service.Name} account.") { IsMissing = true };

    /// <summary>
    /// Creates the error for a torrent that is still being fetched.
    /// </summary>
    /// <returns>The error.</returns>
    protected DebridException NotReady() => new($"The torrent is not ready on {Service.Name}.");

    /// <summary>
    /// Creates the error for a wrong key.
    /// </summary>
    /// <returns>The error.</returns>
    protected DebridException WrongKey() => new($"{Service.Name} does not accept the API key. Check it on Jellyferry's status page.");

    /// <summary>
    /// Sends a request.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="path">The path after the base URL.</param>
    /// <param name="content">The body.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The reply.</returns>
    protected async Task<JsonElement> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        var options = _options();
        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new DebridException($"No {Service.Name} API key is set.");
        }

        using var lease = await _rateLimiter.AcquireAsync(1, cancellationToken).ConfigureAwait(false);
        if (!lease.IsAcquired)
        {
            throw new DebridException($"Too many requests are waiting for {Service.Name}.");
        }

        using var request = new HttpRequestMessage(method, new Uri(options.BaseUrl, path)) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey.Trim());
        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            JsonElement? reply = null;
            try
            {
                using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
                reply = document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
            }
            catch (JsonException)
            {
                // A proxy's error page, for example. The status says enough.
            }

            var code = reply is null ? null : FindError(reply.Value);
            if (code is not null && Explain(code) is { } known)
            {
                throw known;
            }

            if (reply is null || code is not null)
            {
                // Codes are short words. Anything else could be a text that holds more than it should.
                var shown = code is { Length: < 50 } && code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? code : "none";
                throw new DebridException(string.Create(CultureInfo.InvariantCulture, $"{Service.Name} refused the request (HTTP {(int)response.StatusCode}, error code {shown})."))
                {
                    IsTransient = (int)response.StatusCode >= 500
                };
            }

            return reply.Value;
        }
        catch (HttpRequestException ex)
        {
            throw new DebridException(Service.Name + " could not be reached or sent an invalid reply.", ex) { IsTransient = true };
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DebridException(Service.Name + " took too long to answer.", ex) { IsTransient = true };
        }
    }
}
