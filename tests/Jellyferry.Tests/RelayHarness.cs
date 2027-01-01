using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.FakeDebrid;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyferry.Tests;

/// <summary>The real provider and relay on real sockets, with the fake debrid server behind them.</summary>
public sealed class RelayHarness : IAsyncDisposable
{
    public const string Key = "test-key";
    public const string File = "rd-FAKE0000-2";
    private readonly string _folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private WebApplication _app = null!;
    private StreamRelay _relay = null!;

    public byte[] Content { get; } = new byte[40_000_000];

    public string ApiKey { get; set; } = Key;

    public HttpClient Client { get; } = new();

    public FakeDebridServer Fake { get; private set; } = null!;

    public RealDebridProvider Provider { get; private set; } = null!;

    public StreamRelay Relay => _relay;

    public int LinkRequests => Fake.Requests.Count(r => r.Path == "/rest/1.0/unrestrict/link");

    public async Task StartAsync(RelayOptions? options = null)
    {
        new Random(1).NextBytes(Content);
        await System.IO.File.WriteAllBytesAsync(Path.Combine(_folder, "Movie (2020).mkv"), Content);
        Fake = new FakeDebridServer(_folder, Key, "http://127.0.0.1:0");
        await Fake.StartAsync();
        Provider = new RealDebridProvider(new HttpClient(), () => new RealDebridOptions(ApiKey, Fake.ApiUrl, true));
        _relay = new StreamRelay(
            new LinkCache(Provider, TimeProvider.System),
            new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
            options ?? new RelayOptions(),
            NullLogger<StreamRelay>.Instance);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.Map("/{id}", (string id, HttpContext context) => _relay.RelayAsync(id, context));
        await _app.StartAsync();
        Client.BaseAddress = new Uri(_app.Urls.First());
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.DisposeAsync();
        _relay.Dispose();
        Provider.Dispose();
        await Fake.DisposeAsync();
        Directory.Delete(_folder, true);
    }
}
