using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core.Library;

/// <summary>
/// Makes the .strm files match the debrid account.
/// </summary>
/// <remarks>
/// A file is removed only after two complete listings in a row, some time apart, did not contain its torrent. A failed listing,
/// an empty listing or a torrent that could not be read removes nothing.
/// </remarks>
public sealed class LibrarySync
{
    private const int MissedSyncsBeforeRemoval = 2;
    private const int MaxFailuresInARow = 5;
    private const int SaveInterval = 50;

    private readonly IDebridProvider _provider;
    private readonly LibraryFolder _folder;
    private readonly string _statePath;
    private readonly Func<string, string> _createContent;
    private readonly TimeSpan _requestInterval;
    private readonly IReadOnlyDictionary<string, PickedTitle> _picks;
    private readonly TitleSorter? _sorter;
    private readonly IReadOnlySet<string> _activeFolders;
    private readonly TitleFixer? _fixer;
    private readonly bool _onlyPicked;
    private readonly TimeSpan _removalDelay;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibrarySync"/> class.
    /// </summary>
    /// <param name="provider">The debrid provider.</param>
    /// <param name="folder">The managed folder.</param>
    /// <param name="statePath">The file that remembers the torrents.</param>
    /// <param name="createContent">Builds the .strm contents for a file ID.</param>
    /// <param name="requestInterval">The pause between requests, which leaves room for playback in the rate limit.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="picks">What the user chose in the browser, by torrent ID.</param>
    /// <param name="sorter">Chooses the library of each title. Without it, there are only movies and shows.</param>
    /// <param name="activeFolders">The top folders that are in a Jellyfin library.</param>
    /// <param name="fixer">Corrects wrong matches.</param>
    /// <param name="onlyPicked">Whether to leave out titles that nobody chose. This needs the sorter.</param>
    /// <param name="removalDelay">How long a torrent must be missing. Syncs can follow each other within seconds.</param>
    /// <param name="time">The clock.</param>
    public LibrarySync(
        IDebridProvider provider,
        LibraryFolder folder,
        string statePath,
        Func<string, string> createContent,
        TimeSpan requestInterval,
        ILogger logger,
        IReadOnlyDictionary<string, PickedTitle>? picks = null,
        TitleSorter? sorter = null,
        IReadOnlySet<string>? activeFolders = null,
        TitleFixer? fixer = null,
        bool onlyPicked = false,
        TimeSpan removalDelay = default,
        TimeProvider? time = null)
    {
        _provider = provider;
        _folder = folder;
        _statePath = statePath;
        _createContent = createContent;
        _requestInterval = requestInterval;
        _logger = logger;
        _picks = picks ?? new Dictionary<string, PickedTitle>();
        _sorter = sorter;
        _activeFolders = activeFolders ?? new HashSet<string>();
        _fixer = fixer;
        _onlyPicked = onlyPicked;
        _removalDelay = removalDelay;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Runs one sync.
    /// </summary>
    /// <param name="progress">Receives the progress in percent.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What changed.</returns>
    public async Task<SyncResult> RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);
        _folder.CreateTopFolders();
        var onDisk = _folder.Read();
        var records = LoadState();

        // Files whose torrent was forgotten, for example because the state file was lost, get the same protection.
        foreach (var (fileId, _) in onDisk.Values)
        {
            if (FileId.TryParse(fileId, out var torrentId, out _))
            {
                records.TryAdd(torrentId, new TorrentRecord(string.Empty, null, 0));
            }
        }

        var listed = await _provider.ListTorrentsAsync(cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0 && records.Count > 0)
        {
            throw new DebridException("The debrid service returned an empty list, so the library was left as it is.");
        }

        UpdateRecords(records, listed);
        await ReadNewTorrentsAsync(records, progress, cancellationToken).ConfigureAwait(false);
        SaveState(records);
        var files = MatchFiles(records);
        var works = _fixer?.Arrange(files, onDisk.Keys) ?? LibraryPlan.Group(files.Where(f => f.Match is not null).Select(f => (f.File, f.Match!)), onDisk.Keys);
        var picked = works.Where(w => w.Files.Any(f => FileId.TryParse(f.File.Id, out var id, out _) && _picks.ContainsKey(id))).Select(w => w.Title).ToHashSet();
        if (_sorter is not null)
        {
            await _sorter.PrepareAsync(works.Where(w => _sorter.IsShown(w.Title, picked.Contains(w.Title), _onlyPicked)).ToList(), _activeFolders, cancellationToken).ConfigureAwait(false);
        }

