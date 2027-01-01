using System;

namespace Jellyferry.Core;

/// <summary>
/// Limits for the relay.
/// </summary>
public sealed record RelayOptions
{
    /// <summary>
    /// The default number of connections.
    /// </summary>
    public const int DefaultMaxConnections = 16;

    /// <summary>
    /// Gets the most connections open to the debrid service at once.
    /// </summary>
    public int MaxConnections { get; init; } = DefaultMaxConnections;

    /// <summary>
    /// Gets how long a request waits for a free connection.
    /// </summary>
    public TimeSpan QueueTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets how long the debrid service may send nothing before the connection counts as broken.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets the wait before the second retry. It doubles for each later one; the first retry is immediate.
    /// </summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Gets how long a file plays from another account before its own one is tried again.
    /// </summary>
    public TimeSpan DetourTime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets how many times in a row a connection may fail without useful progress.
    /// </summary>
    public int MaxAttempts { get; init; } = 4;
}
