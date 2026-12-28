using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Jellyferry.Core.Library;

/// <summary>
/// Decides which .strm file each debrid file gets. The same input always gives the same result.
/// </summary>
public static class LibraryPlan
{
    /// <summary>
    /// The folder for movies.
    /// </summary>
    public const string MoviesFolder = "Movies";

    /// <summary>
    /// The folder for shows.
    /// </summary>
    public const string ShowsFolder = "Shows";

    /// <summary>
    /// The folder for anime shows.
    /// </summary>
    public const string AnimeFolder = "Anime";

    /// <summary>
    /// The folder for anime movies.
    /// </summary>
    public const string AnimeMoviesFolder = "Anime Movies";

    /// <summary>
    /// Gets all top folders.
    /// </summary>
    public static IReadOnlyList<string> TopFolders { get; } = [MoviesFolder, ShowsFolder, AnimeFolder, AnimeMoviesFolder];

    /// <summary>
    /// Puts the files of each title together.
    /// </summary>
    /// <param name="files">The matched files.</param>
    /// <param name="existing">The current .strm paths. Names in use are kept where possible.</param>
    /// <param name="preferred">Titles whose spelling a user chose.</param>
    /// <returns>The titles.</returns>
    public static IReadOnlyList<LibraryWork> Group(IEnumerable<(DebridFile File, MediaMatch Match)> files, IEnumerable<string> existing, IReadOnlySet<LibraryTitle>? preferred = null)
    {
        var folders = existing.Select(p => (IsShowPath(p), GetTitleFolder(p).Split('/')[^1])).ToHashSet();
        var works = new List<LibraryWork>();
        foreach (var title in files.GroupBy(f => (f.Match.IsEpisode, Key: Normalize(f.Match.Title))))
        {
            // A name without a year belongs to the only known year, if there is just one.
            var years = title.Select(f => f.Match.Year).OfType<int>().Distinct().ToList();
            foreach (var work in title.GroupBy(f => f.Match.Year ?? (years.Count == 1 ? years[0] : null)))
            {
                works.Add(new LibraryWork(ChooseName(work.Select(f => f.Match), work.Key, folders, preferred), work.ToList()));
            }
        }

        return works;
    }

    /// <summary>
    /// Builds the plan.
    /// </summary>
    /// <param name="works">The titles with their files.</param>
    /// <param name="chooseFolder">Chooses the top folder of a title.</param>
    /// <param name="existing">The current .strm paths and their file IDs. Names in use are kept where possible.</param>
    /// <param name="reserved">Paths that must not be used, because their torrent could not be read.</param>
    /// <returns>The file ID for each relative path.</returns>
    public static IReadOnlyDictionary<string, string> Create(
        IReadOnlyList<LibraryWork> works,
        Func<LibraryTitle, string> chooseFolder,
        IReadOnlyDictionary<string, string> existing,
        IReadOnlySet<string> reserved)
    {
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(chooseFolder);
        ArgumentNullException.ThrowIfNull(existing);
        var used = existing.Values.ToHashSet(StringComparer.Ordinal);
        var plan = new SortedDictionary<string, string>(StringComparer.Ordinal);

        foreach (var work in works)
        {
            var folder = chooseFolder(work.Title) + "/" + ToFolderName(work.Title.Name, work.Title.Year);
            foreach (var part in work.Files.GroupBy(f => (f.Match.Season, f.Match.Episode)))
            {
                AddVersions(plan, folder, part.ToList(), existing, reserved, used);
            }
        }

        return plan;
    }

    /// <summary>
    /// Gets the folder that belongs to one movie or show.
    /// </summary>
    /// <param name="path">A relative .strm path.</param>
    /// <returns>The first two folders of the path.</returns>
    public static string GetTitleFolder(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return string.Join('/', path.Split('/').Take(2));
    }

