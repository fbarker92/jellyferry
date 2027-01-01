using System.Linq;
using Jellyferry.Core.Browse;
using Xunit;

namespace Jellyferry.Tests;

public class ReleaseLanguageTests
{
    [Theory]
    [InlineData("Star.Rangers.S03.1080p.WEB.x265-GRP", 0, 1)]
    [InlineData("Star.Rangers.S03.MULTi.VFF.1080p.WEB.H264-GRP", 0, 0)]
    [InlineData("Star.Rangers.S03.FRENCH.1080p.WEB.H264-GRP", 2, 0)]
    [InlineData("Star.Rangers.S03E02.VOSTFR.1080p.WEB", 0, 1)]
    [InlineData("Star.Rangers.S03.1080p.SUBFRENCH.WEB", 0, 1)]
    [InlineData("Star Rangers Season 3 iTALiAN 1080p", 2, 2)]
    [InlineData("Glass River (1988) 1080p BluRay iTA ENG AC3 Sub iTA ENG", 0, 2)]
    [InlineData("Glass.River.1988.KOREAN.1080p.WEB.EngSub", 2, 2)]
    [InlineData("Glass.River.1988.Korean.1080p.ENG.SUBS", 2, 2)]
    [InlineData("Glass.River.1988.Korean.1080p.Multi-Subs", 2, 2)]
    [InlineData("Glass.River.1988.German.DL.1080p.WEB-DL", 0, 0)]
    [InlineData("Glass.River.1988.German.1080p.WEB-DL.x264", 2, 2)]
    [InlineData("Glass.River.1988.1080p.WEB-DL.x264", 0, 1)]
    [InlineData("[Subs] Tiny Robots S01 1080p Dual Audio", 0, 0)]
    [InlineData("The.French.Harbor.2016.1080p.WEB", 0, 1)]
    [InlineData("1917.German.Harbor.2016.1080p.WEB", 0, 1)]
    [InlineData("The French Harbor", 0, 1)]
    public void LanguageIsReadFromTheName(string name, int english, int french)
    {
        Assert.Equal(english, ReleaseLanguage.GetDistance(name, "en"));
        Assert.Equal(french, ReleaseLanguage.GetDistance(name, "fr"));
        Assert.All([null, string.Empty, "xx"], l => Assert.Equal(0, ReleaseLanguage.GetDistance(name, l)));
    }

    [Fact]
    public void OtherLanguagesComeLast()
    {
        FoundRelease[] found =
        [
            Found("A.2016.FRENCH.1080p", 900), Found("B.2016.1080p", 5), Found("C.2016.720p", 50), Found("D.2016.GERMAN.2160p", 700), Found("E.2016.MULTi.1080p", 6)
        ];
        string[] Rank(int resolution, bool isExact, string? language) => ReleasePicker.Rank(found, resolution, isExact, language).Select(r => r.Name[..1]).ToArray();

        Assert.Equal(["E", "B", "C", "A", "D"], Rank(1080, false, "en"));
        Assert.Equal(["A", "E", "B", "C", "D"], Rank(1080, false, "fr"));
        Assert.Equal(["A", "E", "B", "C", "D"], Rank(1080, false, null));

        // An extra resolution in the wrong language is not added.
        Assert.Empty(Rank(2160, true, "en"));
        Assert.Equal(["D"], Rank(2160, true, null));
    }

    private static FoundRelease Found(string name, int seeders) => new(name, name, name[(name.LastIndexOf('.') + 1)..], null, seeders, "test");
}
