using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Serves the script that adds to the menus of Jellyfin's web client, and the page it opens.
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
        return GetResource("menu.js", "text/javascript");
    }

    /// <summary>
    /// Gets the browse page, for users who cannot open the dashboard. It holds nothing private.
    /// </summary>
    /// <returns>The page.</returns>
    [HttpGet("browse.html")]
    public ActionResult GetBrowsePage() => GetResource("browsePage.html", "text/html");

    private FileStreamResult GetResource(string name, string type)
    {
        Response.Headers.CacheControl = "no-cache";
        return File(typeof(Plugin).Assembly.GetManifestResourceStream(typeof(Plugin).Namespace + ".Configuration." + name)!, type);
    }
}
