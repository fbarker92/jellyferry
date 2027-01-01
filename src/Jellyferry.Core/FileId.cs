using System;
using System.Globalization;
using System.Linq;

namespace Jellyferry.Core;

/// <summary>
/// The stable ID of a file: <c>{service}-{torrent}-{file}</c>. A torrent ID is the same without the file,
/// but those of Real-Debrid have no prefix, because they are older than the other services.
/// </summary>
public static class FileId
{
    /// <summary>
    /// Builds a torrent ID.
    /// </summary>
    /// <param name="service">The service.</param>
    /// <param name="id">The service's own ID for it.</param>
    /// <returns>The torrent ID.</returns>
    public static string CreateTorrent(DebridService service, string id)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service == DebridService.RealDebrid ? id : service.Key + "-" + Escape(id);
    }

    /// <summary>
    /// Gets the service's own ID of a torrent.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <returns>The service's ID.</returns>
    public static string GetOwnId(string torrentId)
    {
        ArgumentNullException.ThrowIfNull(torrentId);
        var service = DebridService.Of(torrentId);
        return service == DebridService.RealDebrid ? torrentId : Unescape(torrentId[(service.Key.Length + 1)..]);
    }

    /// <summary>
    /// Builds a file ID.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="file">The file's own ID or number inside the torrent.</param>
    /// <returns>The file ID.</returns>
    public static string Create(string torrentId, string file)
        => (DebridService.Of(torrentId) == DebridService.RealDebrid ? DebridService.RealDebrid.Key + "-" : string.Empty) + torrentId + "-" + Escape(file);

    /// <summary>
    /// Builds a file ID.
    /// </summary>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="fileIndex">The file's number inside the torrent.</param>
    /// <returns>The file ID.</returns>
    public static string Create(string torrentId, long fileIndex) => Create(torrentId, fileIndex.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Splits a file ID.
    /// </summary>
    /// <param name="value">The file ID.</param>
    /// <param name="torrentId">The torrent ID.</param>
    /// <param name="file">The file's own ID or number inside the torrent.</param>
    /// <returns>Whether the ID was valid.</returns>
    public static bool TryParse(string? value, out string torrentId, out string file)
    {
        torrentId = string.Empty;
        file = string.Empty;
        if (value?.Split('-') is not [var key, { Length: > 0 } torrent, { Length: > 0 } last]
            || DebridService.All.FirstOrDefault(s => s.Key == key) is not { } service
            || !(torrent + last).All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            || (service == DebridService.RealDebrid && !int.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            return false;
        }

        torrentId = service == DebridService.RealDebrid ? torrent : key + "-" + torrent;
        file = Unescape(last);
        return true;
    }

    // IDs end up in addresses and between dashes, so everything but letters and digits is written as _ and its code.
    private static string Escape(string id)
        => string.Concat(id.Select(c => char.IsAsciiLetterOrDigit(c) ? c.ToString() : string.Create(CultureInfo.InvariantCulture, $"_{(int)c:x4}")));

    private static string Unescape(string id)
    {
        var parts = id.Split('_');
        return parts[0] + string.Concat(parts.Skip(1).Select(p => p.Length >= 4 && ushort.TryParse(p[..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) ? (char)code + p[4..] : p));
    }
}
