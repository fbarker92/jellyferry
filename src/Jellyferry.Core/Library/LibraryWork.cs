using System.Collections.Generic;

namespace Jellyferry.Core.Library;

/// <summary>
/// The files that belong to one title.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Files">Its files.</param>
public sealed record LibraryWork(LibraryTitle Title, IReadOnlyList<(DebridFile File, MediaMatch Match)> Files);
