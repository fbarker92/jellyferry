using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Tells the web client what its user may do.
/// </summary>
[ApiController]
[Route("Jellyferry/Access")]
[Authorize]
public class AccessController : ControllerBase
{
    private readonly BrowseAccess _access;

    /// <summary>
    /// Initializes a new instance of the <see cref="AccessController"/> class.
    /// </summary>
    /// <param name="access">Knows who may do what.</param>
    public AccessController(BrowseAccess access) => _access = access;

    /// <summary>
    /// Gets what the user may do.
    /// </summary>
    /// <returns>What the user may do.</returns>
    [HttpGet]
    public ActionResult<AccessInfo> Get() => _access.Describe(User);
}
