namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// A debrid service that can be set up.
/// </summary>
/// <param name="Key">The short name.</param>
/// <param name="Name">The name for people.</param>
public sealed record ServiceInfo(string Key, string Name);
