using System;
using System.Linq;
using Jellyferry.Core.Library;

namespace Jellyferry.Core.Browse;

/// <summary>
/// Leaves out releases that are not what was asked for.
/// </summary>
internal static class ReleaseFilter
{
    /// <summary>
    /// Checks whether a release name belongs to a title.
    /// </summary>
    /// <param name="name">The release name.</param>
    /// <param name="title">The title.</param>
    /// <returns>Whether it does.</returns>
    public static bool IsTitle(string name, CatalogTitle title)
    {
        var match = ReleaseMatcher.MatchName(name);
        return match is not null
            && match.IsEpisode == title.IsShow
            && Simplify(match.Title) == Simplify(title.Name)
            && (match.Year is null || title.Year is null || Math.Abs(match.Year.Value - title.Year.Value) <= 1);
    }

    /// <summary>
    /// Checks whether a release holds the season or episode. Names that cannot be read pass.
    /// </summary>
    /// <param name="name">The release name.</param>
    /// <param name="query">What was asked for.</param>
    /// <returns>Whether it does.</returns>
    public static bool HasEpisode(string name, ReleaseQuery query)
    {
        if (!query.Title.IsShow || ReleaseMatcher.MatchName(name) is not { IsEpisode: true } match)
        {
            return true;
        }

        // A season of -1 stands for several seasons.
        return (match.Season == query.Season || match.Season == -1)
            && (match.Episode is null || (query.Episode is { } episode && episode >= match.Episode && episode <= (match.LastEpisode ?? match.Episode)));
    }

    private static string Simplify(string title)
        => string.Concat(title.Replace("&", "and", StringComparison.Ordinal).Normalize(System.Text.NormalizationForm.FormD).Where(char.IsLetterOrDigit)).ToUpperInvariant();
}
