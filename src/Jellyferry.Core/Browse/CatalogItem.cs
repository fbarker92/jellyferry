namespace Jellyferry.Core.Browse;

/// <summary>
/// One title in a catalogue list.
/// </summary>
/// <param name="Id">The IMDb ID.</param>
/// <param name="Name">The title.</param>
/// <param name="Year">The year or years, as text.</param>
/// <param name="Poster">The poster's address.</param>
public sealed record CatalogItem(string Id, string Name, string? Year, string? Poster);
