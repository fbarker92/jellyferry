using System;
using System.Collections.Generic;

namespace Jellyferry.Core.Library;

/// <summary>
/// What is known about where a title belongs.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Choice">What the user chose.</param>
/// <param name="IsAnime">Whether it is anime, or null if that is not known yet.</param>
/// <param name="CheckAgain">When to look it up again, if the catalogue did not know it.</param>
/// <param name="Folder">The folder it is in, or null if it is not in the account.</param>
/// <param name="IsWanted">Whether the user wants it in the library, or null if the settings decide.</param>
/// <param name="IsShown">Whether it was in the library after the last sync, rather than hidden.</param>
/// <param name="Owners">The users, by the name of their folders, whose own libraries it is in.</param>
/// <param name="IsShared">Whether it is in the library that is not anybody's own.</param>
public sealed record SortedTitle(LibraryTitle Title, LibraryChoice Choice, bool? IsAnime, DateTimeOffset? CheckAgain, string? Folder, bool? IsWanted = null, bool IsShown = true, IReadOnlyList<string>? Owners = null, bool IsShared = true);
