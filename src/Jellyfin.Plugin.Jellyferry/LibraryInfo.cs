using System.Collections.Generic;
using Jellyferry.Core.Library;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The library as the pages show it.
/// </summary>
/// <param name="Folders">The folders for movies, shows, anime shows and anime movies.</param>
/// <param name="Titles">The titles in the library.</param>
public sealed record LibraryInfo(IReadOnlyList<LibraryFolderInfo> Folders, IReadOnlyList<SortedTitle> Titles);
