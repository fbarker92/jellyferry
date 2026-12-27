using System;
using System.IO;
using SkiaSharp;

namespace Jellyfin.Plugin.Jellyferry;

/// <summary>
/// Draws a small cloud on a picture.
/// </summary>
public static class CloudBadge
{
    private const float RelativeSize = 0.17f;
    private const float RelativeMargin = 0.045f;
    private const int MinPictureSize = 60;
    private const int Quality = 90;

    /// <summary>
    /// Copies a picture with a cloud in its bottom left corner.
    /// </summary>
    /// <param name="source">The picture.</param>
    /// <param name="target">The file to write.</param>
    /// <returns>False if the picture is too small, or in a format that cannot be written.</returns>
    public static bool TryDraw(string source, string target)
    {
        using var codec = SKCodec.Create(source);
        if (codec is null
            || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp)
            || codec.EncodedOrigin != SKEncodedOrigin.TopLeft
            || Math.Min(codec.Info.Width, codec.Info.Height) < MinPictureSize)
        {
            return false;
        }

        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null)
        {
            return false;
        }

        using (var canvas = new SKCanvas(bitmap))
        {
            Draw(canvas, bitmap.Width, bitmap.Height);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(codec.EncodedFormat, Quality);
        using var stream = File.Create(target);
        data.SaveTo(stream);
        return true;
    }

    private static void Draw(SKCanvas canvas, int width, int height)
    {
        // The left corner at the bottom is free: Jellyfin's own markers are at the top, and the progress bar is lower.
        var shortSide = Math.Min(width, height);
        var radius = shortSide * RelativeSize / 2;
        var margin = shortSide * RelativeMargin;
        canvas.Translate(margin + radius, height - margin - radius);
        canvas.Scale(radius);

        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(0, 0, 0, 170) };
        canvas.DrawCircle(0, 0, 1, paint);
        paint.Color = SKColors.White;
        canvas.DrawCircle(-0.3f, 0.12f, 0.24f, paint);
        canvas.DrawCircle(0.02f, -0.1f, 0.34f, paint);
        canvas.DrawCircle(0.35f, 0.14f, 0.22f, paint);
        canvas.DrawRoundRect(new SKRect(-0.54f, 0.02f, 0.57f, 0.36f), 0.17f, 0.17f, paint);
    }
}
