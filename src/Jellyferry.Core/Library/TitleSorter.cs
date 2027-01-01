using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core.Browse;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core.Library;

/// <summary>
/// Decides which library each title goes to. A user's choice always wins over the automatic one.
/// </summary>
public sealed partial class TitleSorter
{
    private const int MaxFailuresInARow = 3;
    private static readonly TimeSpan _checkInterval = TimeSpan.FromDays(7);

    private readonly CinemetaCatalog _catalog;
    private readonly string _statePath;
    private readonly TimeSpan _requestInterval;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private Dictionary<string, SortedTitle>? _titles;

    /// <summary>
    /// Initializes a new instance of the <see cref="TitleSorter"/> class.
    /// </summary>
    /// <param name="catalog">Knows which titles are anime.</param>
    /// <param name="statePath">The file that remembers the titles.</param>
    /// <param name="requestInterval">The pause between two titles that are looked up.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The logger.</param>
    public TitleSorter(CinemetaCatalog catalog, string statePath, TimeSpan requestInterval, TimeProvider time, ILogger logger)
    {
        _catalog = catalog;
        _statePath = statePath;
        _requestInterval = requestInterval;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Gets the folder for anime or for everything else.
    /// </summary>
    /// <param name="isShow">Whether the title is a show.</param>
    /// <param name="isAnime">Whether it goes to the anime folder.</param>
    /// <returns>The folder's name.</returns>
    public static string GetFolder(bool isShow, bool isAnime) => (isShow, isAnime) switch
    {
        (true, true) => LibraryPlan.AnimeFolder,
        (true, false) => LibraryPlan.ShowsFolder,
        (false, true) => LibraryPlan.AnimeMoviesFolder,
        (false, false) => LibraryPlan.MoviesFolder
    };

    /// <summary>
    /// Lists the titles that are in the account, also the hidden ones.
    /// </summary>
    /// <returns>The titles by name.</returns>
    public IReadOnlyList<SortedTitle> List()
    {
        lock (_lock)
        {
            return Load().Values.Where(t => t.Folder is not null).OrderBy(t => t.Title.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }

    /// <summary>
    /// Finds what is known about a title.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>What is known, or null.</returns>
    public SortedTitle? Find(LibraryTitle title)
    {
        ArgumentNullException.ThrowIfNull(title);
        lock (_lock)
        {
            var titles = Load();
            if (titles.TryGetValue(GetKey(title), out var exact))
            {
                return exact;
            }

            // A title can gain or lose its year when a release is added or removed.
            var similar = titles.Values.Where(t => GetKey(t.Title with { Year = null }) == GetKey(title with { Year = null })).ToList();
            return similar.Count == 1 && (title.Year is null || similar[0].Title.Year is null) ? similar[0] : null;
        }
    }

    /// <summary>
    /// Finds the title that a file or folder of the library belongs to.
    /// </summary>
    /// <param name="path">The path in the library folder.</param>
    /// <returns>The title, or null.</returns>
    public LibraryTitle? FindByPath(string path)
    {
        var folder = LibraryPlan.GetTitleFolder(path);
        var (isShow, name) = (LibraryPlan.IsShowPath(folder), folder.Split('/')[^1]);
        return List().FirstOrDefault(t => t.Title.IsShow == isShow && LibraryPlan.ToFolderName(t.Title.Name, t.Title.Year) == name)?.Title;
    }

    /// <summary>
    /// Remembers the user's choice.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="choice">The library, or null to leave it as it is.</param>
    /// <param name="isAnime">Whether the title is anime, or null if the caller does not know.</param>
    /// <param name="isWanted">Whether it should be in the library, or null to leave that as it is.</param>
    /// <returns>Whether anything changed.</returns>
    public bool Set(LibraryTitle title, LibraryChoice? choice, bool? isAnime = null, bool? isWanted = null)
    {
        lock (_lock)
        {
            var old = Find(title) ?? new SortedTitle(title, LibraryChoice.Automatic, null, null, null);
            var changed = old with { Title = title, Choice = choice ?? old.Choice, IsAnime = isAnime ?? old.IsAnime, CheckAgain = isAnime is null ? old.CheckAgain : null, IsWanted = isWanted ?? old.IsWanted };
            if (changed == old && Load().ContainsKey(GetKey(title)))
            {
                return false;
            }

            Load().Remove(GetKey(old.Title));
            Load()[GetKey(title)] = changed;
            Save();
            return changed != old;
        }
    }

    /// <summary>
    /// Looks up the titles that are not known yet.
    /// </summary>
    /// <param name="works">The titles with their files.</param>
    /// <param name="activeFolders">The folders that are in a Jellyfin library.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that ends when every title was looked up.</returns>
    public async Task PrepareAsync(IReadOnlyList<LibraryWork> works, IReadOnlySet<string> activeFolders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(activeFolders);

        // Nobody's titles are looked up unless they use an anime library.
        var unknown = works
            .Where(w => activeFolders.Contains(GetFolder(w.Title.IsShow, true)))
            .Where(w => Find(w.Title) is not { } known || (known.Choice == LibraryChoice.Automatic && (known.IsAnime is null || known.CheckAgain <= _time.GetUtcNow())))
            .ToList();
        var failures = 0;
        for (var i = 0; i < unknown.Count && failures < MaxFailuresInARow; i++)
        {
            if (i > 0)
            {
                await Task.Delay(_requestInterval, cancellationToken).ConfigureAwait(false);
            }

            var title = unknown[i].Title;
            try
            {
                var found = await LookUpAsync(title, cancellationToken).ConfigureAwait(false);
                Remember(title, found ?? unknown[i].Files.Any(f => FansubName().IsMatch(Path.GetFileName(f.File.Path))), found is null);
                failures = 0;
            }
            catch (BrowseException)
            {
                failures++;
            }
        }

        if (failures > 0)
        {
            _logger.LogWarning("Could not look up every title to tell whether it is anime. The rest follows at the next sync");
        }
    }

    /// <summary>
    /// Decides where a title goes.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="activeFolders">The folders that are in a Jellyfin library.</param>
    /// <returns>The folder's name.</returns>
    public string ChooseFolder(LibraryTitle title, IReadOnlySet<string> activeFolders)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(activeFolders);
        var known = Find(title);
        var anime = GetFolder(title.IsShow, true);
        var isAnime = known?.Choice switch
        {
            LibraryChoice.Anime => true,
            LibraryChoice.Standard => false,

            // Without a library for it, the title would vanish from Jellyfin.
            _ => known?.IsAnime == true && activeFolders.Contains(anime)
        };
        return GetFolder(title.IsShow, isAnime);
    }

    /// <summary>
    /// Decides whether a title is in the library.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="isPicked">Whether somebody added it in the browser.</param>
    /// <param name="onlyPicked">Whether everything else is left out.</param>
    /// <returns>Whether it is shown.</returns>
    public bool IsShown(LibraryTitle title, bool isPicked, bool onlyPicked) => Find(title)?.IsWanted ?? (isPicked || !onlyPicked);

    /// <summary>
    /// Remembers which titles are in the account, and which of them in the library.
    /// </summary>
    /// <param name="folders">The folder of each title.</param>
    /// <param name="hidden">The titles that are left out of the library.</param>
    /// <param name="picked">The titles that somebody added in the browser for everyone.</param>
    /// <param name="owners">The users whose own libraries a title is in, by the name of their folders.</param>
    /// <param name="shared">The titles that are in the libraries for everyone, or null for all that are not hidden.</param>
    public void SetLibrary(
        IReadOnlyDictionary<LibraryTitle, string> folders,
        IReadOnlySet<LibraryTitle> hidden,
        IReadOnlySet<LibraryTitle> picked,
        IReadOnlyDictionary<LibraryTitle, IReadOnlyList<string>>? owners = null,
        IReadOnlySet<LibraryTitle>? shared = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(hidden);
        ArgumentNullException.ThrowIfNull(picked);
        lock (_lock)
        {
            var found = folders.Select(f =>
            {
                var known = Find(f.Key) ?? new SortedTitle(f.Key, LibraryChoice.Automatic, null, null, null);

                // Remembered here too, so a picked title stays even if the list of additions is lost.
                return known with { Title = f.Key, Folder = f.Value, IsWanted = known.IsWanted ?? (picked.Contains(f.Key) ? true : null), IsShown = !hidden.Contains(f.Key), Owners = owners?.GetValueOrDefault(f.Key), IsShared = shared?.Contains(f.Key) ?? true };
            }).ToList();
            var updated = Load().Values.Select(t => t with { Folder = null }).ToDictionary(t => GetKey(t.Title), StringComparer.Ordinal);
            foreach (var (title, old) in found.Select(t => (t, Find(t.Title))))
            {
                if (old is not null)
                {
                    updated.Remove(GetKey(old.Title));
                }

                updated[GetKey(title.Title)] = title;
            }

            _titles = updated;
            Save();
        }
    }

    // "[Group] Title - 05 (1080p)" is how fan-subtitled anime is named.
    [GeneratedRegex(@"^\[[^\]]+\].*\S - \d{2,4}(?:v\d)?\s*(?:[\[(.]|$)")]
    private static partial Regex FansubName();

    private static string GetKey(LibraryTitle title) => $"{(title.IsShow ? "show" : "movie")}/{LibraryPlan.Normalize(title.Name)}/{title.Year}";

    private async Task<bool?> LookUpAsync(LibraryTitle title, CancellationToken cancellationToken)
    {
        var name = LibraryPlan.Normalize(title.Name);
        var found = (await _catalog.ListAsync(title.IsShow, title.Name, 0, cancellationToken).ConfigureAwait(false))
            .Where(t => LibraryPlan.Normalize(t.Name) == name)
            .ToList();

        // The year tells an anime from its live-action remake.
        var sameYear = found.Where(t => title.Year is { } year && t.Year?.StartsWith(year.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) == true).ToList();
        var answers = new HashSet<bool>();
        foreach (var item in (sameYear.Count > 0 ? sameYear : found).Take(4))
        {
            answers.Add((await _catalog.GetTitleAsync(title.IsShow, item.Id, cancellationToken).ConfigureAwait(false)).IsAnime == true);
        }

        return answers.Count == 1 ? answers.Single() : null;
    }

    private void Remember(LibraryTitle title, bool isAnime, bool isGuess)
    {
        lock (_lock)
        {
            var old = Find(title);
            if (old is not null)
            {
                Load().Remove(GetKey(old.Title));
            }

            old ??= new SortedTitle(title, LibraryChoice.Automatic, null, null, null);
            Load()[GetKey(title)] = old with { Title = title, IsAnime = isAnime, CheckAgain = isGuess ? _time.GetUtcNow() + _checkInterval : null };
            Save();
        }
    }

    private Dictionary<string, SortedTitle> Load()
    {
        if (_titles is null)
        {
            try
            {
                _titles = File.Exists(_statePath) ? JsonSerializer.Deserialize<Dictionary<string, SortedTitle>>(File.ReadAllBytes(_statePath)) ?? [] : [];
            }
            catch (JsonException)
            {
                _logger.LogWarning("The list of library choices is damaged, so it starts again empty");
                _titles = [];
            }
        }

        return _titles;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        File.WriteAllBytes(_statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_titles));
        File.Move(_statePath + ".tmp", _statePath, true);
    }
}
