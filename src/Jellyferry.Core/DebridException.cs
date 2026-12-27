using System;

namespace Jellyferry.Core;

/// <summary>
/// A debrid provider refused or failed a request. Messages never contain keys or links.
/// </summary>
public class DebridException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DebridException"/> class.
    /// </summary>
    public DebridException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebridException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    public DebridException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DebridException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public DebridException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// Gets a value indicating whether the same request may succeed shortly.
    /// </summary>
    public bool IsTransient { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item does not exist in the account.
    /// </summary>
    public bool IsMissing { get; init; }

    /// <summary>
    /// Gets a value indicating whether the service refuses this one torrent, so another one may work.
    /// </summary>
    public bool IsRefused { get; init; }

    /// <summary>
    /// Gets a value indicating whether the torrent can never be streamed, so asking again is pointless.
    /// </summary>
    public bool IsUnplayable { get; init; }
}
