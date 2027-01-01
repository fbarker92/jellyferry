using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyferry.Core.Library;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Gets the subtitle files of a version before it plays.
/// </summary>
/// <param name="fetcher">Fetches the files.</param>
/// <param name="folders">Knows the folder that sync manages.</param>
/// <param name="configuration">Reads the settings.</param>
public class Subtitles(SubtitleFetcher fetcher, LibraryFolders folders, Func<PluginConfiguration> configuration)
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Fetches the subtitles that are not there yet.
    /// </summary>
    /// <param name="version">The version.</param>
    /// <param name="user">The user who plays it, if known.</param>
    /// <returns>Whether there are new files, so that Jellyfin has to look at the version again.</returns>
    public async Task<bool> FetchAsync(BaseItem version, User? user)
    {
        ArgumentNullException.ThrowIfNull(version);
        var settings = configuration();
        if (!settings.FetchSubtitles || version is not Video { IsShortcut: true } video || RelayController.GetFileId(video.ShortcutPath) is not { } fileId)
        {
            return false;
        }

        // A .strm file that somebody made by hand can be anywhere.
        var path = folders.GetRelativePath(video);
        if (Path.IsPathRooted(path) || path.StartsWith("..", StringComparison.Ordinal))
        {
            return false;
        }

        var languages = new[] { user?.SubtitleLanguagePreference, settings.PreferredLanguage, "en" }.Select(SubtitleMatcher.GetCode).OfType<string>().Distinct().ToList();
        return await fetcher.FetchAsync(path, fileId, languages, _timeout).ConfigureAwait(false);
    }
}
