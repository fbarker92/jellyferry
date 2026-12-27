using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core.Browse;

/// <summary>
/// A place to look for releases, connected by the user.
/// </summary>
public interface IReleaseSource
{
    /// <summary>
    /// Finds releases of a title.
    /// </summary>
    /// <param name="query">What to look for.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The releases.</returns>
    Task<IReadOnlyList<Release>> FindAsync(ReleaseQuery query, CancellationToken cancellationToken);
}
