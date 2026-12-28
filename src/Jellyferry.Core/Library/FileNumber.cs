namespace Jellyferry.Core.Library;

/// <summary>
/// The place of a file in its title.
/// </summary>
/// <param name="Id">The file ID.</param>
/// <param name="Season">The season, or null for a movie.</param>
/// <param name="Episode">The episode, or null for a movie.</param>
public sealed record FileNumber(string Id, int? Season, int? Episode);
