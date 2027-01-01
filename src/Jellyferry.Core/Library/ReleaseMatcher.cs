using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyferry.Core.Library;

/// <summary>
/// Works out from release names which movie or episode each file of a torrent is.
/// </summary>
public static partial class ReleaseMatcher
{
    private const long MaxSampleSize = 300_000_000;

    private static readonly HashSet<string> _videoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".ts", ".m2ts", ".mov", ".wmv", ".webm", ".mpg", ".mpeg"
    };

    // The first group of a row that matches adds its text to the quality description.
    private static readonly (Regex Pattern, string Text)[][] _qualities =
    [
        [
            (Create("4320p"), "4320p"), (Create("2160p"), "2160p"), (Create("1440p"), "1440p"),
            (Create("1080[pi]"), "1080p"), (Create("720p"), "720p"), (Create("576p"), "576p"), (Create("480p"), "480p"),
            (Create(@"\b8k\b"), "4320p"), (Create(@"\b4k|\buhd\b"), "2160p")
        ],
        [(Create(@"\bai\b|up-?scaled?"), "Upscaled")],
        [
            (Create(@"remux"), "Remux"), (Create(@"blu-?ray|\bb[dr]-?rip\b"), "BluRay"),
            (Create(@"\bweb\b|web-?(dl|rip|mux)|\bdlmux\b"), "WEB"), (Create("hdtv"), "HDTV"), (Create("dvd"), "DVD")
        ],
        [(Create(@"\bdv\b|\bdovi\b|dolby.?vision|hdrdv|10dv"), "DV")],
        [(Create("hdr"), "HDR")],
        [(Create("x265|h\\.?265|hevc"), "x265"), (Create("x264|h\\.?264|\\bavc\\b"), "x264"), (Create(@"\bav1\b"), "AV1")],
        [(Create("extended"), "Extended"), (Create("director'?s.?cut"), "Directors Cut"), (Create("unrated|uncut"), "Unrated")]
    ];

    /// <summary>
    /// Matches the files of one torrent.
    /// </summary>
    /// <param name="torrentName">The torrent's name.</param>
    /// <param name="files">The torrent's files.</param>
    /// <returns>Every video file that is not a sample or an extra, with its match or null.</returns>
    public static IReadOnlyList<(DebridFile File, MediaMatch? Match)> Match(string torrentName, IReadOnlyList<DebridFile> files)
    {
        var videos = files.Where(IsMainVideo).ToList();
        var torrent = RemoveExtension(torrentName);
        var episodes = videos.Select(f => MatchEpisode(torrent, f)).ToList();
        var isShow = episodes.Any(e => e is not null);
        return videos.Select((f, i) => (f, episodes[i] ?? MatchMovie(torrent, f, videos.Count == 1, isShow))).ToList();
    }

    /// <summary>
    /// Reads a release name on its own, without the files.
    /// </summary>
    /// <param name="name">The release name.</param>
    /// <returns>The match, or null. A season pack has no episode, and a pack of several seasons has season -1.</returns>
    public static MediaMatch? MatchName(string name)
    {
        var text = RemoveExtension(name);
        var file = new DebridFile(string.Empty, text.Replace('/', ' ').Replace('\\', ' ') + ".mkv", long.MaxValue);
        if (MatchEpisode(string.Empty, file) is { } episode)
        {
            return episode;
        }

        if (SeasonWords().IsMatch(RemoveLeadingTags(text)))
        {
            var (title, year) = ReadShowTitle(text);
            var isRange = SeasonRange().IsMatch(text);
            return title.Length == 0 ? null : new MediaMatch(title, year, (isRange ? null : FindSeason(text, [string.Empty])) ?? -1, null, null, ReadQuality(text, text));
        }

        return MatchMovie(text, file, true, false);
    }

    [GeneratedRegex(@"(?<![a-z0-9])s(?:easons?|eries)?[ ._]*\d{1,2}[ ._]*(?:-|to|&|,)[ ._]*s?\d{1,2}(?!\d|p)", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonRange();

    [GeneratedRegex(@"(?<![a-z0-9])s(?<s>\d{1,2})[ ._-]*e(?<e>\d{1,3})(?:(?:-?e|-)(?<l>\d{1,3}))?(?![\dp])", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonEpisode();

    [GeneratedRegex(@"(?<![\d.])(?<s>\d{1,2})x(?<e>\d{2,3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex CrossEpisode();

    [GeneratedRegex(@"(?<![a-z0-9])s(?<s>\d{1,2}) - (?<e>\d{2,3})(?:v\d)?(?![\dp])", RegexOptions.IgnoreCase)]
    private static partial Regex AnimeSeasonEpisode();

    [GeneratedRegex(@"[\[ ._-]+cap[ ._]*(?<s>\d{1,2})(?<e>\d{2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex SpanishEpisode();

    [GeneratedRegex(@"\bseason[ ._]*(?<s>\d{1,2})[ ._,-]*(?:episode|ep)[ ._]*(?<e>\d{1,3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex WordedEpisode();

    [GeneratedRegex(@"(?<=\S) - (?<e>\d{2,3})(?:v\d)?(?=\s*(?:[\[(]|$))")]
    private static partial Regex AnimeEpisode();

    [GeneratedRegex(@"^(?:episode|ep|e)?[ ._]*(?<e>\d{1,3})(?=[ ._-]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedFile();

    [GeneratedRegex(@"(?<![a-z0-9])(?:s|(?:season|series)[ ._]*)(?<s>\d{1,2})(?![\d])", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonOnly();

    [GeneratedRegex(@"(?<![a-z0-9])(?:s\d{1,2}(?!\d)|seasons?\b|series[ ._]*\d|complete\b)", RegexOptions.IgnoreCase)]
    private static partial Regex SeasonWords();

    [GeneratedRegex(@"(?<![a-z0-9])(?:4320p|2160p|1440p|1080[pi]|720p|576p|480p|[48]k|uhd|hdr\w*|blu-?ray|b[dr]-?rip|bdremux|remux|web(?:-?(?:dl|rip|mux))?|hdtv|dvd(?:rip)?|x26[45]|h\.?26[45]|hevc|av1|10bit|repack|proper|extended|unrated|remastered|multi|upscaled?)(?![a-z])|(?<![a-z0-9])4k", RegexOptions.IgnoreCase)]
    private static partial Regex QualityStart();

    [GeneratedRegex(@"(?<!\d)(?:19[1-9]\d|20[0-4]\d)(?!\d|p\b|x\d)", RegexOptions.IgnoreCase)]
    private static partial Regex YearNumber();

    [GeneratedRegex(@"^\s*(?:www\.\S+\s+-\s+|\[[^\]]*\](?:\([^)]*\))?[\s._-]*)+", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingTags();

    [GeneratedRegex(@"\s+a\.?k\.?a\.?\s.*$", RegexOptions.IgnoreCase)]
    private static partial Regex OtherTitle();

    [GeneratedRegex(@"[\[({][^\])}]*[\])}]?|[\])}]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?<![a-z])sample(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Sample();

    [GeneratedRegex(@"^(?:extras?|featurettes?|samples?|trailers?|bonus.*|behind the scenes|deleted scenes|interviews?|specials? features?)$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtrasFolder();

    private static Regex Create(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static string[] SplitPath(string path) => path.Split('/', '\\').Where(p => p.Length > 0).ToArray();

    private static string RemoveExtension(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 && _videoExtensions.Contains(name[dot..]) ? name[..dot] : name;
    }

    internal static bool IsMainVideo(DebridFile file)
    {
        var parts = SplitPath(file.Path);
        return parts.Length > 0
            && RemoveExtension(parts[^1]) != parts[^1]
            && !(file.Size < MaxSampleSize && Sample().IsMatch(parts[^1]))
            && !parts[..^1].Any(folder => ExtrasFolder().IsMatch(folder.Trim()));
    }

    private static MediaMatch? MatchEpisode(string torrent, DebridFile file)
    {
        var parts = SplitPath(file.Path);
        var name = RemoveExtension(parts[^1]);
        var match = new[] { SeasonEpisode(), CrossEpisode(), AnimeSeasonEpisode(), WordedEpisode(), SpanishEpisode() }
            .Select(regex => regex.Match(name))
            .FirstOrDefault(m => m.Success);

        int season;
        if (match is not null)
        {
            season = Number(match, "s")!.Value;
        }
        else if (name.StartsWith('[') && AnimeEpisode().Match(name) is { Success: true } anime)
        {
            match = anime;
            season = FindSeason(torrent, parts) ?? 1;
        }
        else if (FindSeason(torrent, parts) is { } folderSeason && NumberedFile().Match(name) is { Success: true } numbered)
        {
            match = numbered;
            season = folderSeason;
        }
        else
        {
            return null;
        }

        // The file name usually starts with the show. If it does not, the folders and the torrent name do.
        var (title, year) = ReadShowTitle(name[..match.Index]);
        if (title.Length == 0)
        {
            foreach (var source in parts[..^1].Reverse().Append(torrent))
            {
                (title, year) = ReadShowTitle(source);
                if (title.Length > 0)
                {
                    break;
                }
            }
        }

        if (title.Length == 0)
        {
            return null;
        }

        var episode = Number(match, "e")!.Value;
        var last = Number(match, "l");
        return new MediaMatch(title, year, season, episode, last > episode ? last : null, ReadQuality(name, torrent));
    }

    private static MediaMatch? MatchMovie(string torrent, DebridFile file, bool isOnlyVideo, bool isShow)
    {
        var name = RemoveExtension(SplitPath(file.Path)[^1]);
        var (title, year) = ReadMovieTitle(name);
        if (year is null && isOnlyVideo && ReadMovieTitle(torrent) is { Year: not null } better)
        {
            (title, year) = better;
        }

        // Without a year, a file next to episodes is most likely an extra, and "Show S01" is an unreadable episode.
        return title.Length == 0 || (year is null && (isShow || SeasonOnly().IsMatch(name)))
            ? null
            : new MediaMatch(title, year, null, null, null, ReadQuality(name, torrent));
    }

    private static int? FindSeason(string torrent, string[] parts)
    {
        foreach (var source in parts[..^1].Reverse().Append(torrent))
        {
            var seasons = SeasonOnly().Matches(source).Select(m => Number(m, "s")!.Value).Distinct().ToList();
            if (seasons.Count == 1)
            {
                return seasons[0];
            }
        }

        return null;
    }

    private static (string Title, int? Year) ReadShowTitle(string text)
    {
        text = RemoveLeadingTags(text);
        var words = SeasonWords().Match(text);
        return ReadTitle(words.Success ? text[..words.Index] : text);
    }

    private static (string Title, int? Year) ReadMovieTitle(string text) => ReadTitle(RemoveLeadingTags(text));

    private static (string Title, int? Year) ReadTitle(string text)
    {
        var quality = QualityStart().Match(text);
        var end = quality is { Success: true, Index: > 0 } ? quality.Index : text.Length;

        // The last year is the release year, as in "Blade Runner 2049 2017". A year in brackets always wins.
        var years = YearNumber().Matches(text[..end]).Where(m => text[..m.Index].Any(char.IsLetterOrDigit)).ToList();
        var year = years.LastOrDefault(m => text[m.Index - 1] is '(' or '[' && !IsRange(text, m)) ?? years.LastOrDefault(m => !IsRange(text, m));
        var title = CleanTitle(text[..(year?.Index ?? end)]);
        if (title.Length == 0 && year is not null)
        {
            // The whole title is in brackets.
            title = CleanTitle(text[..year.Index].Replace("[", string.Empty, StringComparison.Ordinal).Replace("]", string.Empty, StringComparison.Ordinal));
        }

        return (title, year is null ? null : int.Parse(year.Value, CultureInfo.InvariantCulture));
    }

    // "(1984 - 2020)" describes a collection, not a release.
    private static bool IsRange(string text, Match year)
    {
        var after = text[(year.Index + year.Length)..].TrimStart();
        var before = text[..year.Index].TrimEnd();
        return (after.StartsWith('-') && YearNumber().Match(after[1..].TrimStart()) is { Success: true, Index: 0 })
            || (before.EndsWith('-') && before.Length > 5 && YearNumber().IsMatch(before[^6..]));
    }

    private static string RemoveLeadingTags(string text)
    {
        var rest = LeadingTags().Replace(text, string.Empty);
        return CleanTitle(rest).Length > 0 && YearNumber().Match(rest.TrimStart('(', ' ')) is not { Success: true, Index: 0 } ? rest : text;
    }

    private static string CleanTitle(string text)
    {
        // An open bracket at the end belongs to the year that was cut off.
        text = Bracketed().Replace(text, " ").Trim();
        if (!text.Contains(' ', StringComparison.Ordinal))
        {
            text = text.Replace('.', ' ');
        }

        text = OtherTitle().Replace(text.Replace('_', ' '), string.Empty);
        return Spaces().Replace(text, " ").Trim(' ', '-', '.', ',', '–');
    }

    private static string ReadQuality(string name, string torrent)
    {
        var parts = _qualities.Select(row => Find(row, name) ?? Find(row, torrent)).OfType<string>();
        return string.Join(' ', parts);

        static string? Find((Regex Pattern, string Text)[] row, string text)
            => row.Where(q => q.Pattern.IsMatch(text)).Select(q => q.Text).FirstOrDefault();
    }

    private static int? Number(Match match, string group)
        => match.Groups[group] is { Success: true } value ? int.Parse(value.Value, CultureInfo.InvariantCulture) : null;
}
