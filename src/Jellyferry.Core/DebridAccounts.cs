using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core;

/// <summary>
/// The user's accounts, in the order in which they are used. Every ID says which account it belongs to.
/// </summary>
/// <param name="accounts">An account for every service.</param>
/// <param name="getOrder">Reads which services have a key, the preferred one first.</param>
/// <param name="logger">The logger.</param>
public sealed class DebridAccounts(IReadOnlyList<IDebridAccount> accounts, Func<IEnumerable<DebridService>> getOrder, ILogger logger) : ILinkResolver, IDebridAdder
{
    /// <summary>
    /// Gets the accounts that are set up, the preferred one first.
    /// </summary>
    public IReadOnlyList<IDebridAccount> Active => getOrder().Select(s => accounts.First(a => a.Service == s)).ToList();

    /// <summary>
    /// Finds the account of a torrent or file.
    /// </summary>
    /// <param name="id">The torrent or file ID.</param>
    /// <returns>The account.</returns>
    public IDebridAccount Get(string id)
    {
        var service = DebridService.Of(id);
        return accounts.First(a => a.Service == service);
    }

    /// <inheritdoc />
    public Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken) => Get(fileId).ResolveAsync(fileId, cancellationToken);

    /// <inheritdoc />
    public Task<string?> FindAsync(string infoHash, CancellationToken cancellationToken)
        => TryEachAsync(a => a.FindAsync(infoHash, cancellationToken), id => id is not null);

    /// <inheritdoc />
    public async Task<string> AddMagnetAsync(string magnet, CancellationToken cancellationToken)
        => (await TryEachAsync(async a => (string?)await a.AddMagnetAsync(magnet, cancellationToken).ConfigureAwait(false), _ => true).ConfigureAwait(false))!;

    /// <inheritdoc />
    public async Task<string> AddFileAsync(byte[] torrent, CancellationToken cancellationToken)
        => (await TryEachAsync(async a => (string?)await a.AddFileAsync(torrent, cancellationToken).ConfigureAwait(false), _ => true).ConfigureAwait(false))!;

    /// <inheritdoc />
    public Task<TorrentProgress> GetProgressAsync(string torrentId, CancellationToken cancellationToken) => Get(torrentId).GetProgressAsync(torrentId, cancellationToken);

    /// <inheritdoc />
    public Task SelectFilesAsync(string torrentId, IEnumerable<string> fileIds, CancellationToken cancellationToken) => Get(torrentId).SelectFilesAsync(torrentId, fileIds, cancellationToken);

    /// <inheritdoc />
    public Task DeleteAsync(string torrentId, CancellationToken cancellationToken) => Get(torrentId).DeleteAsync(torrentId, cancellationToken);

    // The next account helps when one is down or has reached a limit. A release that a service refuses is not taken to another one.
    private async Task<string?> TryEachAsync(Func<IDebridAccount, Task<string?>> action, Func<string?, bool> isDone)
    {
        var active = Active;
        if (active.Count == 0)
        {
            throw new DebridException("No debrid account is set up.");
        }

        DebridException? problem = null;
        var answered = false;
        foreach (var account in active)
        {
            try
            {
                var result = await action(account).ConfigureAwait(false);
                answered = true;
                if (isDone(result))
                {
                    return result;
                }
            }
            catch (DebridException ex) when (!ex.IsRefused)
            {
                if (active.Count > 1)
                {
                    logger.LogWarning("{Service} could not be used: {Reason}", account.Service.Name, ex.Message);
                }

                problem ??= ex;
            }
        }

        return answered ? null : throw problem!;
    }
}
