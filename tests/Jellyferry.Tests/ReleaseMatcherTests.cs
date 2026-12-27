using System.Linq;
using Jellyferry.Core;
using Jellyferry.Core.Library;
using Xunit;

namespace Jellyferry.Tests;

public class ReleaseMatcherTests
{
    [Theory]
    [InlineData("Silver.Harbor.2016.2160p.UHD.BluRay.x265-GRP", "Silver Harbor", 2016, "2160p BluRay x265")]
    [InlineData("Silver Harbor (2016) (1080p BluRay x265 HEVC 10bit AAC 5.1 Name)", "Silver Harbor", 2016, "1080p BluRay x265")]
    [InlineData("[www.Site.org](https://www.Site.org)    -    Silver Harbor 2016 PROPER UHD BluRay 1080p DoVi HDR10 x265-GRP", "Silver Harbor", 2016, "1080p BluRay DV HDR x265")]
    [InlineData("www.Site.org - Silver.Harbor.2016.1080p.WEB-DL.H264.mkv", "Silver Harbor", 2016, "1080p WEB x264")]
    [InlineData("Silver.Harbor.2016.UHD.BluRay.2160p.DTS-HD.MA.5.1.DV.HEVC.HYBRID.REMUX-GRP.mkv", "Silver Harbor", 2016, "2160p Remux DV x265")]
    [InlineData("Orbit - Edge of Night (2015) 2160p H265 10 bit DV HDR10+ ita eng AC3 5.1.mkv", "Orbit - Edge of Night", 2015, "2160p DV HDR x265")]
    [InlineData("Colony 2099 2017 1080p WEB AC3 H264-GRP.mkv", "Colony 2099", 2017, "1080p WEB x264")]
    [InlineData("1955.2019.1080p.BluRay.mkv", "1955", 2019, "1080p BluRay")]
    [InlineData("2060 (2009) [1080p]", "2060", 2009, "1080p")]
    [InlineData("Lucky Putter 2.mkv", "Lucky Putter 2", null, "")]
    [InlineData("Stone v Rivers aka Rouen '66 (2019).mkv", "Stone v Rivers", 2019, "")]
    [InlineData("Stone.v.Rivers.2019.2160p.UHD.BluRay.x265.HDR.DD 5.1-GRP.mkv", "Stone v Rivers", 2019, "2160p BluRay HDR x265")]
    [InlineData("Red Planet (2015) Extended (2160p BluRay x265 HEVC 10bit HDR AAC 7.1 Name)", "Red Planet", 2015, "2160p BluRay HDR x265 Extended")]
    [InlineData("Captain Bold (2025) 4320p HDR Ai Upscale -Name", "Captain Bold", 2025, "4320p Upscaled HDR")]
    [InlineData("[FEAR] (2007) 1080p.mkv", "FEAR", 2007, "1080p")]
    [InlineData("Paint.Vol.1.2003.REPACK.4K.HDR.DV.2160p BDRemux Ita Eng x265-GRP.mkv", "Paint Vol 1", 2003, "2160p Remux DV HDR x265")]
    [InlineData("Liga nocturna 4Kreescalado2160.site.com.mkv", "Liga nocturna", null, "2160p")]
    public void Movies(string name, string title, int? year, string quality)
        => Assert.Equal(new MediaMatch(title, year, null, null, null, quality), MatchOne(name, name.EndsWith(".mkv") ? name : name + ".mkv"));

