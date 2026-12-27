using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Wraps Jellyfin's image processor to put a cloud on the pictures of titles that stream from the debrid service.
/// </summary>
/// <remarks>
/// The server draws every picture, so the cloud shows in all apps. The stored artwork stays as it is.
/// </remarks>
public class CloudBadgeProxy : DispatchProxy
{
    // Change this when the cloud looks different, so clients and the cache do not keep the old one.
    private const string Version = "c1";

    private static readonly SemaphoreSlim _drawing = new(Math.Max(1, Environment.ProcessorCount / 2));
    private IImageProcessor? _inner;
    private Func<BaseItem, bool>? _isStreamed;
    private string? _cacheFolder;
    private ILogger? _logger;

    /// <summary>
    /// Wraps an image processor.
    /// </summary>
    /// <param name="inner">Jellyfin's own image processor.</param>
    /// <param name="isStreamed">Tells whether an item gets a cloud.</param>
    /// <param name="cacheFolder">The folder for finished pictures.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The wrapped image processor.</returns>
    public static IImageProcessor Wrap(IImageProcessor inner, Func<BaseItem, bool> isStreamed, string cacheFolder, ILogger logger)
    {
        var proxy = Create<IImageProcessor, CloudBadgeProxy>();
        var badge = (CloudBadgeProxy)(object)proxy;
        badge._inner = inner;
        badge._isStreamed = isStreamed;
        badge._cacheFolder = cacheFolder;
        badge._logger = logger;
        return proxy;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        var result = targetMethod.Invoke(_inner, BindingFlags.DoNotWrapExceptions, null, args, null);
        return (result, args) switch
        {
            // Clients keep a picture until its tag changes.
            (string tag, [BaseItem item, ItemImageInfo image]) when HasBadge(item, image) => tag + Version,
            (Task<(string Path, string? MimeType, DateTime DateModified)> picture, [ImageProcessingOptions options])
                when options.Item is not null && options.Image is not null && HasBadge(options.Item, options.Image) => AddBadgeAsync(picture),
            _ => result
        };
    }

    // Not on backdrops and logos, which fill the screen or have no room.
    private bool HasBadge(BaseItem item, ItemImageInfo image) => image.Type is ImageType.Primary or ImageType.Thumb && _isStreamed!(item);

    private async Task<(string Path, string? MimeType, DateTime DateModified)> AddBadgeAsync(Task<(string Path, string? MimeType, DateTime DateModified)> picture)
    {
        var original = await picture.ConfigureAwait(false);
        try
        {
            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{original.Path}|{original.DateModified.Ticks}|{Version}")));
            var target = Path.Combine(_cacheFolder!, key[..1], key + Path.GetExtension(original.Path));
            if (!File.Exists(target))
            {
                await _drawing.WaitAsync().ConfigureAwait(false);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    if (!CloudBadge.TryDraw(original.Path, temporary))
                    {
                        return original;
                    }

                    File.Move(temporary, target, true);
                }
                finally
                {
                    _drawing.Release();
                }
            }

            return (target, original.MimeType, File.GetLastWriteTimeUtc(target));
        }
        catch (Exception ex)
        {
            // A picture without a cloud is better than none, for example after an update of Jellyfin's drawing library.
            _logger!.LogWarning(ex, "Could not draw the cloud on a picture");
            return original;
        }
    }
}
