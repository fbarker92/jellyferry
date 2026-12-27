using System;

namespace Jellyferry.Core;

/// <summary>
/// Connection settings for Real-Debrid.
/// </summary>
/// <param name="ApiKey">The user's API key.</param>
/// <param name="BaseUrl">The API base URL, ending in a slash.</param>
/// <param name="AllowInsecureLinks">Whether plain HTTP links are accepted. Only for the fake test server.</param>
public sealed record RealDebridOptions(string ApiKey, Uri BaseUrl, bool AllowInsecureLinks)
{
    /// <summary>
    /// Gets the public API address.
    /// </summary>
    public static Uri DefaultBaseUrl { get; } = new("https://api.real-debrid.com/rest/1.0/");
}
