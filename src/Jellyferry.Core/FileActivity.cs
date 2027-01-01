using System;

namespace Jellyferry.Core;

/// <summary>
/// What the relay sent of one file lately.
/// </summary>
/// <param name="FileId">The file ID.</param>
/// <param name="Connections">The connections that are open now.</param>
/// <param name="Bytes">The bytes sent, including connections that are closed.</param>
/// <param name="Interruptions">How often the debrid service broke off and the relay continued.</param>
/// <param name="LastUsed">When a connection was last opened or closed.</param>
public sealed record FileActivity(string FileId, int Connections, long Bytes, int Interruptions, DateTimeOffset LastUsed)
{
    /// <summary>
    /// Gets the service that sends the file. This is another one than its own while that fails.
    /// </summary>
    public DebridService Service { get; init; } = DebridService.Of(FileId);
}
