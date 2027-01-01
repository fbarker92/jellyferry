using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Library;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyferry.Tests;

public sealed class SubtitleTests : IDisposable, ILinkResolver, ILogger
{
    private const string Video = "Movies/Glass River (1988)/Glass River (1988) - 1080p.strm";
    private const string Secret = "https://cdn.invalid/secret/";
    private readonly string _root = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly ConcurrentDictionary<string, byte[]> _content = new();
    private readonly ConcurrentQueue<string> _resolved = new();
    private readonly ConcurrentQueue<string> _log = new();
    private readonly SubtitleFolder _folder;
    private readonly ManualTime _time = new();
    private readonly SubtitleFetcher _fetcher;

    public SubtitleTests()
    {
        _folder = new SubtitleFolder(_root, Path.Combine(_root, "subtitles.json"));
        _fetcher = new SubtitleFetcher(this, new HttpClient(new Cdn(_content)), _folder, State, _time, this);
        Directory.CreateDirectory(Path.GetDirectoryName(Full(Video))!);
        File.WriteAllText(Full(Video), "x");
    }

    private string State => Path.Combine(_root, "torrents.json");

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("/Glass.River.1988.srt", null, false, false)]
    [InlineData("/Glass.River.1988.en.srt", "en", false, false)]
    [InlineData("/Glass.River.1988.eng.forced.srt", "en", true, false)]
    [InlineData("/Glass.River.1988.en.hi.srt", "en", false, true)]
    [InlineData("/Glass.River.1988.hi.srt", "hi", false, false)]
    [InlineData("/Subs/2_English.srt", "en", false, false)]
    [InlineData("/Subs/3_English SDH.srt", "en", false, true)]
    [InlineData("/Subs/pt-BR.srt", "pt", false, false)]
    [InlineData("/Subs/Brazilian Portuguese.ass", "pt", false, false)]
    [InlineData("/Subs/ger.vtt", "de", false, false)]
    [InlineData("/Subs/This is not a language at all.srt", null, false, false)]
    public void NamesTellTheLanguage(string path, string? language, bool isForced, bool isForDeaf)
    {
        var subtitle = Assert.Single(SubtitleMatcher.Find([new("v", "/Glass.River.1988.mkv", 1), new("s", path, 9)], "v"));
        Assert.Equal((language, isForced, isForDeaf), (subtitle.Language, subtitle.IsForced, subtitle.IsForDeaf));
    }

    [Theory]
    [InlineData("/Star.Rangers.S01E01.720p.en.srt", 1)]
    [InlineData("/Subs/Star.Rangers.S01E02.720p/2_English.srt", 2)]
    [InlineData("/Subs/Star Rangers - 1x02 - Launch.en.srt", 2)]
    [InlineData("/Subs/S01E01/English.srt", 1)]
    [InlineData("/Subs/English.srt", 0)]
    [InlineData("/Subs/Star.Rangers.S01E03.en.srt", 0)]
    [InlineData("/Star.Rangers.S01E01.720p.nfo", 0)]
    [InlineData("/Star.Rangers.S01E010.srt", 0)]
    public void PacksGiveEachEpisodeItsOwn(string path, int episode)
    {
        DebridFile[] files = [new("1", "/Star.Rangers.S01E01.720p.mkv", 1), new("2", "/Star.Rangers.S01E02.720p.mkv", 1), new("s", path, 9)];
        Assert.Equal(episode, new[] { "1", "2" }.Where(id => SubtitleMatcher.Find(files, id).Count > 0).Select(int.Parse).SingleOrDefault());
    }

    [Fact]
    public void LongerNameWins()
    {
        DebridFile[] files = [new("1", "/Saga Part 1.mkv", 1), new("2", "/Saga Part 1 Extended.mkv", 1), new("s", "/Saga Part 1 Extended.en.srt", 9)];
        Assert.Empty(SubtitleMatcher.Find(files, "1"));
        Assert.Equal("en", Assert.Single(SubtitleMatcher.Find(files, "2")).Language);
    }

    [Fact]
    public async Task FilesLandNextToTheVideoOnce()
    {
        Save("/Glass.River.1988.mkv", "/Subs/2_English.srt", "/Subs/3_English.srt", "/Subs/4_German Forced.ass", "/Subs/readme.txt");
        Assert.True(await FetchAsync());
        Assert.Equal(["Glass River (1988) - 1080p.2.en.srt", "Glass River (1988) - 1080p.de.forced.ass", "Glass River (1988) - 1080p.en.srt"], Subtitles());
        var count = _resolved.Count;
        Assert.False(await FetchAsync());
        Assert.Equal((3, 3), (count, _resolved.Count));
    }

    [Fact]
    public async Task ManyAtOnceFetchOnce()
    {
        Save("/Glass.River.1988.mkv", "/en.srt");
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(FetchAsync)));
        Assert.Single(Subtitles());
        Assert.Single(_resolved);
    }

    [Fact]
    public async Task LanguageOfTheViewerComesFirst()
    {
        string[] languages = ["ar", "bg", "cs", "da", "el", "en", "es", "et", "fi", "fr", "he", "hu", "sv"];
        Save(["/Glass.River.1988.mkv", .. languages.Select(l => $"/Subs/{l}.srt")]);
        await FetchAsync("sv", "en");
        Assert.Equal(8, Subtitles().Length);
        Assert.Contains("Glass River (1988) - 1080p.sv.srt", Subtitles());
        Assert.Contains("Glass River (1988) - 1080p.en.srt", Subtitles());
    }

    [Fact]
    public async Task ProblemsAreRetriedLaterAndNeverNameTheLink()
    {
        Save("/Glass.River.1988.mkv", "/a.en.srt", "/b.de.srt", "/c.fr.srt", "/d.it.srt");
        _content["rd-A-3"] = Encoding.UTF8.GetBytes("\n<!DOCTYPE html><html>Gone</html>");
        _content["rd-A-4"] = new byte[6_000_000];
        _content.TryRemove("rd-A-5", out _);
        Assert.True(await FetchAsync());
        Assert.Equal(["Glass River (1988) - 1080p.en.srt"], Subtitles());
        Assert.Equal(3, _log.Count);
        Assert.DoesNotContain(_log, l => l.Contains("cdn", StringComparison.Ordinal) || l.Contains("secret", StringComparison.Ordinal));

        var count = _resolved.Count;
        Assert.False(await FetchAsync());
        Assert.Equal(count, _resolved.Count);
        _time.Now += TimeSpan.FromHours(1);
        _content["rd-A-3"] = Encoding.UTF8.GetBytes("1");
        Assert.True(await FetchAsync());
        Assert.Equal(2, Subtitles().Length);
    }

    [Fact]
    public async Task FilesGoAlongWithTheVideoButOthersStay()
    {
        Save("/Glass.River.1988.mkv", "/a.en.srt", "/b.de.srt");
        var mine = Path.ChangeExtension(Full(Video), ".de.srt");
        File.WriteAllText(mine, "mine");
        await FetchAsync();
        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal(2, Subtitles().Length);

        // After a restart too.
        new LibraryFolder(_root, new SubtitleFolder(_root, Path.Combine(_root, "subtitles.json"))).Delete(Video);
        Assert.Equal([Path.GetFileName(mine)], Subtitles());
    }

    [Fact]
    public async Task AnotherReleaseDropsTheOldSubtitles()
    {
        Save("/Glass.River.1988.mkv", "/a.en.srt");
        await FetchAsync();
        new LibraryFolder(_root, _folder).Write(Video, "other");
        Assert.Empty(Subtitles());
        Assert.True(await FetchAsync());
    }

    [Fact]
    public async Task NothingIsFetchedBeforeASyncOrForAnUnknownFile()
    {
        Assert.False(await FetchAsync());
        Save("/Glass.River.1988.mkv", "/a.en.srt");
        Assert.False(await _fetcher.FetchAsync(Video, "rd-X-1", [], TimeSpan.FromSeconds(5)));
        Assert.Empty(_resolved);
    }

    Task<Uri> ILinkResolver.ResolveAsync(string fileId, CancellationToken cancellationToken)
    {
        _resolved.Enqueue(fileId);
        return Task.FromResult(new Uri(Secret + fileId));
    }

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    bool ILogger.IsEnabled(LogLevel logLevel) => true;

    void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => _log.Enqueue(formatter(state, exception) + exception);

    private string Full(string path) => Path.Combine(_root, path);

    private string[] Subtitles() => Directory.GetFiles(Path.GetDirectoryName(Full(Video))!).Where(f => !f.EndsWith(".strm", StringComparison.Ordinal)).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal).ToArray();

    private Task<bool> FetchAsync() => FetchAsync("en");

    private Task<bool> FetchAsync(params string[] languages) => _fetcher.FetchAsync(Video, "rd-A-1", languages, TimeSpan.FromSeconds(5));

    private void Save(params string[] paths)
    {
        var files = paths.Select((p, i) => new DebridFile(FileId.Create("A", i + 1), p, 10)).ToList();
        files.ForEach(f => _content[f.Id] = Encoding.UTF8.GetBytes("1\n00:00:01,000 --> 00:00:02,000\nHello\n"));
        File.WriteAllText(State, JsonSerializer.Serialize(new Dictionary<string, TorrentRecord> { ["A"] = new("x", files, 0) }));
    }

    private sealed class Cdn(ConcurrentDictionary<string, byte[]> content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(content.TryGetValue(request.RequestUri!.Segments[^1], out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddYears(50);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
