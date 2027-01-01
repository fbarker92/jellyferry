using System;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Turns away users who may not browse.
/// </summary>
public class BrowseAccessFilter : IAuthorizationFilter
{
    private readonly BrowseAccess _access;

    /// <summary>
    /// Initializes a new instance of the <see cref="BrowseAccessFilter"/> class.
    /// </summary>
    /// <param name="access">Knows who may browse.</param>
    public BrowseAccessFilter(BrowseAccess access) => _access = access;

    /// <inheritdoc />
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_access.CanBrowse(context.HttpContext.User))
        {
            context.Result = new ObjectResult(new ProblemDetails { Status = StatusCodes.Status403Forbidden, Detail = "You may not add titles. Ask your administrator." })
            {
                StatusCode = StatusCodes.Status403Forbidden
            };
        }
    }
}
