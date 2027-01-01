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
    private readonly Func<IReadOnlyList<LibraryOwner>> _getOwners;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryFolders"/> class.
    /// </summary>
    /// <param name="paths">Jellyfin's folders.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    public LibraryFolders(IApplicationPaths paths, ILibraryManager libraryManager)
        : this(paths, libraryManager, () => Plugin.Instance?.Configuration.ListOwners() ?? [])
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryFolders"/> class.
    /// </summary>
    /// <param name="paths">Jellyfin's folders.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="getOwners">Reads which users have libraries of their own.</param>
    internal LibraryFolders(IApplicationPaths paths, ILibraryManager libraryManager, Func<IReadOnlyList<LibraryOwner>> getOwners)
    {
        // Not in DataPath: Jellyfin 12.4 stores paths in there in another form, then fails to find
        // the other versions of a title and removes them.
        Root = Path.Combine(paths.ProgramDataPath, "jellyferry");
        _libraryManager = libraryManager;
        _getOwners = getOwners;
    }

    /// <summary>
    /// Gets the full path of the folder that sync manages.
    /// </summary>
    public string Root { get; }

    /// <summary>
    /// Gets the users who have libraries of their own.
    /// </summary>
    public IReadOnlyList<LibraryOwner> Owners => _getOwners();

    /// <summary>
    /// Finds whose own library an item is in.
    /// </summary>
    /// <param name="item">A movie, episode, season or show.</param>
    /// <returns>The user's ID, or an empty ID if it is not in anybody's own.</returns>
    public Guid FindOwner(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var folder = GetRelativePath(item).Split('/')[0];
        return Owners.FirstOrDefault(o => folder.EndsWith($" ({o.Name})", StringComparison.Ordinal))?.UserId ?? Guid.Empty;
    }

    /// <summary>
    /// Gets the path of an item in the folder that sync manages.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The relative path.</returns>
    public string GetRelativePath(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Path.GetRelativePath(Root, item.Path).Replace('\\', '/');
    }

    /// <summary>
    /// Finds the top folders that are in a Jellyfin library.
    /// </summary>
    /// <returns>The names of the folders.</returns>
    public IReadOnlySet<string> GetActive()
    {
        var locations = _libraryManager.GetVirtualFolders().SelectMany(f => f.Locations ?? []).Select(WithSeparator).ToList();
        return LibraryPlan.ListTopFolders(Owners)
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
        return LibraryPlan.TopFolders.Select(f => Describe(f, f, null))
            .Concat(Owners.SelectMany(o => new[] { LibraryPlan.MoviesFolder, LibraryPlan.ShowsFolder }.Select(f => Describe(LibraryPlan.GetOwnFolder(f, o), f, o.UserId))))
            .ToList();

        LibraryFolderInfo Describe(string name, string kind, Guid? owner)
            => new(name, Path.Combine(Root, name), active.Contains(name), kind is LibraryPlan.ShowsFolder or LibraryPlan.AnimeFolder, owner);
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
