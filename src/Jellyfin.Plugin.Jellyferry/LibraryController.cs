using System.IO;
using System.Linq;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Api;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// The endpoints that show and change which library a title is in.
/// </summary>
[ApiController]
[Route("Jellyferry/Library")]
[Authorize(Policy = Policies.RequiresElevation)]
public class LibraryController : ControllerBase
{
    private readonly LibraryFolders _folders;
    private readonly TitleSorter _sorter;
    private readonly ITaskManager _taskManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryController"/> class.
    /// </summary>
    /// <param name="folders">The library folders.</param>
    /// <param name="sorter">Chooses the library of each title.</param>
    /// <param name="taskManager">Jellyfin's task manager.</param>
    public LibraryController(LibraryFolders folders, TitleSorter sorter, ITaskManager taskManager)
    {
        _folders = folders;
        _sorter = sorter;
        _taskManager = taskManager;
    }

    /// <summary>
    /// Gets the folders and the titles in them.
    /// </summary>
    /// <returns>The library.</returns>
    [HttpGet]
    public ActionResult<LibraryInfo> GetLibrary()
    {
        var active = _folders.GetActive();
        return new LibraryInfo(
            LibraryPlan.TopFolders.Select(f => new LibraryFolderInfo(f, Path.Combine(_folders.Root, f), active.Contains(f))).ToList(),
            _sorter.List());
    }

    /// <summary>
    /// Chooses the library of a title. The next sync moves it.
    /// </summary>
    /// <param name="title">The title, as it was listed.</param>
    /// <param name="library">The library.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Titles")]
    public ActionResult SetLibrary([FromBody] LibraryTitle title, [FromQuery] LibraryChoice library)
    {
        if (_sorter.Find(title) is not { Folder: not null } known)
        {
            return Problem("This title is no longer in the library.", statusCode: StatusCodes.Status404NotFound);
        }

        if (_sorter.Set(known.Title, library))
        {
            _taskManager.QueueScheduledTask<SyncTask>();
        }

        return NoContent();
    }
}
