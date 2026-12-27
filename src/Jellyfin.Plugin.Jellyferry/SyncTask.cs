using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Adds and removes library files to match the debrid account.
/// </summary>
public class SyncTask : IScheduledTask
{
    private const int LoggedNames = 20;

    // At most 150 requests a minute, so playback always finds room in the rate limit.
    private static readonly TimeSpan _requestInterval = TimeSpan.FromMilliseconds(400);

    private readonly IDebridProvider _provider;
    private readonly RelayUrls _urls;
    private readonly ReleaseAdder _adder;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly ILogger<SyncTask> _logger;
    private readonly string _root;

    /// <summary>
    /// Initializes a new instance of the <see cref="SyncTask"/> class.
    /// </summary>
    /// <param name="provider">The debrid provider.</param>
    /// <param name="urls">Builds the relay URLs.</param>
    /// <param name="adder">Knows the titles that were chosen in the browser.</param>
    /// <param name="paths">Jellyfin's folders.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="libraryMonitor">Jellyfin's file change monitor.</param>
    /// <param name="logger">The logger.</param>
    public SyncTask(
        IDebridProvider provider,
        RelayUrls urls,
        ReleaseAdder adder,
        IApplicationPaths paths,
        ILibraryManager libraryManager,
        ILibraryMonitor libraryMonitor,
        ILogger<SyncTask> logger)
    {
        _provider = provider;
        _urls = urls;
        _adder = adder;
        _libraryManager = libraryManager;
        _libraryMonitor = libraryMonitor;
        _logger = logger;
        _root = GetRoot(paths);
    }

    /// <inheritdoc />
    public string Name => "Sync debrid library";

    /// <inheritdoc />
    public string Key => "JellyferrySync";

    /// <inheritdoc />
    public string Description => "Adds new files from your debrid account to the Jellyferry folders, and removes the ones that are gone.";

    /// <inheritdoc />
    public string Category => "Jellyferry";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance!;
        if (string.IsNullOrWhiteSpace(plugin.Configuration.RealDebridApiKey))
        {
            _logger.LogInformation("Sync skipped: no Real-Debrid API key is set");
            return;
        }

        var sync = new LibrarySync(
            _provider,
            new LibraryFolder(_root),
            Path.Combine(plugin.DataFolderPath, "torrents.json"),
            _urls.Create,
            _requestInterval,
            _logger,
            _adder.GetPicks());
        var result = await sync.RunAsync(progress, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Sync finished: {Written} files written, {Removed} removed, {Total} in the library, {Unmatched} not recognised, {Unread} torrents unread",
            result.Written,
            result.Removed,
            result.Total,
            result.Unmatched.Count,
            result.UnreadTorrents);
        if (result.Unmatched.Count > 0)
        {
            _logger.LogInformation("Not recognised, first {Count}: {Names}", LoggedNames, result.Unmatched.Take(LoggedNames));
        }

        Refresh(result.ChangedFolders);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
    [
        new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger },
        new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(1).Ticks }
    ];

    /// <summary>
    /// Gets the folder that sync manages.
    /// </summary>
    /// <param name="paths">Jellyfin's folders.</param>
    /// <returns>The full path.</returns>
    // Not in DataPath: Jellyfin 12.4 stores paths in there in another form, then fails to find
    // the other versions of a title and removes them.
    internal static string GetRoot(IApplicationPaths paths) => Path.Combine(paths.ProgramDataPath, "jellyferry");

    private void Refresh(IReadOnlyList<string> changedFolders)
    {
        // Refresh only what changed, instead of scanning every library on the server.
        var libraries = _libraryManager.GetVirtualFolders().SelectMany(f => f.Locations ?? []).ToList();
        var waiting = changedFolders.Where(folder => !libraries.Any(l => IsInside(folder, l))).ToList();
        var ready = changedFolders.Except(waiting).ToList();
        if (ready.Exists(folder => _libraryManager.FindByPath(Path.GetDirectoryName(folder)!, true) is null))
        {
            // Jellyfin has not scanned this library since it was added, or it was empty then.
            _libraryManager.QueueLibraryScan();
        }
        else
        {
            ready.ForEach(_libraryMonitor.ReportFileSystemChanged);
        }

        if (waiting.Count > 0)
        {
            _logger.LogInformation("Some titles are not in any Jellyfin library yet. Add the Movies and Shows folders in {Root} as libraries", _root);
        }
    }

    private static bool IsInside(string path, string folder)
        => path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
}
