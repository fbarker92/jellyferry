using System.Linq;
using System.Runtime.CompilerServices;
using Jellyfin.Plugin.Jellyferry;
using Xunit;

namespace Jellyferry.Tests;

public sealed class PluginPagesTests
{
    [Fact]
    public void SettingsButtonOpensTheSettingsPage()
    {
        // GetPages needs none of the state that the constructor sets up.
        var plugin = (Plugin)RuntimeHelpers.GetUninitializedObject(typeof(Plugin));
        var pages = plugin.GetPages().ToList();

        // The rule in Jellyfin's web client: the first page in the menu, or else the first page.
        var opened = pages.FirstOrDefault(p => p.EnableInMainMenu) ?? pages[0];
        Assert.EndsWith("configPage.html", opened.EmbeddedResourcePath, System.StringComparison.Ordinal);
        Assert.All(pages, p => Assert.NotNull(typeof(Plugin).Assembly.GetManifestResourceInfo(p.EmbeddedResourcePath)));
    }
}
