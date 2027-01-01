using System;
using System.Linq;
using System.Security.Claims;
using Jellyferry.Core.Browse;
using Jellyfin.Plugin.Jellyferry.Configuration;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Decides who may browse and add titles, and how many.
/// </summary>
public class BrowseAccess
{
    // The names Jellyfin gives to this claim and role.
    private const string UserClaim = "Jellyfin-UserId";
    private const string AdministratorRole = "Administrator";

    private readonly Func<PluginConfiguration> _configuration;
    private readonly AddLimiter _limiter;

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseAccess"/> class.
    /// </summary>
    /// <param name="configuration">Reads the settings.</param>
    /// <param name="limiter">Counts the additions.</param>
    public BrowseAccess(Func<PluginConfiguration> configuration, AddLimiter limiter)
    {
        _configuration = configuration;
        _limiter = limiter;
    }

    /// <summary>
    /// Checks whether somebody is an administrator.
    /// </summary>
    /// <param name="user">The user of the request.</param>
    /// <returns>Whether they are.</returns>
    public static bool IsAdministrator(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.IsInRole(AdministratorRole);
    }

    /// <summary>
    /// Gets the ID of the user.
    /// </summary>
    /// <param name="user">The user of the request.</param>
    /// <returns>The ID, or null for an API key.</returns>
    public static Guid? GetId(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Guid.TryParse(user.FindFirst(UserClaim)?.Value, out var id) && id != Guid.Empty ? id : null;
    }

    /// <summary>
    /// Checks whether somebody may browse and add titles.
    /// </summary>
    /// <param name="user">The user of the request.</param>
    /// <returns>Whether they may.</returns>
    public bool CanBrowse(ClaimsPrincipal user) => IsAdministrator(user) || FindRule(user) is not null;

    /// <summary>
    /// Describes what somebody may do.
    /// </summary>
    /// <param name="user">The user of the request.</param>
    /// <returns>The description.</returns>
    public AccessInfo Describe(ClaimsPrincipal user)
    {
        if (IsAdministrator(user))
        {
            return new AccessInfo(true, true, _configuration().ShowChangeSource, null, null, null);
        }

        if (GetLimit(user) is not var (id, limit))
        {
            return new AccessInfo(false, CanBrowse(user), false, null, null, null);
        }

        var (left, next) = _limiter.GetLeft(id, limit);
        return new AccessInfo(false, true, false, limit, left, next);
    }

    /// <summary>
    /// Takes one addition from what the user has left.
    /// </summary>
    /// <param name="user">The user of the request.</param>
    /// <param name="giveBack">Gives it back, if nothing was added.</param>
    /// <returns>Whether the user may add something.</returns>
    public bool TryTake(ClaimsPrincipal user, out Action giveBack)
    {
        giveBack = () => { };
        if (!CanBrowse(user))
        {
            return false;
        }

        if (IsAdministrator(user) || GetLimit(user) is not var (id, limit))
        {
            return true;
        }

        if (_limiter.TryTake(id, limit) is not { } taken)
        {
            return false;
        }

        giveBack = () => _limiter.GiveBack(id, taken);
        return true;
    }

    /// <summary>
    /// Describes the user of a request for the additions.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <returns>Who adds, and whose libraries get it.</returns>
    public Requester GetRequester(ClaimsPrincipal user)
    {
        var id = GetId(user);
        return new Requester(id, !IsAdministrator(user) && _configuration().ListOwners().Any(o => o.UserId == id) ? [id!.Value] : Requester.Shared);
    }

    private AccessRule? FindRule(ClaimsPrincipal user)
        => GetId(user) is { } id ? _configuration().AccessRules.FirstOrDefault(r => Guid.TryParse(r.UserId, out var other) && other == id) : null;

    private (Guid Id, int Limit)? GetLimit(ClaimsPrincipal user)
        => FindRule(user) is { DailyLimit: > 0 and var limit } && GetId(user) is { } id ? (id, limit) : null;
}
