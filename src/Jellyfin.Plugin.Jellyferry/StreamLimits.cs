using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Jellyfin.Plugin.Jellyferry.Configuration;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Limits how many videos a user streams from the debrid services at once.
/// </summary>
/// <param name="configuration">Reads the settings.</param>
/// <param name="listPlaying">Lists the user and the device of everything that plays from a debrid service.</param>
public class StreamLimits(Func<PluginConfiguration> configuration, Func<IEnumerable<(Guid UserId, string DeviceId)>> listPlaying)
{
    // The name Jellyfin gives to this claim.
    private const string DeviceClaim = "Jellyfin-DeviceId";

    /// <summary>
    /// Tells whether the user's other devices already use up the limit. The device that asks does not count, because
    /// it stops what it plays now.
    /// </summary>
    /// <param name="user">The user of the request.</param>
    /// <returns>Whether nothing more may start.</returns>
    public bool IsReached(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (BrowseAccess.GetId(user) is not { } id
            || configuration().StreamRules.FirstOrDefault(r => Guid.TryParse(r.UserId, out var other) && other == id) is not { MaxStreams: > 0 and var limit })
        {
            return false;
        }

        var device = user.FindFirst(DeviceClaim)?.Value;
        return listPlaying().Where(p => p.UserId == id && p.DeviceId != device).Select(p => p.DeviceId).Distinct(StringComparer.Ordinal).Count() >= limit;
    }
}
