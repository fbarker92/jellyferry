using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core.Browse;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Continues unfinished additions after a restart, and syncs when the settings change what is shown.
/// </summary>
public class AdderService : IHostedService
{
    private readonly ReleaseAdder _adder;
    private readonly ITaskManager _taskManager;
    private bool _onlyPicked;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdderService"/> class.
    /// </summary>
    /// <param name="adder">Adds releases to the debrid account.</param>
    /// <param name="taskManager">Jellyfin's task manager.</param>
    public AdderService(ReleaseAdder adder, ITaskManager taskManager)
    {
        _adder = adder;
        _taskManager = taskManager;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _adder.Resume();
        if (Plugin.Instance is { } plugin)
        {
            _onlyPicked = plugin.Configuration.OnlyPicked;
            plugin.ConfigurationChanged += OnConfigurationChanged;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (Plugin.Instance is { } plugin)
        {
            plugin.ConfigurationChanged -= OnConfigurationChanged;
        }

        return Task.CompletedTask;
    }

    private void OnConfigurationChanged(object? sender, BasePluginConfiguration configuration)
    {
        if (configuration is PluginConfiguration { OnlyPicked: var onlyPicked } && onlyPicked != _onlyPicked)
        {
            _onlyPicked = onlyPicked;
            _taskManager.QueueScheduledTask<SyncTask>();
        }
    }
}
