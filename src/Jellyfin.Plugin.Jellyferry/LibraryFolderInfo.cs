using System;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// One of the folders that sync manages.
/// </summary>
/// <param name="Name">The folder's name.</param>
/// <param name="Path">The full path.</param>
/// <param name="IsInLibrary">Whether a Jellyfin library uses it.</param>
/// <param name="IsShow">Whether it is for shows, rather than movies.</param>
/// <param name="Owner">The ID of the user whose own folder it is, or null.</param>
public sealed record LibraryFolderInfo(string Name, string Path, bool IsInLibrary, bool IsShow, Guid? Owner = null);
