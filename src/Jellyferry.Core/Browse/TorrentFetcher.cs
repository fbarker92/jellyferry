using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Gets a torrent file or magnet link from a source.
/// </summary>
public sealed class TorrentFetcher
{
    private const int MaxRedirects = 5;
    private readonly HttpClient _httpClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="TorrentFetcher"/> class.
    /// </summary>
    /// <param name="httpClient">An HTTP client that does not follow redirects and limits the reply size.</param>
    public TorrentFetcher(HttpClient httpClient) => _httpClient = httpClient;

    /// <summary>
    /// Checks whether two addresses lead to the same server.
    /// </summary>
    /// <param name="first">The first address.</param>
    /// <param name="second">The second address.</param>
    /// <returns>Whether they do.</returns>
    public static bool IsSameServer(Uri first, Uri second)
        => Uri.Compare(first, second, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    /// <summary>
    /// Opens a link from a source.
    /// </summary>
    /// <param name="link">The link.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A magnet link or a torrent file.</returns>
    public async Task<(string? Magnet, byte[]? File)> FetchAsync(Uri link, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        var url = link;
        try
        {
            for (var i = 0; i < MaxRedirects; i++)
            {
                using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (response.Headers.Location is { } location)
                {
                    if (MagnetLink.FindHash(location.OriginalString) is not null)
                    {
                        return (location.OriginalString, null);
                    }

                    url = new Uri(url, location);
                    if (!IsSameServer(url, link))
                    {
                        throw new BrowseException("The source sends this release from another server, which is not allowed. Choose another release.");
                    }

                    continue;
                }

                response.EnsureSuccessStatusCode();
                var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                var text = data.Length < 10_000 ? System.Text.Encoding.UTF8.GetString(data).Trim() : null;
                return MagnetLink.FindHash(text) is not null ? (text, null)
                    : data.Length > 0 && data[0] == 'd' ? (null, data)
                    : throw new BrowseException("The source did not send a torrent. Choose another release.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new BrowseException("The source did not send the torrent. Try again or choose another release.", ex);
        }

        throw new BrowseException("The source did not send the torrent. Choose another release.");
    }
}
