using System.Collections.Generic;

namespace Jellyferry.Core.Browse;

/// <summary>
/// The details of one title.
/// </summary>
/// <param name="Id">The IMDb ID.</param>
/// <param name="IsShow">Whether this is a show.</param>
/// <param name="Name">The title.</param>
/// <param name="Year">The release year, or a show's first year.</param>
/// <param name="Poster">The poster's address.</param>
/// <param name="Description">The plot.</param>
/// <param name="Episodes">A show's episodes.</param>
/// <param name="IsAnime">Whether it is anime: animation that comes from Japan first. Null if that is not known.</param>
public sealed record CatalogTitle(string Id, bool IsShow, string Name, int? Year, string? Poster, string? Description, IReadOnlyList<CatalogEpisode> Episodes, bool? IsAnime = null);
