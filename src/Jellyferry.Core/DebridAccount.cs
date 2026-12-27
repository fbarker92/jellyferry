using System;

namespace Jellyferry.Core;

/// <summary>
/// The state of a debrid account.
/// </summary>
/// <param name="IsPremium">Whether the account can generate links.</param>
/// <param name="ExpiresAt">When premium access ends, if known.</param>
public sealed record DebridAccount(bool IsPremium, DateTimeOffset? ExpiresAt);
