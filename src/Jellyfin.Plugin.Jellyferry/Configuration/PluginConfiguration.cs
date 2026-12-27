using System.Diagnostics.CodeAnalysis;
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
    /// Gets or sets the addresses of the connected release sources. They can hold keys.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public string[] ReleaseSources { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether titles that stream from the debrid service get a cloud on their pictures.
    /// </summary>
    public bool ShowCloud { get; set; } = true;

    /// <summary>
    /// Gets or sets the most connections open to the debrid service at once. Read when Jellyfin starts.
    /// </summary>
    public int MaxConnections { get; set; } = RelayOptions.DefaultMaxConnections;
}
