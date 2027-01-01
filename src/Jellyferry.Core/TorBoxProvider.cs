using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Jellyferry.Core;

/// <summary>
/// Reads a TorBox account.
/// </summary>
/// <param name="httpClient">The HTTP client for API calls.</param>
/// <param name="options">Reads the current settings.</param>
public sealed class TorBoxProvider(HttpClient httpClient, Func<DebridOptions> options)
    : ApiProvider(DebridService.TorBox, httpClient, options, 240)
{
    private const int PageSize = 1000;

    // A torrent that waits for a free slot has no ID yet, only its hash.
    private const string QueuedPrefix = "q";

    /// <inheritdoc />
    public override async Task<DebridAccount> CheckAccountAsync(CancellationToken cancellationToken)
    {
        var user = Get(await SendAsync(HttpMethod.Get, "user/me", null, cancellationToken).ConfigureAwait(false), "data");
        return new DebridAccount(GetNumber(user, "plan") > 0, DateTimeOffset.TryParse(GetText(user, "premium_expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) ? end : null);
    }

    /// <inheritdoc />
    public override async Task<IReadOnlyList<DebridTorrent>> ListTorrentsAsync(CancellationToken cancellationToken)
        => (await ListAllAsync(cancellationToken).ConfigureAwait(false)).Where(IsReady).Select(t =>
        {
            var id = ReadId(t);
            return new DebridTorrent(id, GetText(t, "name") ?? string.Empty, (long)(GetNumber(t, "size") ?? 0), Get(t, "files") is null ? null : ReadFiles(id, t));
        }).ToList();

    /// <inheritdoc />
    public override async Task<IReadOnlyList<DebridFile>> ListFilesAsync(string torrentId, CancellationToken cancellationToken)
    {
        var torrent = await GetAsync(torrentId, cancellationToken).ConfigureAwait(false);
        return IsReady(torrent) ? ReadFiles(torrentId, torrent) : throw NotReady();
    }

    /// <inheritdoc />
    public override async Task<Uri> ResolveAsync(string fileId, CancellationToken cancellationToken)
    {
        if (!FileId.TryParse(fileId, out var torrentId, out var file))
        {
            throw new DebridException("The file ID is not valid.");
        }

        // TorBox wants the key in the address here, so this address must never be logged.
        var path = $"torrents/requestdl?token={Uri.EscapeDataString(ApiKey)}&torrent_id={Uri.EscapeDataString(FileId.GetOwnId(torrentId))}&file_id={Uri.EscapeDataString(file)}";
        return ReadLink(GetText(await SendAsync(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false), "data"));
    }

    /// <inheritdoc />
    public override async Task<string?> FindAsync(string infoHash, CancellationToken cancellationToken)
        => (await ListAllAsync(cancellationToken).ConfigureAwait(false)).Where(t => HasHash(t, infoHash) && !IsFailed(t)).Select(ReadId).FirstOrDefault()
            ?? ((await ListQueuedAsync(cancellationToken).ConfigureAwait(false)).Any(t => HasHash(t, infoHash)) ? CreateQueuedId(infoHash) : null);

    /// <inheritdoc />
    public override Task<string> AddMagnetAsync(string magnet, CancellationToken cancellationToken)
        => AddAsync(new StringContent(magnet), "magnet", null, cancellationToken);

    /// <inheritdoc />
    public override Task<string> AddFileAsync(byte[] torrent, CancellationToken cancellationToken)
        => AddAsync(new ByteArrayContent(torrent), "file", "release.torrent", cancellationToken);

    /// <inheritdoc />
    public override async Task<TorrentProgress> GetProgressAsync(string torrentId, CancellationToken cancellationToken)
    {
        string? libraryId = null;
        JsonElement torrent;
        if (GetQueuedHash(torrentId) is { } hash)
        {
            var found = (await ListAllAsync(cancellationToken).ConfigureAwait(false)).Where(t => HasHash(t, hash)).Cast<JsonElement?>().FirstOrDefault();
            if (found is null)
            {
                return (await ListQueuedAsync(cancellationToken).ConfigureAwait(false)).Any(t => HasHash(t, hash)) ? new TorrentProgress(TorrentState.Working, 0, []) : throw Missing();
            }

            torrent = found.Value;
            libraryId = ReadId(torrent);
        }
        else
        {
            torrent = await GetAsync(torrentId, cancellationToken).ConfigureAwait(false);
        }

        var state = IsReady(torrent) ? TorrentState.Ready : IsFailed(torrent) ? TorrentState.Failed : TorrentState.Working;
        return new TorrentProgress(state, 100 * (GetNumber(torrent, "progress") ?? 0), ReadFiles(libraryId ?? torrentId, torrent), libraryId);
    }

    /// <inheritdoc />
    public override async Task DeleteAsync(string torrentId, CancellationToken cancellationToken)
    {
        var id = GetNumber(await GetAsync(torrentId, cancellationToken).ConfigureAwait(false), "id");
        await SendAsync(HttpMethod.Post, "torrents/controltorrent", JsonContent.Create(new { torrent_id = (long?)id, operation = "delete", all = false }), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override string? FindError(JsonElement reply) => IsTrue(reply, "success") ? null : GetText(reply, "error") ?? "none";

    /// <inheritdoc />
    protected override DebridException? Explain(string code) => code switch
    {
        "NO_AUTH" or "BAD_TOKEN" or "AUTH_ERROR" => WrongKey(),
        "PLAN_RESTRICTED_FEATURE" => new DebridException("The TorBox plan does not include this. TorBox allows its API on paid plans only."),
        "ACTIVE_LIMIT" => new DebridException("TorBox has too many active downloads. Try again when some have finished."),
        "MONTHLY_LIMIT" or "COOLDOWN_LIMIT" or "DAILY_BANDWIDTH_LIMIT_EXCEEDED" or "DOWNLOAD_LIMIT_REACHED" => new DebridException("The TorBox account has reached a limit of its plan."),
        "RATE_LIMIT_EXCEEDED" => new DebridException("TorBox has received too many requests. Try again in a while."),
        "DOWNLOAD_TOO_LARGE" or "BOZO_TORRENT" or "INVALID_HASH" or "ITEM_NOT_ALLOWED" or "DOWNLOAD_METADATA_ERROR" => new DebridException("TorBox refuses this release. Choose another one.") { IsRefused = true },
        "ITEM_NOT_FOUND" or "NOT_OWNER" or "DOWNLOAD_NOT_CACHED" => Missing(),
        "AUTH_UNAVAILABLE" or "DATABASE_ERROR" or "DOWNLOAD_SERVER_ERROR" or "DOWNLOAD_SERVER_OFFLINE" or "UNKNOWN_ERROR" => new DebridException("TorBox has a problem at the moment.") { IsTransient = true },
        _ => null
    };

    private static bool IsReady(JsonElement torrent) => IsTrue(torrent, "download_finished") && IsTrue(torrent, "download_present");

    private static bool IsFailed(JsonElement torrent)
        => !IsReady(torrent) && GetText(torrent, "download_state") is { } state
            && (state.Contains("fail", StringComparison.OrdinalIgnoreCase) || state.Contains("error", StringComparison.OrdinalIgnoreCase) || state.Contains("missingFiles", StringComparison.OrdinalIgnoreCase));

    private static bool HasHash(JsonElement torrent, string hash) => string.Equals(GetText(torrent, "hash"), hash, StringComparison.OrdinalIgnoreCase);

    private static string CreateQueuedId(string hash) => FileId.CreateTorrent(DebridService.TorBox, QueuedPrefix + hash);

    private static string? GetQueuedHash(string torrentId)
        => FileId.GetOwnId(torrentId) is var id && id.StartsWith(QueuedPrefix, StringComparison.Ordinal) ? id[QueuedPrefix.Length..] : null;

    private static List<DebridFile> ReadFiles(string torrentId, JsonElement torrent)
        => GetList(torrent, "files").Select(f => new DebridFile(
            FileId.Create(torrentId, GetText(f, "id") ?? throw new DebridException("TorBox sent a file without an ID.") { IsTransient = true }),
            "/" + (GetText(f, "name") ?? GetText(f, "short_name") ?? string.Empty).TrimStart('/'),
            (long)(GetNumber(f, "size") ?? 0))).ToList();

    private static string ReadId(JsonElement torrent)
        => FileId.CreateTorrent(DebridService.TorBox, GetText(torrent, "id") ?? throw new DebridException("TorBox sent a torrent without an ID.") { IsTransient = true });

    private async Task<JsonElement> GetAsync(string torrentId, CancellationToken cancellationToken)
        => Get(await SendAsync(HttpMethod.Get, "torrents/myitem?bypass_cache=true&id=" + Uri.EscapeDataString(FileId.GetOwnId(torrentId)), null, cancellationToken).ConfigureAwait(false), "data") ?? throw Missing();

    private Task<List<JsonElement>> ListAllAsync(CancellationToken cancellationToken) => ListPagesAsync("torrents/mylist?", cancellationToken);

    private Task<List<JsonElement>> ListQueuedAsync(CancellationToken cancellationToken) => ListPagesAsync("queued/getqueued?type=torrent&", cancellationToken);

    private async Task<List<JsonElement>> ListPagesAsync(string path, CancellationToken cancellationToken)
    {
        var all = new List<JsonElement>();
        while (true)
        {
            var page = string.Create(CultureInfo.InvariantCulture, $"{path}bypass_cache=true&offset={all.Count}&limit={PageSize}");
            var batch = GetList(await SendAsync(HttpMethod.Get, page, null, cancellationToken).ConfigureAwait(false), "data").ToList();
            all.AddRange(batch);
            if (batch.Count < PageSize)
            {
                return all;
            }
        }
    }

    private async Task<string> AddAsync(HttpContent content, string name, string? fileName, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        if (fileName is null)
        {
            form.Add(content, name);
        }
        else
        {
            form.Add(content, name, fileName);
        }

        // Videos inside a zip file cannot be streamed.
        form.Add(new StringContent("false"), "allow_zip");
        var added = Get(await SendAsync(HttpMethod.Post, "torrents/createtorrent", form, cancellationToken).ConfigureAwait(false), "data");
        return GetText(added, "torrent_id") is { } id ? FileId.CreateTorrent(Service, id)
            : GetText(added, "queued_id") is not null && GetText(added, "hash") is { } hash ? CreateQueuedId(hash)
            : throw new DebridException("TorBox did not confirm the torrent.");
    }
}
