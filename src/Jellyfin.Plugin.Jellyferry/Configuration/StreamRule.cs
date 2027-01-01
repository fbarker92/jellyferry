namespace Jellyfin.Plugin.Jellyferry.Configuration;

/// <summary>
/// How many videos a user may stream at once.
/// </summary>
public class StreamRule
{
    /// <summary>
    /// Gets or sets the user's ID.
    /// </summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many devices may play from the debrid services at the same time.
    /// </summary>
    public int MaxStreams { get; set; }
}
