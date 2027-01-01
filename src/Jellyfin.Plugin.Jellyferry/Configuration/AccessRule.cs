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

    /// <summary>
    /// Gets or sets a value indicating whether what the user adds goes to libraries of their own.
    /// </summary>
    public bool HasLibrary { get; set; }

    /// <summary>
    /// Gets or sets the name of the user's folders. It stays when the user gets another name.
    /// </summary>
    public string LibraryName { get; set; } = string.Empty;
}
