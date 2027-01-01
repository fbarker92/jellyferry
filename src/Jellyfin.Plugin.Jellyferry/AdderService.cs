using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core;
using Jellyferry.Core.Browse;
using Jellyferry.Core.Library;
using Jellyfin.Plugin.Jellyferry.Configuration;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Creates the library folders, continues unfinished additions after a restart, and syncs when the settings change what is shown.
/// </summary>
public class AdderService : IHostedService
{
    private readonly ReleaseAdder _adder;
    private readonly ITaskManager _taskManager;
    private readonly LibraryFolders _folders;
    private readonly ILogger _logger;
    private IReadOnlyList<LibraryOwner> _owners = [];
    private bool _onlyPicked;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdderService"/> class.
    /// </summary>
    /// <param name="adder">Adds releases to the debrid account.</param>
    /// <param name="taskManager">Jellyfin's task manager.</param>
    /// <param name="folders">The library folders.</param>
    /// <param name="log">Keeps the messages for the status page.</param>
    /// <param name="logger">The logger.</param>
    public AdderService(ReleaseAdder adder, ITaskManager taskManager, LibraryFolders folders, LogBuffer log, ILogger<AdderService> logger)
    {
        _adder = adder;
        _taskManager = taskManager;
        _folders = folders;
        ArgumentNullException.ThrowIfNull(log);
        _logger = log.Wrap(logger);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        CreateFolders();
        _adder.Resume();
        if (Plugin.Instance is { } plugin)
        {
            _onlyPicked = plugin.Configuration.OnlyPicked;
            _owners = plugin.Configuration.ListOwners();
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
        if (configuration is not PluginConfiguration settings)
        {
            return;
        }

        var owners = settings.ListOwners();
        if (settings.OnlyPicked != _onlyPicked || !owners.ToHashSet().SetEquals(_owners))
        {
            _onlyPicked = settings.OnlyPicked;
            _owners = owners;
            CreateFolders();
            _taskManager.QueueScheduledTask<SyncTask>();
        }
    }

    private void CreateFolders()
    {
        try
        {
            // Before the first sync, because Jellyfin accepts only folders that exist as libraries.
            new LibraryFolder(_folders.Root).CreateTopFolders(_folders.Owners);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Could not create the library folders in {Root}. Check that Jellyfin may write there", _folders.Root);
        }
    }
}
