using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Registers the plugin's services with Jellyfin.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    // Development only: points the plugin at the fake debrid server.
    private const string ApiUrlVariable = "JELLYFERRY_REALDEBRID_API_URL";

    // Streams are never buffered, so this limits only API replies.
    private const int MaxReplySize = 20_000_000;

    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton(_ => new RealDebridProvider(CreateClient(TimeSpan.FromSeconds(30)), ReadOptions));
        serviceCollection.AddSingleton<IDebridProvider>(services => services.GetRequiredService<RealDebridProvider>());
        serviceCollection.AddSingleton(services =>
        {
            var links = new LinkCache(services.GetRequiredService<IDebridProvider>(), TimeProvider.System);
            GetPlugin().ConfigurationChanged += (_, _) => links.Clear();
            return links;
        });
        serviceCollection.AddSingleton(services => new StreamRelay(
            services.GetRequiredService<LinkCache>(),
            CreateClient(Timeout.InfiniteTimeSpan),
            new RelayOptions { MaxConnections = GetPlugin().Configuration.MaxConnections },
            GetLogger<StreamRelay>(services)));
        serviceCollection.AddSingleton(_ => new UrlSigner(SigningKeyFile.LoadOrCreate(
            Path.Combine(GetPlugin().DataFolderPath, "signing.key"))));
        serviceCollection.AddSingleton<RelayUrls>();
        serviceCollection.AddSingleton<SyncHistory>();
        serviceCollection.AddSingleton(_ => new LogBuffer(ReadSecrets, TimeProvider.System));
        AddBrowser(serviceCollection);
        serviceCollection.Configure<MvcOptions>(options => options.Filters.Add<HideRelaySourceFilter>());
        Wrap<IMediaSourceManager>(serviceCollection, (_, inner) => LocalSourceProxy.Wrap(inner));
        Wrap<IImageProcessor>(serviceCollection, (services, inner) =>
        {
            // Read late, because the library manager may itself need the image processor.
            var folders = new Lazy<LibraryFolders>(services.GetRequiredService<LibraryFolders>);
            return CloudBadgeProxy.Wrap(
                inner,
                item => GetPlugin().Configuration.ShowCloud && folders.Value.IsStreamed(item),
                Path.Combine(services.GetRequiredService<IApplicationPaths>().CachePath, "jellyferry"),
                GetLogger<CloudBadgeProxy>(services));
        });
    }

    private static void AddBrowser(IServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton(_ => new CinemetaCatalog(CreateClient(TimeSpan.FromSeconds(20), decompress: true), CinemetaCatalog.DefaultBaseUrl));
        serviceCollection.AddSingleton(_ => new ReleaseSearch(CreateClient(TimeSpan.FromMinutes(1), decompress: true), () => GetPlugin().Configuration.ReleaseSources, TimeProvider.System));
        serviceCollection.AddSingleton(services => new TitleSorter(
            services.GetRequiredService<CinemetaCatalog>(),
            Path.Combine(GetPlugin().DataFolderPath, "titles.json"),
            TimeSpan.FromMilliseconds(250),
            TimeProvider.System,
            GetLogger<TitleSorter>(services)));
        serviceCollection.AddSingleton(services => new TitleFixer(
            Path.Combine(GetPlugin().DataFolderPath, "fixes.json"),
            GetLogger<TitleFixer>(services)));
        serviceCollection.AddSingleton<LibraryFolders>();
        serviceCollection.AddSingleton(_ => new Resolutions(() => GetPlugin().Configuration));
        serviceCollection.AddSingleton<IStartupFilter>(_ => new WebScriptFilter(() => Plugin.Instance?.Configuration.ShowChangeSource == true || Plugin.Instance?.Configuration.AccessRules.Length > 0));
        serviceCollection.AddSingleton(services => new BrowseAccess(
            () => GetPlugin().Configuration,
            new AddLimiter(Path.Combine(GetPlugin().DataFolderPath, "limits.json"), TimeProvider.System, GetLogger<AddLimiter>(services))));
        serviceCollection.AddSingleton(services => new ReleaseAdder(
            services.GetRequiredService<RealDebridProvider>(),
            services.GetRequiredService<ReleaseSearch>(),
            new TorrentFetcher(CreateClient(TimeSpan.FromSeconds(30), false)),
            services.GetRequiredService<TitleSorter>(),
            Path.Combine(GetPlugin().DataFolderPath, "added.json"),
            () => services.GetRequiredService<ITaskManager>().QueueScheduledTask<SyncTask>(),
            TimeSpan.FromSeconds(3),
            GetLogger<ReleaseAdder>(services),
            () => GetPlugin().Configuration.PreferredLanguage));
        serviceCollection.AddHostedService<AdderService>();
    }

    private static ILogger<T> GetLogger<T>(IServiceProvider services)
        => services.GetRequiredService<LogBuffer>().Wrap(services.GetRequiredService<ILogger<T>>());

    // Messages never hold these on purpose. This is for the one that does by mistake.
    private static IEnumerable<string> ReadSecrets()
    {
        if (Plugin.Instance?.Configuration is not { } configuration)
        {
            return [];
        }

        var sources = configuration.ReleaseSources.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim());
        return sources.SelectMany(s => Uri.TryCreate(s, UriKind.Absolute, out var url) ? [s, url.Host] : new[] { s }).Append(configuration.RealDebridApiKey.Trim());
    }

    private static void Wrap<T>(IServiceCollection services, Func<IServiceProvider, T, T> wrap)
        where T : class
    {
        // Jellyfin registers its own services before those of plugins.
        var original = services.Last(service => service.ServiceType == typeof(T));
        services.Remove(original);
        services.AddSingleton(original.ImplementationType!);
        services.AddSingleton(provider => wrap(provider, (T)provider.GetRequiredService(original.ImplementationType!)));
    }

    private static HttpClient CreateClient(TimeSpan timeout, bool followRedirects = true, bool decompress = false)
        => new(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false,
            AllowAutoRedirect = followRedirects,
            AutomaticDecompression = decompress ? DecompressionMethods.All : DecompressionMethods.None
        })
        {
            Timeout = timeout,
            MaxResponseContentBufferSize = MaxReplySize
        };

    private static RealDebridOptions ReadOptions()
    {
        var apiKey = GetPlugin().Configuration.RealDebridApiKey;
        var testUrl = Environment.GetEnvironmentVariable(ApiUrlVariable);
        return string.IsNullOrEmpty(testUrl)
            ? new RealDebridOptions(apiKey, RealDebridOptions.DefaultBaseUrl, false)
            : new RealDebridOptions(apiKey, new Uri(testUrl), true);
    }

    private static Plugin GetPlugin() => Plugin.Instance ?? throw new InvalidOperationException("The plugin is not loaded.");
}
