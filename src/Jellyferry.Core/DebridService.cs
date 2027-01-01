using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyferry.Core;

/// <summary>
/// A debrid service that Jellyferry knows.
/// </summary>
/// <param name="Key">The short name in IDs. It must never change, because IDs are saved.</param>
/// <param name="Name">The name for people.</param>
/// <param name="BaseUrl">The API address, ending in a slash.</param>
public sealed record DebridService(string Key, string Name, Uri BaseUrl)
{
    /// <summary>Gets Real-Debrid.</summary>
    public static DebridService RealDebrid { get; } = new("rd", "Real-Debrid", new Uri("https://api.real-debrid.com/rest/1.0/"));

    /// <summary>Gets TorBox.</summary>
    public static DebridService TorBox { get; } = new("tb", "TorBox", new Uri("https://api.torbox.app/v1/api/"));

    /// <summary>Gets AllDebrid.</summary>
    public static DebridService AllDebrid { get; } = new("ad", "AllDebrid", new Uri("https://api.alldebrid.com/"));

    /// <summary>Gets Premiumize.</summary>
    public static DebridService Premiumize { get; } = new("pm", "Premiumize", new Uri("https://www.premiumize.me/api/"));

    /// <summary>Gets all services.</summary>
    public static IReadOnlyList<DebridService> All { get; } = [RealDebrid, TorBox, AllDebrid, Premiumize];

    /// <summary>
    /// Finds the service that a torrent or file belongs to.
    /// </summary>
    /// <param name="id">The torrent or file ID.</param>
    /// <returns>The service. Torrents of Real-Debrid have no prefix.</returns>
    public static DebridService Of(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return All.FirstOrDefault(s => id.StartsWith(s.Key + "-", StringComparison.Ordinal)) ?? RealDebrid;
    }
}
