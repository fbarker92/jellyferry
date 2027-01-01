using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using MediaBrowser.Controller.Entities;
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
    private const int MaxDirectRefreshes = 10;

    // At most 150 requests a minute, so playback always finds room in the rate limit.
    private static readonly TimeSpan _requestInterval = TimeSpan.FromMilliseconds(400);

    private static readonly TimeSpan _removalDelay = TimeSpan.FromMinutes(15);

    private readonly DebridAccounts _accounts;
    private readonly RelayUrls _urls;
    private readonly ReleaseAdder _adder;
    private readonly TitleSorter _sorter;
    private readonly TitleFixer _fixer;
    private readonly LibraryFolders _folders;
    private readonly ILibraryManager _libraryManager;
    private readonly ILibraryMonitor _libraryMonitor;
    private readonly SyncHistory _history;
    private readonly SubtitleFolder _subtitles;
    private readonly ILogger<SyncTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SyncTask"/> class.
    /// </summary>
    /// <param name="accounts">The debrid accounts.</param>
    /// <param name="urls">Builds the relay URLs.</param>
    /// <param name="adder">Knows the titles that were chosen in the browser.</param>
    /// <param name="sorter">Chooses the library of each title.</param>
    /// <param name="fixer">Corrects wrong matches.</param>
    /// <param name="folders">The library folders.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="libraryMonitor">Jellyfin's file change monitor.</param>
    /// <param name="history">Remembers the result.</param>
    /// <param name="subtitles">Knows the subtitle files next to the videos.</param>
    /// <param name="log">Keeps the messages for the status page.</param>
    /// <param name="logger">The logger.</param>
    public SyncTask(
        DebridAccounts accounts,
        RelayUrls urls,
        ReleaseAdder adder,
        TitleSorter sorter,
        TitleFixer fixer,
        LibraryFolders folders,
        ILibraryManager libraryManager,
        ILibraryMonitor libraryMonitor,
        SyncHistory history,
        SubtitleFolder subtitles,
        LogBuffer log,
        ILogger<SyncTask> logger)
    {
        _accounts = accounts;
        _urls = urls;
        _adder = adder;
        _sorter = sorter;
        _fixer = fixer;
        _folders = folders;
        _libraryManager = libraryManager;
        _libraryMonitor = libraryMonitor;
        _history = history;
        _subtitles = subtitles;
        _logger = log.Wrap(logger);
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
        var active = _accounts.Active;
        if (active.Count == 0)
        {
            _logger.LogInformation("Sync skipped: no debrid account is set up");
            return;
        }

        var sync = new LibrarySync(
            active,
            new LibraryFolder(_folders.Root, _subtitles),
            Path.Combine(plugin.DataFolderPath, "torrents.json"),
            _urls.Create,
            _requestInterval,
            _logger,
            _adder.GetPicks(),
            _sorter,
            _folders.GetActive(),
            _fixer,
            plugin.Configuration.OnlyPicked,
            _removalDelay,
            libraries: _adder.GetLibraries(),
            owners: _folders.Owners);
        var result = await sync.RunAsync(progress, cancellationToken).ConfigureAwait(false);
        _history.Last = result;

        _logger.LogInformation(
            "Sync finished: {Written} files written, {Removed} removed, {Total} in the library, {Hidden} titles hidden, {Unmatched} not recognised, {Unread} torrents unread",
            result.Written,
            result.Removed,
            result.Total,
            result.Hidden,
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

    // A show that is gone does not notice that itself. Its library does.
    private BaseItem? FindChanged(string folder)
        => (Directory.Exists(folder) ? _libraryManager.FindByPath(folder, true) : null) ?? _libraryManager.FindByPath(Path.GetDirectoryName(folder)!, true);

    private void Refresh(IReadOnlyList<string> changedFolders)
    {
        // Refresh only what changed, instead of scanning every library on the server.
        var active = _folders.GetActive();
        var waiting = changedFolders.Where(folder => !active.Contains(Path.GetFileName(Path.GetDirectoryName(folder)!))).ToList();
        var ready = changedFolders.Except(waiting).ToList();
        if (ready.Exists(folder => _libraryManager.FindByPath(Path.GetDirectoryName(folder)!, true) is null))
        {
            // Jellyfin has not scanned this library since it was added, or it was empty then.
            _libraryManager.QueueLibraryScan();
        }
        else if (ready.Count <= MaxDirectRefreshes)
        {
            // Jellyfin's monitor waits a minute first, which is long for somebody who has just added a title.
            foreach (var item in ready.Select(FindChanged).DistinctBy(i => i!.Id))
            {
                item!.ChangedExternally();
            }
        }
        else
        {
            ready.ForEach(_libraryMonitor.ReportFileSystemChanged);
        }

        if (waiting.Count > 0)
        {
            _logger.LogInformation("Some titles are not in any Jellyfin library yet. Add these folders in {Root} to your libraries: {Folders}", _folders.Root, waiting.Select(f => Path.GetFileName(Path.GetDirectoryName(f)!)).Distinct());
        }
    }
}