        // Read once, so a choice that is made meanwhile cannot split a title.
        var folders = works.ToDictionary(w => w.Title, w => _sorter?.ChooseFolder(w.Title, _activeFolders) ?? TitleSorter.GetFolder(w.Title.IsShow, false));
        var hidden = folders.Keys.Where(t => _sorter?.IsShown(t, picked.Contains(t), _onlyPicked) == false).ToHashSet();
        var recognised = works.SelectMany(w => w.Files).Select(f => f.File.Id).ToHashSet(StringComparer.Ordinal);
        var result = Apply(
            records,
            onDisk,
            works.Where(w => !hidden.Contains(w.Title)).ToList(),
            folders,
            files.Where(f => !recognised.Contains(f.File.Id)).Select(f => f.File.Path).ToList()) with { Hidden = hidden.Count };
        _sorter?.SetLibrary(folders, hidden, picked);
        return result;
    }

    private void UpdateRecords(Dictionary<string, TorrentRecord> records, IReadOnlyList<DebridTorrent> listed)
    {
        var current = listed.DistinctBy(t => t.Id).ToDictionary(t => t.Id, StringComparer.Ordinal);
        var now = _time.GetUtcNow();
        foreach (var (id, record) in records.ToList())
        {
            if (!current.ContainsKey(id))
            {
                records[id] = record with { MissedSyncs = record.MissedSyncs + 1, MissedSince = record.MissedSince ?? now };
                if (records[id].MissedSyncs >= MissedSyncsBeforeRemoval && now - records[id].MissedSince >= _removalDelay)
                {
                    records.Remove(id);
                }
            }
        }

        foreach (var (id, torrent) in current)
        {
            records[id] = new TorrentRecord(torrent.Name, records.GetValueOrDefault(id)?.Files, 0);
        }
    }

    private async Task ReadNewTorrentsAsync(Dictionary<string, TorrentRecord> records, IProgress<double> progress, CancellationToken cancellationToken)
    {
        // A finished torrent never changes, so its files are read only once.
        var unread = records.Where(r => r.Value is { Files: null, MissedSyncs: 0 }).Select(r => r.Key).ToList();
        var failures = 0;
        for (var i = 0; i < unread.Count && failures < MaxFailuresInARow; i++)
        {
            if (i > 0)
            {
                await Task.Delay(_requestInterval, cancellationToken).ConfigureAwait(false);
            }

            var id = unread[i];
            try
            {
                records[id] = records[id] with { Files = await _provider.ListFilesAsync(id, cancellationToken).ConfigureAwait(false) };
                failures = 0;
            }
            catch (DebridException ex) when (ex.IsUnplayable)
            {
                records[id] = records[id] with { Files = [] };
                failures = 0;
            }
            catch (DebridException ex)
            {
                failures++;
                _logger.LogWarning("Could not read torrent {TorrentId}, will try again at the next sync: {Reason}", id, ex.Message);
            }

            if (i % SaveInterval == SaveInterval - 1)
            {
                SaveState(records);
            }

            progress.Report(100.0 * (i + 1) / unread.Count);
        }

        if (failures == MaxFailuresInARow)
        {
            _logger.LogWarning("Stopped reading torrents after {Count} failures in a row", failures);
        }
    }

    private List<ArrangedFile> MatchFiles(Dictionary<string, TorrentRecord> records)
        => records
            .Where(r => r.Value.Files is not null)
            .OrderBy(r => r.Key, StringComparer.Ordinal)
            .SelectMany(r =>
            {
                var pick = _picks.GetValueOrDefault(r.Key);
                return PickedTitle.Apply(pick, r.Value.Name, ReleaseMatcher.Match(r.Value.Name, r.Value.Files!))
                    .Select(f => new ArrangedFile(f.File, r.Value.Name, f.Match, pick is not null && f.Match?.Title == pick.Title && f.Match.IsEpisode == pick.IsShow));
            })
            .ToList();

    private SyncResult Apply(
        Dictionary<string, TorrentRecord> records,
        IReadOnlyDictionary<string, (string FileId, string Content)> onDisk,
        IReadOnlyList<LibraryWork> works,
        Dictionary<LibraryTitle, string> folders,
        List<string> unmatched)
    {
        // Keep the files of torrents that exist but could not be read.
        var kept = onDisk
            .Where(p => FileId.TryParse(p.Value.FileId, out var id, out _) && records.TryGetValue(id, out var record) && record.Files is null)
            .Select(p => p.Key)
            .ToHashSet(StringComparer.Ordinal);
        var plan = LibraryPlan.Create(works, title => folders[title], onDisk.ToDictionary(p => p.Key, p => p.Value.FileId, StringComparer.Ordinal), kept);

        var changed = new SortedSet<string>(StringComparer.Ordinal);
        var removed = 0;
        var old = onDisk.Keys.Where(p => !plan.ContainsKey(p) && !kept.Contains(p)).ToList();

        // On Windows and macOS a name that differs only in capitals is the same file, so the old one has to go first.
        var newNames = plan.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        old.Where(newNames.Contains).ToList().ForEach(Remove);

        var written = 0;
        foreach (var (path, fileId) in plan)
        {
            var content = _createContent(fileId);
            if (!onDisk.TryGetValue(path, out var current) || current.Content != content)
            {
                _folder.Write(path, content);
                changed.Add(LibraryPlan.GetTitleFolder(path));
                written++;
            }
        }

        old.Where(p => !newNames.Contains(p)).ToList().ForEach(Remove);

        return new SyncResult(
            written,
            removed,
            plan.Count + kept.Count,
            records.Values.Count(r => r is { Files: null, MissedSyncs: 0 }),
            unmatched,
            changed.Select(_folder.GetFullPath).ToList(),
            0);

        void Remove(string path)
        {
            _folder.Delete(path);
            changed.Add(LibraryPlan.GetTitleFolder(path));
            removed++;
        }
    }

    private Dictionary<string, TorrentRecord> LoadState()
    {
        try
        {
            using var stream = File.OpenRead(_statePath);
            var saved = JsonSerializer.Deserialize<Dictionary<string, TorrentRecord>>(stream);
            return new Dictionary<string, TorrentRecord>(saved ?? [], StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new Dictionary<string, TorrentRecord>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            _logger.LogWarning("The saved torrent list is damaged, so every torrent will be read again");
            return new Dictionary<string, TorrentRecord>(StringComparer.Ordinal);
        }
    }

    private void SaveState(Dictionary<string, TorrentRecord> records)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        File.WriteAllBytes(_statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(records));
        File.Move(_statePath + ".tmp", _statePath, true);
    }
}
