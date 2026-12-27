using System.Threading;
using System.Threading.Tasks;
using Jellyferry.Core.Browse;
using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Continues unfinished additions after a restart.
/// </summary>
public class AdderService : IHostedService
{
    private readonly ReleaseAdder _adder;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdderService"/> class.
    /// </summary>
    /// <param name="adder">Adds releases to the debrid account.</param>
    public AdderService(ReleaseAdder adder) => _adder = adder;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _adder.Resume();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
