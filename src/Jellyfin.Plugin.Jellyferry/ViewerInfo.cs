namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Somebody who watches a stream.
/// </summary>
/// <param name="User">The user.</param>
/// <param name="Device">The device and app.</param>
/// <param name="IsPaused">Whether it is paused.</param>
/// <param name="IsTranscoded">Whether Jellyfin converts it.</param>
public sealed record ViewerInfo(string User, string Device, bool IsPaused, bool IsTranscoded);
