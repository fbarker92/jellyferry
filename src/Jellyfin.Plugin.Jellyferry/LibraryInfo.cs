using System.Collections.Generic;
using Jellyferry.Core.Library;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The library as the pages show it.
/// </summary>
/// <param name="Folders">The folders for movies, shows, anime shows and anime movies.</param>
/// <param name="Titles">The titles in the account, also the hidden ones.</param>
/// <param name="Unrecognised">The files whose names say too little.</param>
/// <param name="OnlyPicked">Whether titles that nobody chose are hidden.</param>
public sealed record LibraryInfo(IReadOnlyList<LibraryFolderInfo> Folders, IReadOnlyList<TitleInfo> Titles, IReadOnlyList<LibraryFile> Unrecognised, bool OnlyPicked);
