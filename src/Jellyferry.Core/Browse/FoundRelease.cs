namespace Jellyferry.Core.Browse;

/// <summary>
/// A release as clients see it.
/// </summary>
/// <param name="Id">A random ID that is only useful on this server, for a limited time.</param>
/// <param name="Name">The release name.</param>
/// <param name="Quality">The quality read from the name.</param>
/// <param name="Size">The size in bytes, if known.</param>
/// <param name="Seeders">The number of seeders, if known.</param>
/// <param name="Source">The source's display name.</param>
public sealed record FoundRelease(string Id, string Name, string Quality, long? Size, int? Seeders, string Source)
{
    /// <summary>
    /// Gets the resolution in lines, or 0 if it is not known.
    /// </summary>
    public int Resolution => ReleasePicker.ReadResolution(Quality);
}
