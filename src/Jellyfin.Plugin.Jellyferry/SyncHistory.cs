using Jellyferry.Core.Library;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Remembers what the last complete sync did. A sync follows every start of Jellyfin, so this is not saved.
/// </summary>
public class SyncHistory
{
    /// <summary>
    /// Gets or sets the last result.
    /// </summary>
    public SyncResult? Last { get; set; }
}
