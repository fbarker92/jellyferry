using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Jellyferry.Core.Library;

/// <summary>
/// Remembers the user's corrections of wrong matches, and applies them.
/// </summary>
/// <remarks>
/// A corrected title also covers releases that appear later. A corrected file is recognised by its name and size,
/// so the correction also covers copies in other torrents.
/// </remarks>
public sealed class TitleFixer
{
    private readonly string _statePath;
    private readonly ILogger _logger;
    private readonly Lock _lock = new();
    private Fixes? _fixes;
    private IReadOnlyList<ArrangedFile> _files = [];
    private Dictionary<string, LibraryTitle> _titles = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="TitleFixer"/> class.
    /// </summary>
    /// <param name="statePath">The file that remembers the corrections.</param>
    /// <param name="logger">The logger.</param>
    public TitleFixer(string statePath, ILogger logger)
    {
        _statePath = statePath;
        _logger = logger;
    }

    /// <summary>
    /// Puts the files of each title together, after correcting them.
    /// </summary>
    /// <param name="files">The files with the matches read from their names or picked in the browser.</param>
    /// <param name="existing">The current .strm paths. Names in use are kept where possible.</param>
    /// <returns>The titles.</returns>
    public IReadOnlyList<LibraryWork> Arrange(IEnumerable<ArrangedFile> files, IEnumerable<string> existing)
    {
        ArgumentNullException.ThrowIfNull(files);
        var paths = existing.ToList();
        Fixes fixes;
        lock (_lock)
        {
            var saved = Load();
            fixes = new Fixes(saved.Titles.ToList(), new Dictionary<string, PickedTitle>(saved.Files, StringComparer.Ordinal));
        }

        var arranged = files
            .Select(f => fixes.Files.TryGetValue(GetKey(f.File), out var fix) ? f with { Match = Correct(f, fix), IsChosen = true, Origin = null } : f)
            .ToList();

        // Titles are corrected as the user saw them: after names with and without a year were put together.
        var read = LibraryPlan.Group(arranged.Where(f => f is { IsChosen: false, Match: not null }).Select(f => (f.File, f.Match!)), paths);
        var origins = read.SelectMany(w => w.Files.Select(f => (f.File.Id, w.Title))).ToDictionary(f => f.Id, f => f.Title, StringComparer.Ordinal);
        var corrected = new Dictionary<LibraryTitle, TitleFix>();
        foreach (var title in read.Select(w => w.Title))
        {
            if (Find(fixes.Titles, title, read) is { } fix)
            {
                corrected[title] = fix;
            }
        }

        arranged = arranged.Select(f => !origins.TryGetValue(f.File.Id, out var origin) ? f
            : corrected.TryGetValue(origin, out var fix) ? f with { Match = f.Match! with { Title = fix.To.Name, Year = fix.To.Year }, Origin = origin, Fix = fix }
            : f with { Origin = origin }).ToList();

        // The spelling that a user chose wins over the one in the names.
        var preferred = corrected.Values.Select(f => f.To).Concat(fixes.Files.Values.Select(f => new LibraryTitle(f.IsShow, f.Title, f.Year))).ToHashSet();
        var works = LibraryPlan.Group(arranged.Where(f => f.Match is not null).Select(f => (f.File, f.Match!)), paths, preferred);
        lock (_lock)
        {
            _files = arranged;
            _titles = works.SelectMany(w => w.Files.Select(f => (f.File.Id, w.Title))).ToDictionary(f => f.Id, f => f.Title, StringComparer.Ordinal);
        }

        return works;
    }

    /// <summary>
    /// Lists the files of a title at the last sync.
    /// </summary>
    /// <param name="title">The title, or null for the files that were not recognised.</param>
    /// <returns>The files by path. Copies are listed once.</returns>
    public IReadOnlyList<LibraryFile> ListFiles(LibraryTitle? title)
    {
        lock (_lock)
        {
            return FindFiles(title)
                .DistinctBy(f => GetKey(f.File))
                .OrderBy(f => f.Match?.Season)
                .ThenBy(f => f.Match?.Episode)
                .ThenBy(f => f.File.Path, StringComparer.OrdinalIgnoreCase)
                .Select(f => new LibraryFile(f.File.Id, f.File.Path, f.TorrentName, f.Match?.Season, f.Match?.Episode))
                .ToList();
        }
    }

    /// <summary>
    /// Names a file.
    /// </summary>
    /// <param name="fileId">The file ID.</param>
    /// <returns>The title with its episode number, or null if it is not known.</returns>
    public string? Describe(string fileId)
    {
        lock (_lock)
        {
            return _titles.TryGetValue(fileId, out var title) && _files.FirstOrDefault(f => f.File.Id == fileId) is { } file
                ? title.Name + (file.Match is { Season: { } season, Episode: { } episode } ? FormattableString.Invariant($" S{season:00}E{episode:00}") : string.Empty)
                : null;
        }
    }

    /// <summary>
    /// Lists the titles that were corrected.
    /// </summary>
    /// <returns>The titles, as they are called now.</returns>
    public IReadOnlySet<LibraryTitle> ListFixed()
    {
        lock (_lock)
        {
            var fixes = Load();
            return _files.Where(f => _titles.ContainsKey(f.File.Id) && (f.Fix is not null || fixes.Files.ContainsKey(GetKey(f.File)))).Select(f => _titles[f.File.Id]).ToHashSet();
        }
    }

