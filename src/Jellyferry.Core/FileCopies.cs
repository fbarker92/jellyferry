using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Jellyferry.Core.Library;

namespace Jellyferry.Core;

/// <summary>
/// Finds the same file in the user's other accounts, from what the last sync saved.
/// </summary>
/// <param name="statePath">The file in which the sync remembers the torrents.</param>
/// <param name="getOrder">Reads which services have a key, the preferred one first.</param>
public sealed class FileCopies(string statePath, Func<IEnumerable<DebridService>> getOrder)
{
    private readonly Lock _lock = new();
    private DateTime _read;
    private ILookup<string, string>? _ids;
    private Dictionary<string, string> _keys = [];

    /// <summary>
    /// Lists the copies of a file in other accounts.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <returns>The IDs of the copies, the preferred one first.</returns>
    public IReadOnlyList<string> Find(string fileId)
    {
        var own = DebridService.Of(fileId);
        var others = getOrder().Where(s => s != own).ToList();
        if (others.Count == 0)
        {
            return [];
        }

        lock (_lock)
        {
            Load();
            return _keys.TryGetValue(fileId, out var key)
                ? others.Select(s => _ids![key].FirstOrDefault(id => DebridService.Of(id) == s)).OfType<string>().ToList()
                : [];
        }
    }

    private void Load()
    {
        try
        {
            var changed = File.GetLastWriteTimeUtc(statePath);
            if (_ids is not null && changed == _read)
            {
                return;
            }

            var records = JsonSerializer.Deserialize<Dictionary<string, TorrentRecord>>(File.ReadAllBytes(statePath)) ?? [];
            var files = records.Values.Where(r => r.Files is not null).OrderBy(r => r.MissedSyncs).SelectMany(r => r.Files!).DistinctBy(f => f.Id).Where(f => f.Size > 0).ToList();
            _keys = files.ToDictionary(f => f.Id, f => f.GetCopyKey(), StringComparer.Ordinal);
            _ids = files.ToLookup(f => f.GetCopyKey(), f => f.Id, StringComparer.OrdinalIgnoreCase);
            _read = changed;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // No sync has finished yet, so nothing is known.
            _keys = [];
            _ids = null;
        }
    }
}
