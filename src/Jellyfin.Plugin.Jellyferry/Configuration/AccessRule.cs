namespace Jellyfin.Plugin.Jellyferry.Configuration;

/// <summary>
/// A user who may browse and add titles without being an administrator.
/// </summary>
public class AccessRule
{
    /// <summary>
    /// Gets or sets the ID of the user.
    /// </summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many titles the user may add in 24 hours, or 0 for no limit.
    /// </summary>
    public int DailyLimit { get; set; }
}
