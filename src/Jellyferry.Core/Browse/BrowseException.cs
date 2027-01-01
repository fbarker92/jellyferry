using System;

namespace Jellyferry.Core.Browse;

/// <summary>
/// The catalogue or a release source failed. Messages never contain keys or links, and name a source only if <see cref="NamesSource"/> says so.
/// </summary>
public class BrowseException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseException"/> class.
    /// </summary>
    public BrowseException()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    public BrowseException(string message)
        : base(message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseException"/> class.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public BrowseException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// Gets a value indicating whether the message names a source, which only administrators may see.
    /// </summary>
    public bool NamesSource { get; init; }
}