    /// <summary>
    /// Corrects files. The next sync moves them.
    /// </summary>
    /// <param name="title">The title they have now, or null if they were not recognised.</param>
    /// <param name="target">What they really are.</param>
    /// <param name="numbers">The files. For a show, each needs a season and an episode.</param>
    /// <returns>Whether the files were found, and whether they were everything the title has.</returns>
    public (bool IsFound, bool IsWhole) Fix(LibraryTitle? title, LibraryTitle target, IReadOnlyList<FileNumber> numbers)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(numbers);
        lock (_lock)
        {
            var files = FindFiles(title).ToLookup(f => GetKey(f.File), StringComparer.Ordinal);
            var byId = files.SelectMany(g => g).ToDictionary(f => f.File.Id, StringComparer.Ordinal);
            if (numbers.Count == 0 || numbers.Any(n => !byId.ContainsKey(n.Id)))
            {
                return (false, false);
            }

            var selected = numbers.GroupBy(n => GetKey(byId[n.Id].File), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var isWhole = title is not null && selected.Count == files.Count;
            var isRenamed = isWhole && title!.IsShow == target.IsShow;
            var fixes = Load();
            if (isRenamed)
            {
                foreach (var (origin, fix) in files.SelectMany(g => g).Where(f => f.Origin is not null).Select(f => (f.Origin!, f.Fix)).Distinct())
                {
                    Forget(fixes, origin, fix);
                    if (origin != target)
                    {
                        fixes.Titles.Add(new TitleFix(origin, target));
                    }
                }
            }

            foreach (var (key, number) in selected)
            {
                var isMoved = target.IsShow && files[key].Any(f => (f.Match?.Season, f.Match?.Episode) != (number.Season, number.Episode));
                if (isRenamed && !isMoved && files[key].All(f => f.Origin is not null))
                {
                    fixes.Files.Remove(key);
                }
                else
                {
                    fixes.Files[key] = new PickedTitle(target.Name, target.Year, target.IsShow, target.IsShow ? number.Season : null, target.IsShow ? number.Episode : null);
                }
            }

            Save();
            return (true, isWhole);
        }
    }

    /// <summary>
    /// Takes back every correction that led to a title.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <returns>Whether there was one.</returns>
    public bool Undo(LibraryTitle title)
    {
        lock (_lock)
        {
            var fixes = Load();
            var count = 0;
            foreach (var file in FindFiles(title))
            {
                count += fixes.Files.Remove(GetKey(file.File)) ? 1 : 0;
                count += file.Origin is null ? 0 : Forget(fixes, file.Origin, file.Fix);
            }

            if (count > 0)
            {
                Save();
            }

            return count > 0;
        }
    }

    private static MediaMatch Correct(ArrangedFile file, PickedTitle fix)
    {
        // A file with two episodes keeps both, unless the user gave it another number.
        var last = (file.Match?.Season, file.Match?.Episode) == (fix.Season, fix.Episode) ? file.Match?.LastEpisode : null;
        return new MediaMatch(fix.Title, fix.Year, fix.Season, fix.Episode, last, PickedTitle.GetQuality(file.TorrentName, file.Match));
    }

    private static TitleFix? Find(List<TitleFix> fixes, LibraryTitle title, IReadOnlyList<LibraryWork> all)
    {
        if (fixes.Find(f => IsSameTitle(f.From, title)) is { } exact)
        {
            return exact;
        }

        // A title can gain or lose its year when a release is added or removed.
        var similar = fixes.Where(f => IsSameName(f.From, title)).ToList();
        return similar.Count == 1 && (title.Year is null || similar[0].From.Year is null) && all.Count(w => IsSameName(w.Title, title)) == 1 ? similar[0] : null;
    }

    // The correction may have been made for the title with another year.
    private static int Forget(Fixes fixes, LibraryTitle origin, TitleFix? applied)
        => fixes.Titles.RemoveAll(f => IsSameTitle(f.From, origin) || (applied is not null && IsSameTitle(f.From, applied.From)));

    private static bool IsSameTitle(LibraryTitle a, LibraryTitle b) => IsSameName(a, b) && a.Year == b.Year;

    private static bool IsSameName(LibraryTitle a, LibraryTitle b)
        => a.IsShow == b.IsShow && LibraryPlan.Normalize(a.Name) == LibraryPlan.Normalize(b.Name);

    private static string GetKey(DebridFile file) => FormattableString.Invariant($"{file.Size}/{file.Path[(file.Path.LastIndexOf('/') + 1)..]}");

    private IEnumerable<ArrangedFile> FindFiles(LibraryTitle? title)
        => title is null ? _files.Where(f => f.Match is null) : _files.Where(f => _titles.GetValueOrDefault(f.File.Id) == title);

    private Fixes Load()
    {
        if (_fixes is null)
        {
            try
            {
                _fixes = File.Exists(_statePath) ? JsonSerializer.Deserialize<Fixes>(File.ReadAllBytes(_statePath)) : null;
            }
            catch (JsonException)
            {
                _logger.LogWarning("The list of corrected titles is damaged, so it starts again empty");
            }

            _fixes ??= new Fixes([], []);
        }

        return _fixes;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        File.WriteAllBytes(_statePath + ".tmp", JsonSerializer.SerializeToUtf8Bytes(_fixes));
        File.Move(_statePath + ".tmp", _statePath, true);
    }

    private sealed record Fixes(List<TitleFix> Titles, Dictionary<string, PickedTitle> Files);
}
