using System;

namespace Jellyferry.Core.Library;

/// <summary>
/// What is known about where a title belongs.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Choice">What the user chose.</param>
/// <param name="IsAnime">Whether it is anime, or null if that is not known yet.</param>
/// <param name="CheckAgain">When to look it up again, if the catalogue did not know it.</param>
/// <param name="Folder">The folder it is in, or null if it is not in the library.</param>
public sealed record SortedTitle(LibraryTitle Title, LibraryChoice Choice, bool? IsAnime, DateTimeOffset? CheckAgain, string? Folder);
