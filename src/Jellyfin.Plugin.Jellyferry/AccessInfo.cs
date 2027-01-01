using System;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// What the user of a request may do.
/// </summary>
/// <param name="IsAdministrator">Whether the user may also change the library and the settings.</param>
/// <param name="CanBrowse">Whether the user may browse and add titles.</param>
/// <param name="CanChangeSource">Whether menus offer "Change source".</param>
/// <param name="DailyLimit">How many titles the user may add in 24 hours, or null for no limit.</param>
/// <param name="Left">How many of them are left, or null for no limit.</param>
/// <param name="Next">When the next one is possible, if none is left.</param>
public sealed record AccessInfo(bool IsAdministrator, bool CanBrowse, bool CanChangeSource, int? DailyLimit, int? Left, DateTimeOffset? Next);
