using Jellyferry.Core;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Jellyferry.Configuration;

/// <summary>
/// The plugin settings.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the Real-Debrid API key.
    /// </summary>
    public string RealDebridApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the most connections open to the debrid service at once. Read when Jellyfin starts.
    /// </summary>
    public int MaxConnections { get; set; } = RelayOptions.DefaultMaxConnections;
}
