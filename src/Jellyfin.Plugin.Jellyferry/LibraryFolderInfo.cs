namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// One of the folders that sync manages.
/// </summary>
/// <param name="Name">The folder's name.</param>
/// <param name="Path">The full path.</param>
/// <param name="IsInLibrary">Whether a Jellyfin library uses it.</param>
public sealed record LibraryFolderInfo(string Name, string Path, bool IsInLibrary);
