namespace Jellyferry.Core.Library;

/// <summary>
/// A title that is read wrongly from release names, and what it really is.
/// </summary>
/// <param name="From">The title in the names.</param>
/// <param name="To">The right title.</param>
public sealed record TitleFix(LibraryTitle From, LibraryTitle To);
