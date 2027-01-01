using System;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The outcome of testing an account.
/// </summary>
/// <param name="Service">The short name of the service.</param>
/// <param name="Name">The name for people.</param>
/// <param name="IsPremium">Whether the account can stream.</param>
/// <param name="ExpiresAt">When that ends, if known.</param>
/// <param name="Problem">What went wrong, if anything.</param>
public sealed record AccountInfo(string Service, string Name, bool IsPremium, DateTimeOffset? ExpiresAt, string? Problem);
