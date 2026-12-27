namespace Jellyferry.Core.Browse;

/// <summary>
/// One episode of a show.
/// </summary>
/// <param name="Season">The season number.</param>
/// <param name="Episode">The episode number.</param>
/// <param name="Name">The episode title.</param>
public sealed record CatalogEpisode(int Season, int Episode, string? Name);
