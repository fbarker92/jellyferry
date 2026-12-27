using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// A debrid service that can fetch new torrents.
/// </summary>
public interface IDebridAdder
{
    /// <summary>
    /// Looks for a torrent that is already in the account, finished or not.
    /// </summary>
    /// <param name="infoHash">The torrent's hash.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The torrent ID, or null.</returns>
    Task<string?> FindAsync(string infoHash, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a magnet link.
    /// </summary>
    /// <param name="magnet">The link.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The new torrent ID.</returns>
    Task<string> AddMagnetAsync(string magnet, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a torrent file.
    /// </summary>
    /// <param name="torrent">The file's contents.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The new torrent ID.</returns>
    Task<string> AddFileAsync(byte[] torrent, CancellationToken cancellationToken);

    /// <summary>
    /// Gets how far a torrent is.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The progress and all files.</returns>
    Task<TorrentProgress> GetProgressAsync(string torrentId, CancellationToken cancellationToken);

    /// <summary>
    /// Chooses which files to fetch. The service starts after this.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="fileIds">The file IDs.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    Task SelectFilesAsync(string torrentId, IEnumerable<string> fileIds, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a torrent from the account.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    Task DeleteAsync(string torrentId, CancellationToken cancellationToken);
}
