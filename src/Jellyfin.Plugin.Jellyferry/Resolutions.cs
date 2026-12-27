using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Jellyfin.Plugin.Jellyferry.Configuration;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Knows which resolution to use. A device's own setting wins over the user's, and that wins over the default.
/// </summary>
public class Resolutions
{
    // The names Jellyfin gives to these claims.
    private const string DeviceClaim = "Jellyfin-DeviceId";
    private const string UserClaim = "Jellyfin-UserId";

    private readonly Func<PluginConfiguration> _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="Resolutions"/> class.
    /// </summary>
    /// <param name="configuration">Reads the settings.</param>
    public Resolutions(Func<PluginConfiguration> configuration) => _configuration = configuration;

    /// <summary>
    /// Gets the resolution for whoever sent a request.
    /// </summary>
    /// <param name="user">The user and device of the request.</param>
    /// <returns>The resolution in lines.</returns>
    public int Get(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var configuration = _configuration();
        return Find(configuration, true, user.FindFirst(DeviceClaim)?.Value)
            ?? Find(configuration, false, user.FindFirst(UserClaim)?.Value)
            ?? configuration.DefaultResolution;
    }

    /// <summary>
    /// Gets every resolution that somebody uses, so each can be added.
    /// </summary>
    /// <returns>The resolutions, the default first.</returns>
    public IReadOnlyList<int> GetAll()
    {
        var configuration = _configuration();
        return configuration.ResolutionRules.Select(r => r.Resolution).Where(r => r > 0).OrderDescending().Prepend(configuration.DefaultResolution).Distinct().ToList();
    }

    // User IDs are written with and without dashes.
    private static int? Find(PluginConfiguration configuration, bool isDevice, string? id)
        => string.IsNullOrEmpty(id) ? null : configuration.ResolutionRules
            .FirstOrDefault(r => r.IsDevice == isDevice && r.Resolution > 0 && (r.Id == id || (Guid.TryParse(id, out var user) && Guid.TryParse(r.Id, out var other) && user == other)))
            ?.Resolution;
}
