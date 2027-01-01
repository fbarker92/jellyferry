using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// Turns files into direct links.
/// </summary>
public interface ILinkResolver
{
    /// <summary>
    /// Resolves a file to a direct link. The link is a secret and must not be logged or sent to a client.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The direct link.</returns>
    Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken);
}
