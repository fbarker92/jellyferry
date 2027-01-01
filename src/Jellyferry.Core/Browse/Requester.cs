using System;
using System.Collections.Generic;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Who adds a release, and for whom.
/// </summary>
/// <param name="User">The ID of the user who adds it, if known.</param>
/// <param name="Libraries">The users whose own libraries get it. An empty ID stands for the libraries that are not anybody's own.</param>
public sealed record Requester(Guid? User, IReadOnlyList<Guid> Libraries)
{
    /// <summary>
    /// Gets the choice of the libraries that are not anybody's own.
    /// </summary>
    public static IReadOnlyList<Guid> Shared { get; } = [Guid.Empty];
}