    /// <summary>
    /// Gets the name of a title's folder.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="year">The year.</param>
    /// <returns>The name.</returns>
    internal static string ToFolderName(string title, int? year)
        => ToFileName(title) + (year is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" ({year})"));

    /// <summary>
    /// Reduces a title to what stays the same when it is spelled differently.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>The letters and digits.</returns>
    internal static string Normalize(string title)
    {
        var decomposed = title.Replace("&", "and", StringComparison.Ordinal).Normalize(NormalizationForm.FormD);
        var key = string.Concat(decomposed.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return key.Length > 0 ? key : title;
    }

    private static void AddVersions(
        SortedDictionary<string, string> plan,
        string folder,
        List<(DebridFile File, MediaMatch Match)> files,
        IReadOnlyDictionary<string, string> existing,
        IReadOnlySet<string> reserved,
        HashSet<string> used)
    {
        // The same file from two torrents is one version, not two.
        var versions = files
            .OrderByDescending(f => used.Contains(f.File.Id))
            .ThenBy(f => f.File.Id, StringComparer.Ordinal)
            .DistinctBy(f => (f.File.Size, Path.GetFileName(f.File.Path)));

        foreach (var group in versions.GroupBy(f => (Stem: GetStem(folder, f.Match), f.Match.Quality)))
        {
            // Only versions with the same description need a number to tell them apart.
            var waiting = new List<string>();
            foreach (var (file, _) in group)
            {
                var current = Candidates(group.Key.Stem, group.Key.Quality, group.First().Match.IsEpisode)
                    .Take(group.Count() + 10)
                    .FirstOrDefault(p => existing.TryGetValue(p, out var id) && id == file.Id);
                if (current is null || !plan.TryAdd(current, file.Id))
                {
                    waiting.Add(file.Id);
                }
            }

            foreach (var id in waiting)
            {
                plan.Add(Candidates(group.Key.Stem, group.Key.Quality, group.First().Match.IsEpisode).First(p => !plan.ContainsKey(p) && !reserved.Contains(p)), id);
            }
        }
    }

    private static IEnumerable<string> Candidates(string stem, string quality, bool isEpisode)
    {
        // These are the forms that Jellyfin groups as versions of one title. It does not group movies with
        // "[1080p BluRay]", and it could read "S01E02 - 10" as a range of episodes.
        var (open, close) = isEpisode ? (" [", "]") : (" - ", string.Empty);
        for (var number = 1; ; number++)
        {
            var suffix = number == 1 ? string.Empty : number.ToString(CultureInfo.InvariantCulture);
            var label = string.Join(' ', new[] { quality, suffix }.Where(s => s.Length > 0));
            yield return stem + (label.Length == 0 ? string.Empty : open + label + close) + ".strm";
        }
    }

    private static string GetStem(string folder, MediaMatch match)
    {
        var name = folder[(folder.IndexOf('/', StringComparison.Ordinal) + 1)..];
        if (!match.IsEpisode)
        {
            return folder + "/" + name;
        }

        var last = match.LastEpisode is { } l ? string.Create(CultureInfo.InvariantCulture, $"-E{l:00}") : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{folder}/Season {match.Season:00}/{name} S{match.Season:00}E{match.Episode:00}{last}");
    }

    private static bool IsShowPath(string path) => path.Split('/')[0] is ShowsFolder or AnimeFolder;

    private static LibraryTitle ChooseName(IEnumerable<MediaMatch> matches, int? year, HashSet<(bool IsShow, string Folder)> existing, IReadOnlySet<LibraryTitle>? preferred)
    {
        // Prefer the spelling that is already in the library, then the most common one.
        return matches
            .GroupBy(m => new LibraryTitle(m.IsEpisode, m.Title, year))
            .OrderByDescending(g => preferred?.Contains(g.Key) == true)
            .ThenByDescending(g => existing.Contains((g.Key.IsShow, ToFolderName(g.Key.Name, year))))
            .ThenByDescending(g => g.Count())
            .ThenBy(g => g.Key.Name, StringComparer.Ordinal)
            .First()
            .Key;
    }

    private static string ToFileName(string title)
    {
        var name = string.Concat(title.Select(c => c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) ? ' ' : c));
        name = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');

        // File systems limit names to 255 bytes, and the episode number and quality still have to fit.
        while (Encoding.UTF8.GetByteCount(name) > 120)
        {
            name = name[..^1];
        }

        return name.Length > 0 ? name.TrimEnd() : "Unknown";
    }
}
