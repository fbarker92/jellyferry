namespace Jellyferry.Core.Library;

/// <summary>
/// A subtitle file that belongs to a video.
/// </summary>
/// <param name="File">The file in the account.</param>
/// <param name="Language">The two-letter language code, or null if the name does not say.</param>
/// <param name="IsForced">Whether it translates only the foreign parts.</param>
/// <param name="IsForDeaf">Whether it also describes sounds.</param>
public sealed record SubtitleFile(DebridFile File, string? Language, bool IsForced, bool IsForDeaf);
