using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using Jellyferry.FakeDebrid;
using Jellyfin.Plugin.Jellyferry;
using Jellyfin.Plugin.Jellyferry.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyferry.Tests;

/// <summary>The real endpoints, called as different users, with fake sources and a fake debrid server.</summary>
public sealed class AccessTests : IAsyncLifetime
{
    private const string Movie = "tt0000001";
    private static readonly Guid _anna = Guid.NewGuid();
    private static readonly Guid _ben = Guid.NewGuid();
    private readonly string _folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly List<string> _sources = [];
    private readonly ManualTime _time = new();
    private readonly PluginConfiguration _configuration = new() { ShowChangeSource = true };
    private FakeDebridServer _fake = null!;
    private RealDebridProvider _provider = null!;
    private CinemetaCatalog _catalog = null!;
    private ReleaseSearch _search = null!;
    private ReleaseAdder _adder = null!;
    private TitleSorter _sorter = null!;
    private BrowseAccess _access = null!;

    public async Task InitializeAsync()
    {
        var media = Directory.CreateDirectory(Path.Combine(_folder, "media")).FullName;
        await File.WriteAllTextAsync(Path.Combine(media, "a.mkv"), "a");
        _fake = new FakeDebridServer(media, "test-key", "http://127.0.0.1:0");
        await _fake.StartAsync();
        _sources.Add(_fake.ApiUrl.GetLeftPart(UriPartial.Authority) + "/addon/manifest.json");
        _provider = new RealDebridProvider(new HttpClient(), () => new DebridOptions("test-key", _fake.ApiUrl, true));
        _search = new ReleaseSearch(new HttpClient(), () => _sources, TimeProvider.System);
        _catalog = new CinemetaCatalog(new HttpClient(new CatalogHandler()), new Uri("https://catalog.test/"));
        _sorter = new TitleSorter(_catalog, Path.Combine(_folder, "titles.json"), TimeSpan.Zero, _time, NullLogger.Instance);
        _adder = new ReleaseAdder(_provider, _search, new TorrentFetcher(new HttpClient()), _sorter, Path.Combine(_folder, "added.json"), () => { }, TimeSpan.FromMilliseconds(20), NullLogger.Instance);
        _access = new BrowseAccess(() => _configuration, CreateLimiter());
        _configuration.AccessRules = [new() { UserId = _anna.ToString("N"), DailyLimit = 1 }, new() { UserId = _ben.ToString("D") }];
    }

    public async Task DisposeAsync()
    {
        _adder.Dispose();
        _provider.Dispose();
        await _fake.DisposeAsync();
        Directory.Delete(_folder, true);
    }

    [Fact]
    public void OnlyChosenUsersAndAdministratorsGetIn()
    {
        Assert.Null(Filter(User(_anna)));
        Assert.Null(Filter(User(null, isAdministrator: true)));
        Assert.Equal(403, Filter(User(Guid.NewGuid())));
        Assert.Equal(403, Filter(new ClaimsPrincipal()));
        _configuration.AccessRules = [new() { UserId = string.Empty }, new() { UserId = Guid.Empty.ToString() }];
        Assert.Equal(403, Filter(User(_anna)));
        Assert.Equal(403, Filter(User(Guid.Empty)));
        Assert.False(_access.TryTake(User(_anna), out _));
    }

    [Theory]
    [InlineData(typeof(LibraryController))]
    [InlineData(typeof(SourceController))]
    public void LibraryAndSourcesStayWithAdministrators(Type controller)
        => Assert.Equal("RequiresElevation", Assert.Single(controller.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>()).Policy);

    [Fact]
    public void BrowsingNeedsALoginAndTheFilter()
    {
        Assert.Single(typeof(BrowseController).GetCustomAttributes(typeof(AuthorizeAttribute), true));
        Assert.Equal(typeof(BrowseAccessFilter), Assert.Single(typeof(BrowseController).GetCustomAttributes(typeof(TypeFilterAttribute), true).Cast<TypeFilterAttribute>()).ImplementationType);
        Assert.Single(typeof(AccessController).GetCustomAttributes(typeof(AuthorizeAttribute), true));
    }

