namespace Jellyfin.Plugin.Jellyferry.Configuration;

/// <summary>
/// An account at a debrid service.
/// </summary>
public class AccountSettings
{
    /// <summary>
    /// Gets or sets the short name of the service.
    /// </summary>
    public string Service { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the API key.
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;
}
