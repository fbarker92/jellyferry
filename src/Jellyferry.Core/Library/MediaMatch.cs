namespace Jellyferry.Core.Library;

/// <summary>
/// What a file in the account is.
/// </summary>
/// <param name="Title">The movie or show title.</param>
/// <param name="Year">The release year, if the name holds one.</param>
/// <param name="Season">The season, or null for a movie.</param>
/// <param name="Episode">The first episode, or null for a movie.</param>
/// <param name="LastEpisode">The last episode if the file holds several.</param>
/// <param name="Quality">A short description that tells versions apart, such as <c>1080p BluRay x265</c>.</param>
public sealed record MediaMatch(string Title, int? Year, int? Season, int? Episode, int? LastEpisode, string Quality)
{
    /// <summary>
    /// Gets a value indicating whether this is an episode.
    /// </summary>
    public bool IsEpisode => Season is not null;
}
