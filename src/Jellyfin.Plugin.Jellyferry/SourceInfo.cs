using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// What the menu needs to know to change the source of a title.
/// </summary>
/// <param name="Name">The title.</param>
/// <param name="Versions">The versions in the library, the one that plays by default first.</param>
/// <param name="Added">The names of releases that were added before.</param>
public sealed record SourceInfo(string Name, IReadOnlyList<SourceVersion> Versions, IReadOnlyList<string> Added);
