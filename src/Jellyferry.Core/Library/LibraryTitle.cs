namespace Jellyferry.Core.Library;

/// <summary>
/// A movie or show in the library.
/// </summary>
/// <param name="IsShow">Whether it is a show.</param>
/// <param name="Name">The title.</param>
/// <param name="Year">The release year, if known.</param>
public sealed record LibraryTitle(bool IsShow, string Name, int? Year);
