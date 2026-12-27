namespace Jellyferry.Core.Browse;

/// <summary>
/// What to look for.
/// </summary>
/// <param name="Title">The title.</param>
/// <param name="Season">The season of a show.</param>
/// <param name="Episode">The episode, or null for the whole season.</param>
public sealed record ReleaseQuery(CatalogTitle Title, int? Season, int? Episode);
