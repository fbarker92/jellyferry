using System.Collections.Generic;

namespace Jellyferry.Core.Browse;

/// <summary>
/// What a release was added for, so that another one can take its place.
/// </summary>
/// <param name="TitleId">The IMDb ID.</param>
/// <param name="Season">The season of a show.</param>
/// <param name="Episode">The episode, or null for the whole season.</param>
/// <param name="Resolution">The wanted resolution in lines, such as 1080.</param>
/// <param name="IsAutomatic">Whether Jellyferry chose the release, and may choose the next one if it fails.</param>
/// <param name="Tried">The releases that were tried, including this one.</param>
public sealed record ReleaseRequest(string TitleId, int? Season, int? Episode, int Resolution, bool IsAutomatic, IReadOnlyList<string> Tried);
