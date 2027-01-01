using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Knows the folders that sync manages, and which of them are in a Jellyfin library.
/// </summary>
public class LibraryFolders
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryFolders"/> class.
    /// </summary>
    /// <param name="paths">Jellyfin's folders.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    public LibraryFolders(IApplicationPaths paths, ILibraryManager libraryManager)
    {
        // Not in DataPath: Jellyfin 12.4 stores paths in there in another form, then fails to find
        // the other versions of a title and removes them.
        Root = Path.Combine(paths.ProgramDataPath, "jellyferry");
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Gets the full path of the folder that sync manages.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// Finds the top folders that are in a Jellyfin library.
    /// </summary>
    /// <returns>The names of the folders.</returns>
    public IReadOnlySet<string> GetActive()
    {
        var locations = _libraryManager.GetVirtualFolders().SelectMany(f => f.Locations ?? []).Select(WithSeparator).ToList();
        return LibraryPlan.TopFolders
            .Where(folder => locations.Exists(l => WithSeparator(Path.Combine(Root, folder)).StartsWith(l, StringComparison.Ordinal)))
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Lists the top folders.
    /// </summary>
    /// <returns>The folders.</returns>
    public IReadOnlyList<LibraryFolderInfo> List()
    {
        var active = GetActive();
        return LibraryPlan.TopFolders.Select(f => new LibraryFolderInfo(f, Path.Combine(Root, f), active.Contains(f))).ToList();
    }

    /// <summary>
    /// Tells whether an item streams from the debrid service.
    /// </summary>
    /// <param name="item">A movie, episode, season or show.</param>
    /// <returns>Whether its main version does.</returns>
    public bool IsStreamed(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item switch
        {
            Video video => video.IsShortcut && RelayController.IsRelayPath(video.ShortcutPath),
            Series or Season => item.Path?.StartsWith(WithSeparator(Root), StringComparison.Ordinal) == true,
            _ => false
        };
    }

    private static string WithSeparator(string path) => path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
}
