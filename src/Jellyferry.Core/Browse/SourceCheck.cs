namespace Jellyferry.Core.Browse;

/// <summary>
/// The outcome of a test search at one source.
/// </summary>
/// <param name="Name">The host, or the number of a source with a wrong address.</param>
/// <param name="Releases">How many releases it found.</param>
/// <param name="Problem">What went wrong, if anything.</param>
public sealed record SourceCheck(string Name, int Releases, string? Problem);
