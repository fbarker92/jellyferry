using System.Collections.Generic;
using Jellyferry.Core.Library;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// A title as the browse page shows it.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Choice">The library that the user chose.</param>
/// <param name="IsAnime">Whether it is anime, or null if that is not known.</param>
/// <param name="Folder">The folder it is in, or would be in if it were shown.</param>
/// <param name="IsShown">Whether it is in the library, rather than hidden.</param>
/// <param name="IsFixed">Whether a user corrected its match.</param>
/// <param name="Owners">The users whose own libraries it is in, by the name of their folders.</param>
/// <param name="IsShared">Whether it is in a library that is not anybody's own.</param>
public sealed record TitleInfo(LibraryTitle Title, LibraryChoice Choice, bool? IsAnime, string Folder, bool IsShown, bool IsFixed, IReadOnlyList<string> Owners, bool IsShared);
