using System.Collections.Generic;
using Jellyferry.Core.Library;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// A correction of a wrong match.
/// </summary>
/// <param name="Title">The title that the files have now, or null if they were not recognised.</param>
/// <param name="Target">What they really are.</param>
/// <param name="IsAnime">Whether that is anime, or null if it is not known.</param>
/// <param name="Files">The files.</param>
public sealed record FixRequest(LibraryTitle? Title, LibraryTitle Target, bool? IsAnime, IReadOnlyList<FileNumber> Files);
