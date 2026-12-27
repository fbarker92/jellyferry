using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using Jellyferry.Core;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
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

    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<IDebridProvider>(_ => new RealDebridProvider(CreateClient(TimeSpan.FromSeconds(30)), ReadOptions));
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
            services.GetRequiredService<ILogger<StreamRelay>>()));
        serviceCollection.AddSingleton(_ => new UrlSigner(SigningKeyFile.LoadOrCreate(
            Path.Combine(GetPlugin().DataFolderPath, "signing.key"))));
        serviceCollection.AddSingleton<RelayUrls>();
        serviceCollection.Configure<MvcOptions>(options => options.Filters.Add<HideRelaySourceFilter>());
        WrapMediaSourceManager(serviceCollection);
    }

    private static void WrapMediaSourceManager(IServiceCollection services)
    {
        // Jellyfin registers its own services before those of plugins.
        var original = services.Last(service => service.ServiceType == typeof(IMediaSourceManager));
        services.Remove(original);
        services.AddSingleton(original.ImplementationType!);
        services.AddSingleton(provider => LocalSourceProxy.Wrap(
            (IMediaSourceManager)provider.GetRequiredService(original.ImplementationType!)));
    }

    private static HttpClient CreateClient(TimeSpan timeout)
        => new(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseCookies = false
        })
        {
            Timeout = timeout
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
