namespace Jellyferry.Core.Library;

/// <summary>
/// Which library a title goes to.
/// </summary>
public enum LibraryChoice
{
    /// <summary>
    /// Jellyferry decides.
    /// </summary>
    Automatic,

    /// <summary>
    /// The Movies or Shows folder.
    /// </summary>
    Standard,

    /// <summary>
    /// The folder for anime.
    /// </summary>
    Anime
}
