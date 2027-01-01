using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The endpoints behind the status page.
/// </summary>
[ApiController]
[Route("Jellyferry/Status")]
[Authorize(Policy = Policies.RequiresElevation)]
public class StatusController : ControllerBase
{
    private readonly DebridAccounts _accounts;
    private readonly ReleaseSearch _search;
    private readonly StreamRelay _relay;
    private readonly LibraryFolders _folders;
    private readonly TitleFixer _fixer;
    private readonly SyncHistory _history;
    private readonly LogBuffer _log;
    private readonly ITaskManager _taskManager;
    private readonly ISessionManager _sessions;
    private readonly ILibraryManager _libraryManager;
    private readonly IServerApplicationHost _host;

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusController"/> class.
    /// </summary>
    /// <param name="accounts">The debrid accounts.</param>
    /// <param name="search">Searches the connected sources.</param>
    /// <param name="relay">The relay.</param>
    /// <param name="folders">The library folders.</param>
    /// <param name="fixer">Knows the files of the account.</param>
    /// <param name="history">Knows the last sync.</param>
    /// <param name="log">Jellyferry's messages.</param>
    /// <param name="taskManager">Jellyfin's task manager.</param>
    /// <param name="sessions">Knows who plays what.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="host">The server.</param>
    public StatusController(
        DebridAccounts accounts,
        ReleaseSearch search,
        StreamRelay relay,
        LibraryFolders folders,
        TitleFixer fixer,
        SyncHistory history,
        LogBuffer log,
        ITaskManager taskManager,
        ISessionManager sessions,
        ILibraryManager libraryManager,
        IServerApplicationHost host)
    {
        _accounts = accounts;
        _search = search;
        _relay = relay;
        _folders = folders;
        _fixer = fixer;
        _history = history;
        _log = log;
        _taskManager = taskManager;
        _sessions = sessions;
        _libraryManager = libraryManager;
        _host = host;
    }

    /// <summary>
    /// Gets the state of the plugin.
    /// </summary>
    /// <returns>The state.</returns>
    [HttpGet]
    public ActionResult<StatusInfo> GetStatus()
    {
        var plugin = Plugin.Instance!;
        return new StatusInfo(
            plugin.Version.ToString(3),
            _host.ApplicationVersionString,
            _accounts.Active.Select(a => a.Service.Key).ToList(),
            DebridService.All.Select(d => new ServiceInfo(d.Key, d.Name)).ToList(),
            plugin.Configuration.ReleaseSources.Count(s => !string.IsNullOrWhiteSpace(s)),
            _folders.List(),
            GetSync(),
            GetStreams(),
            _relay.OpenConnections,
            _relay.MaxConnections);
    }

    /// <summary>
    /// Asks every debrid service about its account.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The accounts, in the order of the settings.</returns>
    [HttpPost("Accounts")]
    public async Task<ActionResult<IReadOnlyList<AccountInfo>>> CheckAccounts(CancellationToken cancellationToken)
        => Ok(await Task.WhenAll(_accounts.Active.Select(a => CheckAsync(a, cancellationToken))).ConfigureAwait(false));

    /// <summary>
    /// Tests every release source with a search.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome for each source.</returns>
    [HttpPost("Sources")]
    public async Task<ActionResult<IReadOnlyList<SourceCheck>>> CheckSources(CancellationToken cancellationToken)
        => Ok(await _search.CheckAsync(cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Starts a sync.
    /// </summary>
    /// <returns>Nothing.</returns>
    [HttpPost("Sync")]
    public ActionResult Sync()
    {
        _taskManager.QueueScheduledTask<SyncTask>();
        return NoContent();
    }

    /// <summary>
    /// Gets Jellyferry's messages since Jellyfin started, without keys, addresses and links.
    /// </summary>
    /// <returns>The messages, newest first.</returns>
    [HttpGet("Log")]
    public ActionResult<IReadOnlyList<LogLine>> GetLog() => Ok(_log.List());

    private SyncInfo GetSync()
    {
        var task = _taskManager.ScheduledTasks.FirstOrDefault(t => t.ScheduledTask is SyncTask);
        var end = task?.LastExecutionResult;
        var last = _history.Last;
        return new SyncInfo(
            task is not null && task.State != TaskState.Idle,
            task?.CurrentProgress,
            end is null ? null : new DateTimeOffset(DateTime.SpecifyKind(end.EndTimeUtc, DateTimeKind.Utc)),
            end is not null && end.Status != TaskCompletionStatus.Completed,
            end?.ErrorMessage is { } problem ? _log.Redact(problem) : null,
            last?.Total,
            last?.Written ?? 0,
            last?.Removed ?? 0,
            last?.Hidden ?? 0,
            last?.Unmatched.Count ?? 0,
            last?.UnreadTorrents ?? 0,
            last?.Problems.Select(_log.Redact).ToList() ?? []);
    }

    private static async Task<AccountInfo> CheckAsync(IDebridAccount account, CancellationToken cancellationToken)
    {
        var (key, name, _) = account.Service;
        try
        {
            var found = await account.CheckAccountAsync(cancellationToken).ConfigureAwait(false);
            return new AccountInfo(key, name, found.IsPremium, found.ExpiresAt, null);
        }
        catch (DebridException ex)
        {
            return new AccountInfo(key, name, false, null, ex.Message);
        }
    }

    private List<StreamInfo> GetStreams()
    {
        var watched = _sessions.Sessions.Where(s => s.NowPlayingItem is not null)
            .Select(s => (Session: s, FileId: FindFile(s)))
            .Where(s => s.FileId is not null)
            .ToLookup(s => s.FileId!, s => s.Session, StringComparer.Ordinal);
        var activity = _relay.ListActivity().ToDictionary(a => a.FileId, StringComparer.Ordinal);
        return watched.Select(w => w.Key).Concat(activity.Values.Where(a => a.Connections > 0).Select(a => a.FileId)).Distinct(StringComparer.Ordinal)
            .Select(id =>
            {
                var sent = activity.GetValueOrDefault(id);
                return new StreamInfo(
                    id,
                    _fixer.Describe(id) ?? watched[id].FirstOrDefault()?.NowPlayingItem.Name ?? "File " + id,
                    watched[id].Select(Describe).ToList(),
                    sent?.Connections ?? 0,
                    sent?.Bytes ?? 0,
                    sent?.Interruptions ?? 0,
                    (sent?.Service ?? DebridService.Of(id)).Name);
            })
            .ToList();
    }

    private static ViewerInfo Describe(SessionInfo session) => new(
        session.UserName ?? string.Empty,
        string.Join(", ", new[] { session.DeviceName, session.Client }.Where(n => !string.IsNullOrEmpty(n)).Distinct()),
        session.PlayState?.IsPaused == true,
        session.PlayState?.PlayMethod == PlayMethod.Transcode);

    // The version that plays has its own item. Its ID is that of the media source.
    private string? FindFile(SessionInfo session)
        => (Guid.TryParse(session.PlayState?.MediaSourceId, out var id) ? FindFile(id) : null) ?? FindFile(session.NowPlayingItem.Id);

    private string? FindFile(Guid itemId) => _libraryManager.GetItemById(itemId) is Video { IsShortcut: true } video ? RelayController.GetFileId(video.ShortcutPath) : null;
}
