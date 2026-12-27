using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Serves the script that adds "Change source" to Jellyfin's web client.
/// </summary>
[ApiController]
[Route("Jellyferry/Web")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public class WebController : ControllerBase
{
    /// <summary>
    /// Gets the script. It holds nothing private.
    /// </summary>
    /// <returns>The script.</returns>
    [HttpGet("menu.js")]
    public ActionResult GetScript()
    {
        Response.Headers.CacheControl = "no-cache";
        return File(typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Configuration.menu.js")!, "text/javascript");
    }
}
