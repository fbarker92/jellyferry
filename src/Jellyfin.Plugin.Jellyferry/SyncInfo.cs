using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// How the sync is doing.
/// </summary>
/// <param name="IsRunning">Whether it runs or waits to run.</param>
/// <param name="Percent">The progress.</param>
/// <param name="LastEnd">When the last one ended.</param>
/// <param name="IsFailed">Whether the last one failed or was stopped.</param>
/// <param name="Problem">Why it failed.</param>
/// <param name="Files">The files in the library, or null before the first complete sync since the start.</param>
/// <param name="Written">The files that the last complete sync added or changed.</param>
/// <param name="Removed">The files that it removed.</param>
/// <param name="Hidden">The titles that it left out.</param>
/// <param name="Unrecognised">The files whose names say too little.</param>
/// <param name="Unread">The torrents that it could not read.</param>
/// <param name="Problems">The accounts that it could not read.</param>
public sealed record SyncInfo(bool IsRunning, double? Percent, DateTimeOffset? LastEnd, bool IsFailed, string? Problem, int? Files, int Written, int Removed, int Hidden, int Unrecognised, int Unread, IReadOnlyList<string> Problems);
