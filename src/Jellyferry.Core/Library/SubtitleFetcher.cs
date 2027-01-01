using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core.Library;

/// <summary>
/// Puts the subtitle files of a release next to its video, the first time the video is played.
/// </summary>
/// <param name="links">Creates the links. Nothing else is ever fetched.</param>
/// <param name="client">The HTTP client.</param>
/// <param name="folder">The place for the files.</param>
/// <param name="statePath">The file in which the sync remembers the torrents.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
public sealed class SubtitleFetcher(ILinkResolver links, HttpClient client, SubtitleFolder folder, string statePath, TimeProvider time, ILogger logger)
{
    private const int MaxFiles = 8;
    private const int MaxAtOnce = 4;
    private const int MaxSize = 5_000_000;

    private static readonly TimeSpan _retryInterval = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, Lazy<Task<bool>>> _running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private DateTime _read;
    private Dictionary<string, TorrentRecord> _torrents = [];

    /// <summary>
    /// Fetches the subtitles that are not there yet. A problem never stops the video.
    /// </summary>
    /// <param name="video">The relative path of the .strm file.</param>
    /// <param name="fileId">The file ID of the video.</param>
    /// <param name="languages">The two-letter codes of the languages that matter most, the first one first.</param>
    /// <param name="timeout">How long the viewer may wait.</param>
    /// <returns>Whether there are new files.</returns>
    public async Task<bool> FetchAsync(string video, string fileId, IReadOnlyList<string> languages, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(languages);
        var missing = FindMissing(video, fileId, languages);
        if (missing.Count == 0)
        {
            return false;
        }

        // Apps ask several times as a video starts.
        var run = _running.GetOrAdd(video, _ => new Lazy<Task<bool>>(() => FetchAsync(video, missing, timeout)));
        try
        {
            return await run.Value.ConfigureAwait(false);
        }
        finally
        {
            _running.TryRemove(KeyValuePair.Create(video, run));
        }
    }

    private static int GetRank(SubtitleFile subtitle, IReadOnlyList<string> languages)
    {
        // A name without a language is often the only subtitle there is.
        var place = subtitle.Language is null ? languages.Count : languages.ToList().IndexOf(subtitle.Language);
        return place < 0 ? int.MaxValue : place;
    }

    // A debrid service can send a web page in place of a file that is gone.
    private static bool IsText(byte[] content)
    {
        var isWide = content is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];
        var start = Encoding.Latin1.GetString(content, 0, Math.Min(content.Length, 200)).TrimStart('\u00EF', '\u00BB', '\u00BF', ' ', '\r', '\n', '\t');
        return content.Length > 0 && (isWide || !content.Contains((byte)0))
            && !start.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) && !start.StartsWith("<html", StringComparison.OrdinalIgnoreCase);
    }

    private List<(SubtitleFile Subtitle, string Path)> FindMissing(string video, string fileId, IReadOnlyList<string> languages)
    {
        if (!FileId.TryParse(fileId, out var torrentId, out _) || FindFiles(torrentId) is not { } files)
        {
            return [];
        }

        // Some releases hold dozens of languages, and every file takes the debrid service a request or two.
        var wanted = SubtitleMatcher.Find(files, fileId)
            .OrderBy(s => GetRank(s, languages))
            .ThenBy(s => s.File.Path, StringComparer.Ordinal)
            .Take(MaxFiles)
            .ToList();
        var now = time.GetUtcNow();
        return SubtitleFolder.GetPaths(video, wanted)
            .Where(s => !folder.Exists(s.Path) && !(_failed.TryGetValue(s.Subtitle.File.Id, out var last) && now - last < _retryInterval))
            .ToList();
    }

    private async Task<bool> FetchAsync(string video, List<(SubtitleFile Subtitle, string Path)> missing, TimeSpan timeout)
    {
        using var stop = new CancellationTokenSource(timeout);
        var written = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = MaxAtOnce }, async (item, _) =>
        {
            try
            {
                var content = await DownloadAsync(item.Subtitle.File.Id, stop.Token).ConfigureAwait(false);
                if (folder.Write(video, item.Path, content))
                {
                    Interlocked.Increment(ref written);
                }
            }
            catch (Exception ex) when (ex is DebridException or HttpRequestException or OperationCanceledException or IOException or UnauthorizedAccessException)
            {
                // The message of an HTTP error can hold the link.
                _failed[item.Subtitle.File.Id] = time.GetUtcNow();
                logger.LogWarning("Could not fetch a subtitle of file {FileId}, will try again later: {Reason}", item.Subtitle.File.Id, ex is DebridException ? ex.Message : ex.GetType().Name);
            }
        }).ConfigureAwait(false);
        return written > 0;
    }

    private async Task<byte[]> DownloadAsync(string fileId, CancellationToken cancellationToken)
    {
        var link = await links.ResolveAsync(fileId, cancellationToken).ConfigureAwait(false);
        using var response = await client.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var content = new MemoryStream();
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await content.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                if (content.Length > MaxSize)
                {
                    throw new DebridException("The file is too large for a subtitle.");
                }
            }
        }

        var bytes = content.ToArray();
        return IsText(bytes) ? bytes : throw new DebridException("The file is not a subtitle.");
    }

    private IReadOnlyList<DebridFile>? FindFiles(string torrentId)
    {
        lock (_lock)
        {
            try
            {
                var changed = File.GetLastWriteTimeUtc(statePath);
                if (changed != _read)
                {
                    _torrents = JsonSerializer.Deserialize<Dictionary<string, TorrentRecord>>(File.ReadAllBytes(statePath)) ?? [];
                    _read = changed;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // No sync has finished yet, so nothing is known.
                return null;
            }

            return _torrents.GetValueOrDefault(torrentId)?.Files;
        }
    }
}
