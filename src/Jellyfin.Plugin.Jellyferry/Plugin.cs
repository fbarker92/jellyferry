using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The Jellyferry plugin.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">The application paths.</param>
    /// <param name="xmlSerializer">The XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        if (Configuration.MoveOldKey())
        {
            SaveConfiguration();
        }
    }

    /// <summary>
    /// Gets the loaded plugin.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Jellyferry";

    /// <inheritdoc />
    public override string Description => "Ferries your debrid library through Jellyfin.";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse("47844dce-eb19-4a07-9506-778f3e18094b");

    /// <inheritdoc />
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        // A settings page that was open during the update still sends the key the old way.
        (configuration as PluginConfiguration)?.MoveOldKey();
        base.UpdateConfiguration(configuration);
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        // Jellyfin's Settings button opens the first page that is in the menu, so this one must be there and come first.
        new PluginPageInfo
        {
            Name = Name,
            DisplayName = "Jellyferry settings",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "settings"
        },
        new PluginPageInfo
        {
            Name = "JellyferryBrowse",
            DisplayName = "Jellyferry",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.browsePage.html",
            EnableInMainMenu = true,
            MenuIcon = "travel_explore"
        },
        new PluginPageInfo
        {
            Name = "JellyferryStatus",
            DisplayName = "Jellyferry status",
            EmbeddedResourcePath = GetType().Namespace + ".Configuration.statusPage.html",
            EnableInMainMenu = true,
            MenuIcon = "monitor_heart"
        }
    ];
}
