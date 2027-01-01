using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyferry.Core.Library;

/// <summary>
/// Finds the subtitle files that lie next to a video in its torrent.
/// </summary>
public static partial class SubtitleMatcher
{
    // Subtitles are small. Anything larger is something else.
    private const long MaxSize = 5_000_000;

    private static readonly HashSet<string> _extensions = new(StringComparer.OrdinalIgnoreCase) { ".srt", ".ass", ".ssa", ".vtt" };

    // Each row starts with the code that the files get. Jellyfin reads it and shows the language.
    private static readonly Dictionary<string, string> _languages = new[]
    {
        "en eng english", "fr fre fra french", "de ger deu german deutsch", "it ita italian", "es spa esp spanish castellano latino",
        "pt por pob portuguese brazilian ptbr", "nl dut nld dutch flemish", "pl pol polish", "ru rus russian", "uk ukr ukrainian",
        "hi hin hindi", "ja jpn jap japanese", "ko kor korean", "zh chi zho chs cht chinese mandarin cantonese", "tr tur turkish",
        "sv swe swedish", "da dan danish", "no nor nob nb norwegian bokmal", "fi fin finnish", "cs cze ces czech", "hu hun hungarian",
        "el gre ell greek", "ro rum ron romanian", "ar ara arabic", "ta tam tamil", "te tel telugu", "th tha thai", "he heb hebrew",
        "id ind indonesian", "ms may msa malay", "vi vie vietnamese", "hr hrv croatian", "sr srp serbian", "bs bos bosnian",
        "sk slo slk slovak", "sl slv slovenian", "bg bul bulgarian", "et est estonian", "lv lav latvian", "lt lit lithuanian",
        "fa per fas persian farsi", "is ice isl icelandic", "ca cat catalan", "eu baq eus basque", "gl glg galician", "mk mac mkd macedonian",
        "bn ben bengali", "ml mal malayalam", "kn kan kannada", "fil tgl filipino tagalog", "sq alb sqi albanian"
    }.Select(row => row.Split(' ')).SelectMany(row => row.Select(word => (word, row[0]))).ToDictionary(l => l.word, l => l.Item2, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tells whether a file is a subtitle file that can be shown.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsSubtitle(DebridFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        return _extensions.Contains(Path.GetExtension(file.Path)) && file.Size is > 0 and <= MaxSize;
    }

    /// <summary>
    /// Finds the subtitles of a video.
    /// </summary>
    /// <param name="files">All files of the torrent.</param>
    /// <param name="videoId">The file ID of the video.</param>
    /// <returns>The subtitles.</returns>
    public static IReadOnlyList<SubtitleFile> Find(IReadOnlyList<DebridFile> files, string videoId)
    {
        ArgumentNullException.ThrowIfNull(files);
        var videos = files.Where(ReleaseMatcher.IsMainVideo).ToList();
        return videos.Find(v => v.Id == videoId) is not { } video ? [] : files
            .Where(f => IsSubtitle(f) && IsFor(f, video, videos))
            .Select(f => Describe(f, GetName(video)))
            .ToList();
    }

    /// <summary>
    /// Gets the two-letter code of a language.
    /// </summary>
    /// <param name="language">A code of two or three letters, or the English name.</param>
    /// <returns>The code, or null if the language is not known.</returns>
    public static string? GetCode(string? language) => language is null ? null : _languages.GetValueOrDefault(language.Split('-')[0].Trim());

    private static bool IsFor(DebridFile subtitle, DebridFile video, List<DebridFile> videos)
    {
        if (videos.Count == 1)
        {
            return true;
        }

        // "Show.S01E01.en.srt" next to the video, or "Subs/Show.S01E01/2_English.srt". The longest name that fits wins,
        // so "Part 1" does not take what belongs to "Part 10".
        var parts = subtitle.Path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var names = parts[..^1].Append(GetName(subtitle)).Reverse().ToList();
        foreach (var name in names)
        {
            var best = videos.Where(v => StartsWith(name, GetName(v))).OrderByDescending(v => GetName(v).Length).ToList();
            if (best.Count > 0)
            {
                return best[0].Id == video.Id;
            }
        }

        // The release names can differ, so the numbers decide.
        var number = ReadNumber(video.Path);
        return number is not null && names.Select(ReadNumber).FirstOrDefault(n => n is not null) == number && videos.Count(v => ReadNumber(v.Path) == number) == 1;
    }

    private static bool StartsWith(string name, string video)
        => name.StartsWith(video, StringComparison.OrdinalIgnoreCase) && (name.Length == video.Length || !char.IsLetterOrDigit(name[video.Length]));

    private static (int Season, int Episode)? ReadNumber(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];

        // A folder can be called "S01E01", and without a title that is not a release name.
        return new[] { name, "Show " + name }.Select(ReleaseMatcher.MatchName).FirstOrDefault(m => m?.Episode is not null) is { Season: { } season, Episode: { } episode } ? (season, episode) : null;
    }

    private static SubtitleFile Describe(DebridFile file, string video)
    {
        // The name of the video can hold languages too, but those are about the audio.
        var name = GetName(file);
        var details = StartsWith(name, video) ? name[video.Length..] : name;
        var words = Words().Matches(details).Select(m => m.Value).ToList();

        // The language is usually the last thing in the name. "hi" after a language means "for the hearing impaired".
        var isForDeaf = words.Exists(w => w.ToUpperInvariant() is "SDH" or "CC");
        var found = words.Where(w => _languages.ContainsKey(w)).ToList();
        if (found.Count > 1 && string.Equals(found[^1], "hi", StringComparison.OrdinalIgnoreCase))
        {
            isForDeaf = true;
            found.RemoveAt(found.Count - 1);
        }

        // In a whole release name, a short word like "no" or "is" is not a language, unless it ends the name.
        var language = found.LastOrDefault(w => w.Length > 2 || words.Count <= 3 || w == words[^1]);
        return new SubtitleFile(file, GetCode(language), words.Exists(w => w.ToUpperInvariant() is "FORCED" or "FOREIGN"), isForDeaf);
    }

    private static string GetName(DebridFile file) => Path.GetFileNameWithoutExtension(file.Path[(file.Path.LastIndexOf('/') + 1)..]);

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Words();
}
