using System;

namespace Jellyferry.Core;

/// <summary>
/// Connection settings for a debrid service.
/// </summary>
/// <param name="ApiKey">The user's API key.</param>
/// <param name="BaseUrl">The API base URL, ending in a slash.</param>
/// <param name="AllowInsecureLinks">Whether plain HTTP links are accepted. Only for the fake test server.</param>
public sealed record DebridOptions(string ApiKey, Uri BaseUrl, bool AllowInsecureLinks);
