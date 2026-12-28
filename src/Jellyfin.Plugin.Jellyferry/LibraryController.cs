using System;
using System.Collections.Generic;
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
/// The endpoints that show the titles in the account, hide them, move them and correct them.
/// </summary>
[ApiController]
[Route("Jellyferry/Library")]
[Authorize(Policy = Policies.RequiresElevation)]
public class LibraryController : ControllerBase
{
    private const int MaxNameLength = 200;
    private const int MaxNumber = 9999;

    private readonly LibraryFolders _folders;
    private readonly TitleSorter _sorter;
    private readonly TitleFixer _fixer;
    private readonly ITaskManager _taskManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryController"/> class.
    /// </summary>
    /// <param name="folders">The library folders.</param>
    /// <param name="sorter">Chooses the library of each title.</param>
    /// <param name="fixer">Corrects wrong matches.</param>
    /// <param name="taskManager">Jellyfin's task manager.</param>
    public LibraryController(LibraryFolders folders, TitleSorter sorter, TitleFixer fixer, ITaskManager taskManager)
    {
        _folders = folders;
        _sorter = sorter;
        _fixer = fixer;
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
        var corrected = _fixer.ListFixed();
        return new LibraryInfo(
            LibraryPlan.TopFolders.Select(f => new LibraryFolderInfo(f, Path.Combine(_folders.Root, f), active.Contains(f))).ToList(),
            _sorter.List().Select(t => new TitleInfo(t.Title, t.Choice, t.IsAnime, t.Folder!, t.IsShown, corrected.Contains(t.Title))).ToList(),
            _fixer.ListFiles(null),
            Plugin.Instance!.Configuration.OnlyPicked);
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
        return Change(title, known => _sorter.Set(known, library));
    }

    /// <summary>
    /// Shows or hides a title. The next sync adds or removes it.
    /// </summary>
    /// <param name="title">The title, as it was listed.</param>
    /// <param name="show">Whether it should be in the library.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Titles/Visibility")]
    public ActionResult SetVisibility([FromBody] LibraryTitle title, [FromQuery] bool show)
        => Change(title, known => _sorter.Set(known, null, isWanted: show));

    /// <summary>
    /// Lists the files of a title.
    /// </summary>
    /// <param name="title">The title, as it was listed.</param>
    /// <returns>The files.</returns>
    [HttpPost("Titles/Files")]
    public ActionResult<IReadOnlyList<LibraryFile>> GetFiles([FromBody] LibraryTitle title)
        => _sorter.Find(title) is { Folder: not null } known ? Ok(_fixer.ListFiles(known.Title)) : NotListed();

    /// <summary>
    /// Takes back the corrections of a title. The next sync puts its files back.
    /// </summary>
    /// <param name="title">The title, as it was listed.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Titles/Undo")]
    public ActionResult Undo([FromBody] LibraryTitle title) => Change(title, _fixer.Undo);

    /// <summary>
    /// Corrects a wrong match. The next sync moves the files.
    /// </summary>
    /// <param name="request">The files and what they really are.</param>
    /// <returns>Nothing.</returns>
    [HttpPost("Fix")]
    public ActionResult Fix([FromBody] FixRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = request.Target with { Name = request.Target.Name.Trim() };
        if (target.Name.Length is 0 or > MaxNameLength || target.Year is < 1800 or > 2200)
        {
            return Problem("Enter a title of up to 200 characters and a valid year.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (target.IsShow && request.Files.Any(f => f is not { Season: >= 0 and <= MaxNumber, Episode: > 0 and <= MaxNumber }))
        {
            return Problem("Every episode needs a season and an episode number.", statusCode: StatusCodes.Status400BadRequest);
        }

        var known = request.Title is null ? null : _sorter.Find(request.Title);
        var (isFound, isWhole) = request.Title is null || known?.Folder is not null ? _fixer.Fix(known?.Title, target, request.Files) : (false, false);
        if (!isFound)
        {
            return NotListed();
        }

        // Settings of the right title stay. Otherwise it takes over those of the wrong one.
        var existing = _sorter.Find(target);
        _sorter.Set(
            target,
            existing is null && isWhole && known!.Title.IsShow == target.IsShow ? known.Choice : null,
            request.IsAnime,
            existing?.IsWanted ?? (known?.IsShown == false ? known.IsWanted : true));
        _taskManager.QueueScheduledTask<SyncTask>();
        return NoContent();
    }

    private ObjectResult NotListed() => Problem("The list has changed since you opened it. Reload the page and try again.", statusCode: StatusCodes.Status404NotFound);

    private ActionResult Change(LibraryTitle title, Func<LibraryTitle, bool> change)
    {
        if (_sorter.Find(title) is not { Folder: not null } known)
        {
            return NotListed();
        }

        if (change(known.Title))
        {
            _taskManager.QueueScheduledTask<SyncTask>();
        }

        return NoContent();
    }
}
