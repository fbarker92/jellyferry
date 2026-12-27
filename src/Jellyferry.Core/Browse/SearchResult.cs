using System.Collections.Generic;

namespace Jellyferry.Core.Browse;

/// <summary>
/// The outcome of a search.
/// </summary>
/// <param name="Releases">The releases, best first.</param>
/// <param name="Problems">One sentence for each source that failed.</param>
public sealed record SearchResult(IReadOnlyList<FoundRelease> Releases, IReadOnlyList<string> Problems);