    [Fact]
    public async Task LimitCountsOnlyWhatWasAdded()
    {
        var anna = As(User(_anna));
        Assert.Equal(new AccessInfo(false, true, false, 1, 1, null), _access.Describe(User(_anna)));

        // A refused release is not counted.
        var refused = Assert.Single((await FindAsync(anna)).Releases, r => r.Name.Contains("REFUSED", StringComparison.Ordinal));
        Assert.Equal(502, Status(await anna.Add(refused.Id, null)));
        Assert.Equal(1, _access.Describe(User(_anna)).Left);

        var added = Assert.Single((await anna.AddBest(Movie, false, null, null, null, default)).Value!);
        Assert.Equal(_anna, added.AddedBy);
        var now = _access.Describe(User(_anna));
        Assert.Equal((0, _time.Now.AddHours(24)), (now.Left, now.Next));
        Assert.Equal(429, Status(await anna.AddAnother(added.TorrentId)));
        Assert.Equal(429, Status(await anna.Add(refused.Id, null)));

        // Others are not affected, and what is there already is not counted again.
        var ben = As(User(_ben));
        Assert.Equal(added.TorrentId, Assert.Single((await ben.AddBest(Movie, false, null, null, null, default)).Value!).TorrentId);
        Assert.Equal(new AccessInfo(false, true, false, null, null, null), _access.Describe(User(_ben)));
        _time.Now += TimeSpan.FromHours(24);
        Assert.Equal(added.TorrentId, Assert.Single((await anna.AddBest(Movie, false, null, null, null, default)).Value!).TorrentId);
        Assert.Equal(1, _access.Describe(User(_anna)).Left);
    }

    [Fact]
    public async Task UsersSeeOnlyTheirOwnAdditions()
    {
        var added = Assert.Single((await As(User(_anna)).AddBest(Movie, false, null, null, null, default)).Value!);
        Assert.Single(As(User(_anna)).GetAdded().Value!);
        Assert.Empty(As(User(_ben)).GetAdded().Value!);
        Assert.Equal(_anna, Assert.Single(As(User(null, true)).GetAdded().Value!).AddedBy);
        Assert.IsType<NotFoundResult>((await As(User(_ben)).AddAnother(added.TorrentId)).Result);
        Assert.Null(Assert.Single((await As(User(_ben)).AddBest(Movie, false, null, null, null, default)).Value!).AddedBy);
    }

    [Fact]
    public async Task OwnLibrariesDecideWhereAdditionsGo()
    {
        _configuration.AccessRules = [new() { UserId = _anna.ToString("N"), HasLibrary = true, LibraryName = "Anna" }, new() { UserId = _ben.ToString("N"), HasLibrary = true, LibraryName = "Ben" }];
        var added = Assert.Single((await As(User(_anna)).AddBest(Movie, false, null, null, null, default)).Value!);
        Assert.Null(added.Libraries);
        Assert.Equal([_anna], _adder.GetLibraries()[added.TorrentId].Users);

        // Ben gets the same release, without learning about Anna.
        var again = Assert.Single((await As(User(_ben)).AddBest(Movie, false, null, null, null, default)).Value!);
        Assert.Equal((added.TorrentId, (Guid?)null), (again.TorrentId, again.AddedBy));
        Assert.Null(Assert.Single(As(User(_ben)).GetAdded().Value!).AddedBy);
        Assert.Equal([_anna, _ben], _adder.GetLibraries()[added.TorrentId].Users);
        Assert.Null(_sorter.Find(new LibraryTitle(false, "Fake Movie", 1999))?.IsWanted);

        // Another release goes to the same libraries, whoever asks for it.
        var another = (await As(User(null, true)).AddAnother(added.TorrentId)).Value!;
        Assert.Equal([_anna, _ben], _adder.GetLibraries()[another.TorrentId].Users);
        Assert.Equal([Guid.Empty], _access.GetRequester(User(_anna, true)).Libraries);
    }

