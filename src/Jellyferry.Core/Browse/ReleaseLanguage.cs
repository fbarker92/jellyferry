using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Reads the audio languages from release names.
/// </summary>
public static partial class ReleaseLanguage
{
    private const string English = "en";

    // Two-letter codes are left out, because names use them for other things.
    private static readonly Dictionary<string, string> _languages = new(StringComparer.OrdinalIgnoreCase)
    {
        [English] = "english|eng",
        ["fr"] = "french|truefrench|vff|vfq|vfi|vf2|fre|fra",
        ["de"] = "german|deutsch|ger|deu",
        ["it"] = "italian|ita",
        ["es"] = "spanish|castellano|latino|spa|esp",
        ["pt"] = "portuguese|dublado|brazilian|por",
        ["nl"] = "dutch|flemish|nld",
        ["pl"] = "polish|pldub|lektor|pol",
        ["ru"] = "russian|rus",
        ["uk"] = "ukrainian|ukr",
        ["hi"] = "hindi|hin",
        ["ja"] = "japanese|jpn|jap",
        ["ko"] = "korean|kor",
        ["zh"] = "chinese|mandarin|cantonese|chi",
        ["tr"] = "turkish|tur",
        ["sv"] = "swedish|swe",
        ["da"] = "danish",
        ["no"] = "norwegian",
        ["fi"] = "finnish",
        ["cs"] = "czech|cze",
        ["hu"] = "hungarian|hun",
        ["el"] = "greek",
        ["ro"] = "romanian",
        ["ar"] = "arabic",
        ["ta"] = "tamil",
        ["te"] = "telugu",
        ["th"] = "thai"
    };

    private static readonly string _any = string.Join('|', _languages.Values) + @"|multi\d*";

    private static readonly Regex _subtitles = Create($@"(?:subs?|subtitles?)(?:[\W_]+(?:{_any}))+|(?:{_any})[\W_]*(?:subs?|subbed|subtitles?)");

    private static readonly Regex _several = Create(@"multi\d*|dual|german[\W_]+dl");

    private static readonly Dictionary<string, Regex> _patterns = _languages.ToDictionary(l => l.Key, l => Create(l.Value), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tells how well a release suits a language.
    /// </summary>
    /// <param name="name">The release name.</param>
    /// <param name="language">The two-letter code of the wanted language. Nothing or an unknown code means that all languages are equal.</param>
    /// <returns>0 if it probably has the language, 1 if the name says nothing, or 2 if the name says it has only others.</returns>
    public static int GetDistance(string name, string? language)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (language is null || !_patterns.TryGetValue(language, out var wanted))
        {
            return 0;
        }

        // The title itself can hold a language, like "The Italian Job".
        var details = TitleEnd().Match(name) is { Success: true } end ? name[(end.Index + end.Length)..] : string.Empty;
        details = _subtitles.Replace(details, " ");
        if (wanted.IsMatch(details) || _several.IsMatch(details))
        {
            return 0;
        }

        // A name without a language usually means English.
        return _patterns.Values.Any(p => p.IsMatch(details)) ? 2
            : string.Equals(language, English, StringComparison.OrdinalIgnoreCase) ? 0
            : 1;
    }

    private static Regex Create(string words)
        => new($@"(?<![\p{{L}}\d])(?:{words})(?![\p{{L}}\d])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [GeneratedRegex(@"(?<![a-z0-9])(?:s\d{1,2}(?:[ ._-]?e\d{1,4})*|season[ ._-]?\d{1,2}|(?<!^)(?:19|20)\d\d|\d{3,4}p)(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleEnd();
}
