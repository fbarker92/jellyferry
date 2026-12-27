namespace Jellyfin.Plugin.Jellyferry.Configuration;

/// <summary>
/// The resolution that one device or user prefers.
/// </summary>
public class ResolutionRule
{
    /// <summary>
    /// Gets or sets a value indicating whether the rule is for a device rather than a user.
    /// </summary>
    public bool IsDevice { get; set; }

    /// <summary>
    /// Gets or sets the ID of the device or user.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the resolution in lines.
    /// </summary>
    public int Resolution { get; set; }
}
