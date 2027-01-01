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
    /// Gets or sets a value indicating whether the library holds only titles that somebody chose, instead of the whole account.
    /// </summary>
    public bool OnlyPicked { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether titles that stream from the debrid service get a cloud on their pictures.
    /// </summary>
    public bool ShowCloud { get; set; } = true;

    /// <summary>
    /// Gets or sets the resolution in lines for everyone without a rule.
    /// </summary>
    public int DefaultResolution { get; set; } = 1080;

    /// <summary>
    /// Gets or sets the two-letter code of the language that releases should have, or nothing for no preference.
    /// </summary>
    public string PreferredLanguage { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the devices and users that prefer another resolution.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public ResolutionRule[] ResolutionRules { get; set; } = [];

    /// <summary>
    /// Gets or sets the users who may browse and add titles. Administrators always can.
    /// </summary>
    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "Jellyfin saves the settings as XML.")]
    public AccessRule[] AccessRules { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether Jellyfin's web client gets a "Change source" menu entry.
    /// </summary>
    public bool ShowChangeSource { get; set; } = true;

    /// <summary>
    /// Gets or sets the most connections open to the debrid service at once. Read when Jellyfin starts.
    /// </summary>
    public int MaxConnections { get; set; } = RelayOptions.DefaultMaxConnections;
}