    [Fact]
    public async Task UsersNeverSeeWhereReleasesComeFrom()
    {
        var root = _fake.ApiUrl.GetLeftPart(UriPartial.Authority);
        _sources.AddRange([root + "/torznab/api?apikey=wrong", root + "/torznab/api?apikey=source-key", "http://127.0.0.1:1/api"]);
        Assert.Contains("127.0.0.1", JsonSerializer.Serialize(await FindAsync(As(User(null, true)))), StringComparison.Ordinal);
        var seen = await FindAsync(As(User(_anna)));
        Assert.NotEmpty(seen.Releases);
        Assert.Single(seen.Problems);
        Assert.DoesNotContain("127.0.0.1", JsonSerializer.Serialize(seen), StringComparison.Ordinal);

        _sources.Clear();
        _sources.Add("http://127.0.0.1:1/api");
        Assert.Contains("127.0.0.1", Detail(await As(User(null, true)).AddBest(Movie, false, null, null, null, default)), StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", Detail(await As(User(_anna)).AddBest(Movie, false, null, null, null, default)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UsersCannotMoveOrUnhideTitles()
    {
        var title = new LibraryTitle(false, "Fake Movie", 1999);
        await As(User(_ben)).AddBest(Movie, false, null, null, LibraryChoice.Anime, default);
        Assert.Equal(LibraryChoice.Automatic, _sorter.Find(title)!.Choice);

        _sorter.Set(title, null, isWanted: false);
        var ben = As(User(_ben));
        var release = (await FindAsync(ben)).Releases.First(r => r.Name.Contains("2160p", StringComparison.Ordinal));
        Assert.Contains("hidden", Detail(await ben.AddBest(Movie, false, null, null, null, default)), StringComparison.Ordinal);
        Assert.Contains("hidden", Detail(await ben.Add(release.Id, null)), StringComparison.Ordinal);
        Assert.Contains("hidden", Detail(await ben.AddAnother(Assert.Single(_adder.List()).TorrentId)), StringComparison.Ordinal);
        Assert.Single(_adder.List());
        Assert.NotNull((await As(User(null, true)).AddBest(Movie, false, null, null, LibraryChoice.Anime, default)).Value);
        Assert.Equal(LibraryChoice.Anime, _sorter.Find(title)!.Choice);
    }

    [Fact]
    public void LimitHoldsForManyAtOnceAndAfterARestart()
    {
        var limiter = CreateLimiter();
        Assert.Equal(3, Enumerable.Range(0, 50).AsParallel().WithDegreeOfParallelism(8).Count(_ => limiter.TryTake(_anna, 3) is not null));
        Assert.Equal(0, CreateLimiter().GetLeft(_anna, 3).Left);
        Assert.Equal(3, CreateLimiter().GetLeft(_ben, 3).Left);

        // Additions expire one by one, also after the limit was lowered.
        _time.Now += TimeSpan.FromHours(1);
        Assert.NotNull(limiter.TryTake(_anna, 4));
        Assert.Equal((0, _time.Now.AddHours(24)), limiter.GetLeft(_anna, 1));
        _time.Now += TimeSpan.FromHours(23);
        Assert.Equal((2, null), limiter.GetLeft(_anna, 3));

        File.WriteAllText(Path.Combine(_folder, "limits.json"), "{");
        Assert.Equal(3, CreateLimiter().GetLeft(_anna, 3).Left);
    }

    [Fact]
    public void AdministratorsKeepTheChangeSourceSwitch()
    {
        Assert.Equal(new AccessInfo(true, true, true, null, null, null), _access.Describe(User(_anna, true)));
        _configuration.ShowChangeSource = false;
        Assert.False(_access.Describe(User(_anna, true)).CanChangeSource);
        Assert.Equal(new AccessInfo(false, false, false, null, null, null), _access.Describe(User(Guid.NewGuid())));
    }

    private static ClaimsPrincipal User(Guid? id, bool isAdministrator = false)
        => new(new ClaimsIdentity([new("Jellyfin-UserId", (id ?? Guid.Empty).ToString("N")), new(ClaimTypes.Role, isAdministrator ? "Administrator" : "User")], "test"));

    private static async Task<SearchResult> FindAsync(BrowseController controller)
        => (SearchResult)((ObjectResult)(await controller.GetReleases(Movie, false, null, null, default)).Result!).Value!;

    private static int? Status<T>(ActionResult<T> result) => ((ObjectResult)result.Result!).StatusCode;

    private static string Detail<T>(ActionResult<T> result) => ((ProblemDetails)((ObjectResult)result.Result!).Value!).Detail!;

    private int? Filter(ClaimsPrincipal user)
    {
        var context = new AuthorizationFilterContext(new ActionContext(new DefaultHttpContext { User = user }, new RouteData(), new ActionDescriptor()), []);
        new BrowseAccessFilter(_access).OnAuthorization(context);
        return ((ObjectResult?)context.Result)?.StatusCode;
    }

    private AddLimiter CreateLimiter() => new(Path.Combine(_folder, "limits.json"), _time, NullLogger.Instance);

    private BrowseController As(ClaimsPrincipal user) => new(_catalog, _search, _adder, new Resolutions(() => _configuration), _sorter, _access)
    {
        ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
    };

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"meta":{"id":"tt0000001","name":"Fake Movie","releaseInfo":"1999"}}""") });
    }
}
