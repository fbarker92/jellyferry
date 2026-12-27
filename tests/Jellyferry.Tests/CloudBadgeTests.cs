using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellyferry;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Jellyferry.Tests;

public sealed class CloudBadgeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("jellyferry").FullName;
    private readonly Movie _movie = new() { Id = Guid.NewGuid() };
    private readonly IImageProcessor _processor;
    private bool _isStreamed = true;

    public CloudBadgeTests() => _processor = CloudBadgeProxy.Wrap(DispatchProxy.Create<IImageProcessor, StubProcessor>(), _ => _isStreamed, Path.Combine(_folder, "cache"), NullLogger.Instance);

    public void Dispose() => Directory.Delete(_folder, true);

    [Theory]
    [InlineData("jpg", SKEncodedImageFormat.Jpeg, 300, 450)]
    [InlineData("png", SKEncodedImageFormat.Png, 1000, 1500)]
    [InlineData("webp", SKEncodedImageFormat.Webp, 400, 225)]
    public async Task DrawsACloudInTheCornerOnly(string extension, SKEncodedImageFormat format, int width, int height)
    {
        var source = CreatePicture("a." + extension, format, width, height);
        var before = await File.ReadAllBytesAsync(source);
        var (path, mimeType, _) = await ProcessAsync(source);

        Assert.NotEqual(source, path);
        Assert.Equal("image/test", mimeType);
        Assert.Equal(before, await File.ReadAllBytesAsync(source));
        using var codec = SKCodec.Create(path);
        Assert.Equal((format, width, height), (codec.EncodedFormat, codec.Info.Width, codec.Info.Height));
        using var picture = SKBitmap.Decode(path);
        var center = Math.Min(width, height) * 0.13f;
        Assert.True(picture.GetPixel((int)center, height - (int)center).Green > 200);
        Assert.True(picture.GetPixel(width / 2, height / 2) is { Red: > 200, Green: < 50 });
        Assert.True(picture.GetPixel(width - (int)center, (int)center) is { Red: > 200, Green: < 50 });
    }

    [Fact]
    public async Task DrawsEachPictureOnce()
    {
        var source = CreatePicture("a.jpg", SKEncodedImageFormat.Jpeg, 300, 450);
        var all = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ProcessAsync(source)));
        Assert.Single(all.Select(r => r.Path).Distinct());
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "cache"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task LeavesOtherPicturesAlone()
    {
        var source = CreatePicture("a.jpg", SKEncodedImageFormat.Jpeg, 300, 450);
        Assert.Equal(source, (await ProcessAsync(source, ImageType.Backdrop)).Path);
        Assert.Equal(source, (await ProcessAsync(source, ImageType.Logo)).Path);
        Assert.Equal("tag", _processor.GetImageCacheTag(_movie, new ItemImageInfo { Path = "x", Type = ImageType.Backdrop }));

        Assert.Equal("tagc1", _processor.GetImageCacheTag(_movie, new ItemImageInfo { Path = "x", Type = ImageType.Primary }));
        _isStreamed = false;
        Assert.Equal(source, (await ProcessAsync(source)).Path);
        Assert.Equal("tag", _processor.GetImageCacheTag(_movie, new ItemImageInfo { Path = "x", Type = ImageType.Primary }));
    }

    [Fact]
    public async Task ShowsTheOriginalWhenDrawingFails()
    {
        var text = Path.Combine(_folder, "text.jpg");
        await File.WriteAllTextAsync(text, "no picture");
        Assert.Equal(text, (await ProcessAsync(text)).Path);
        var missing = Path.Combine(_folder, "missing.jpg");
        Assert.Equal(missing, (await ProcessAsync(missing)).Path);
        var small = CreatePicture("small.png", SKEncodedImageFormat.Png, 40, 60);
        Assert.Equal(small, (await ProcessAsync(small)).Path);
    }

    private Task<(string Path, string? MimeType, DateTime DateModified)> ProcessAsync(string path, ImageType type = ImageType.Primary)
        => _processor.ProcessImage(new ImageProcessingOptions { Item = _movie, Image = new ItemImageInfo { Path = path, Type = type } });

    private string CreatePicture(string name, SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Red);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 95);
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    public class StubProcessor : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => args switch
        {
            [ImageProcessingOptions options] => Task.FromResult<(string, string?, DateTime)>((options.Image.Path, "image/test", DateTime.UnixEpoch)),
            [BaseItem, ItemImageInfo] => "tag",
            _ => throw new NotSupportedException()
        };
    }
}
