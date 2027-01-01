using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// A debrid service that can list the files in an account and turn one into a direct link.
/// </summary>
public interface IDebridProvider : ILinkResolver
{
    /// <summary>
    /// Gets the service.
    /// </summary>
    DebridService Service { get; }

    /// <summary>
    /// Checks that the configured account works.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The account state.</returns>
    Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Lists the torrents in the account. A failure throws; it never returns a partial list.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The complete list.</returns>
    Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Lists the playable files of one torrent.
    /// </summary>
    /// <param name="torrentId">The provider's torrent ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files.</returns>
    Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken);
}