    [Theory]
    [InlineData("Star.Rangers.S14E02.1080p.HEVC.x265-GRP[SITE.to].mkv", "Star Rangers", null, 14, 2, null)]
    [InlineData("Star Rangers [HDTV 1080p][Cap.1402].mkv", "Star Rangers", null, 14, 2, null)]
    [InlineData("Star Rangers [4k 2160p][Cap.505].mkv", "Star Rangers", null, 5, 5, null)]
    [InlineData("Star.Rangers.2021.S04E07.1080p.HEVC.mkv", "Star Rangers", 2021, 4, 7, null)]
    [InlineData("Star Rangers (2013) - S08E08 - Renewal (1080p BluRay x265 GRP).mkv", "Star Rangers", 2013, 8, 8, null)]
    [InlineData("Star Rangers - S05E02 - The Big House (2) (1080p).mkv", "Star Rangers", null, 5, 2, null)]
    [InlineData("Star.Rangers.S05e07.Ita.Eng.2160p.h265.HDR10DV.mkv", "Star Rangers", null, 5, 7, null)]
    [InlineData("Star Rangers S03E03 Pickles .mp4", "Star Rangers", null, 3, 3, null)]
    [InlineData("[Subs] Star Rangers S3 - 06 (1080p) [5DAC9CC1].mkv", "Star Rangers", null, 3, 6, null)]
    [InlineData("[Subs] Star Rangers - 06 [1080p HEVC][A10C1913].mkv", "Star Rangers", null, 1, 6, null)]
    [InlineData("Star.Rangers.S01E01-E02.1080p.mkv", "Star Rangers", null, 1, 1, 2)]
    [InlineData("Star.Rangers.S01E01E02.1080p.mkv", "Star Rangers", null, 1, 1, 2)]
    [InlineData("Star.Rangers.S01E05-1080p.mkv", "Star Rangers", null, 1, 5, null)]
    [InlineData("Star Rangers 1x02 1920x1080.mkv", "Star Rangers", null, 1, 2, null)]
    [InlineData("Star Rangers Season 2 Episode 5.mkv", "Star Rangers", null, 2, 5, null)]
    [InlineData("www.Site.org    -    Star.Rangers.S08E16.1080p.HEVC.mkv", "Star Rangers", null, 8, 16, null)]
    [InlineData("[www.Site.org](https://www.Site.org)    -    Star.Rangers.S08E16.1080p.mkv", "Star Rangers", null, 8, 16, null)]
    [InlineData("Star.Rangers.S00E01.Special.mkv", "Star Rangers", null, 0, 1, null)]
    public void Episodes(string name, string title, int? year, int season, int episode, int? last)
        => Assert.Equal((title, year, season, episode, last), Key(MatchOne(name, name)));

    [Theory]
    [InlineData("Star Rangers (2005) Season 1 S01 + Extras (1080p)", "/S01E03 - Name.mkv", "Star Rangers", 2005, 1, 3)]
    [InlineData("Star Rangers (2005) Seasons 1-8 Complete (1080p)", "/Season 7/07 - Name.mkv", "Star Rangers", 2005, 7, 7)]
    [InlineData("Star.Rangers.S01-S06.COMPLETE.1080p", "/Star.Rangers.S02/Star.Rangers.S02E04.mkv", "Star Rangers", null, 2, 4)]
    [InlineData("Some pack", "/Star Rangers/Season 02/E04.mkv", "Star Rangers", null, 2, 4)]
    [InlineData("[ Site.cx ] Star.Rangers.S03.MULTi.2160p", "/03.mkv", "Star Rangers", null, 3, 3)]
    public void EpisodesNamedByFolderOrTorrent(string torrent, string path, string title, int? year, int season, int episode)
        => Assert.Equal((title, year, season, episode, null), Key(MatchOne(torrent, path)));

    [Fact]
    public void OnlyVideosCount()
    {
        DebridFile[] files =
        [
            new("rd-A-1", "/Pack/Star.Rangers.S01E01.mkv", 1_000_000_000),
            new("rd-A-2", "/Pack/Star.Rangers.S01E01.srt", 1000),
            new("rd-A-3", "/Pack/Sample/star.mkv", 1000),
            new("rd-A-4", "/Pack/star-sample.mkv", 1000),
            new("rd-A-5", "/Pack/Featurettes/Making of.mkv", 1_000_000_000),
            new("rd-A-6", "/Pack/Making of.mkv", 1_000_000_000)
        ];
        var result = ReleaseMatcher.Match("Star.Rangers.S01", files);
        Assert.Equal(["rd-A-1", "rd-A-6"], result.Select(r => r.File.Id));
        Assert.Null(result[1].Match);
    }

    [Fact]
    public void MoviePackUsesEachFileName()
    {
        DebridFile[] files = [new("rd-A-1", "/Silver Harbor (1986).mkv", 1), new("rd-A-2", "/Paper Moon (1988).mkv", 1)];
        var titles = ReleaseMatcher.Match("Studio Collection (1984 - 2020) [x265]", files).Select(r => (r.Match!.Title, r.Match.Year));
        Assert.Equal([("Silver Harbor", 1986), ("Paper Moon", 1988)], titles);
    }

    [Fact]
    public void UnreadableSeasonIsNotAMovie() => Assert.Null(MatchOne("Star.Rangers.S01.1080p", "/Star.Rangers.S01.1080p.mkv"));

    [Fact]
    public void UselessMovieFileNameFallsBackToTheTorrent()
        => Assert.Equal(("Silver Harbor", 2016), Title(MatchOne("Silver Harbor (2016) 1080p", "/movie.mkv")));

    private static (string Title, int? Year) Title(MediaMatch? m) => (m!.Title, m.Year);

    private static (string Title, int? Year, int? Season, int? Episode, int? Last) Key(MediaMatch? m) => (m!.Title, m.Year, m.Season, m.Episode, m.LastEpisode);

    private static MediaMatch? MatchOne(string torrent, string path)
        => Assert.Single(ReleaseMatcher.Match(torrent, [new DebridFile("rd-A-1", path, 1_000_000_000)])).Match;
}
