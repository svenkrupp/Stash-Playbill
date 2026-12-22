using System;
using System.IO;
using SkiaSharp;
using StashPlaybill.Core;
using Svg.Skia;

namespace StashPlaybill.Sync;

/// <summary>Resizing and the studio cards, with the drawing library Jellyfin brings along.</summary>
public static class Drawing
{
    private static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <summary>The picture as a jpg no wider than this. Null when it isn't a picture that can be read.</summary>
    public static StashImage? Shrink(byte[] bytes, int width, int quality = 85)
    {
        using var source = SKBitmap.Decode(bytes);
        if (source is null || source.Width == 0)
        {
            return null;
        }

        var w = Math.Min(width, source.Width);
        var h = Math.Max(1, (int)Math.Round((double)source.Height * w / source.Width));
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Black);
        using var image = SKImage.FromBitmap(source);
        surface.Canvas.DrawImage(image, new SKRect(0, 0, w, h), Smooth);
        return Jpg(surface, quality);
    }

    /// <summary>
    /// A studio's logo in the middle of a dark 16:9 card, tinted with the logo's own color: the average over #202020,
    /// 60 % of the way back to #202020. The logo fits in 1000 x 400.
    /// </summary>
    public static StashImage? StudioCard(StashImage logo)
    {
        using var image = logo.Mime.Contains("svg", StringComparison.OrdinalIgnoreCase) ? FromSvg(logo.Bytes) : FromPixels(logo.Bytes);
        if (image is null)
        {
            return null;
        }

        var dark = new SKColor(0x20, 0x20, 0x20);
        using var small = SKSurface.Create(new SKImageInfo(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul));
        small.Canvas.Clear(dark);
        small.Canvas.DrawImage(image, new SKRect(0, 0, 64, 64), Smooth);
        using var pixels = small.PeekPixels();
        long r = 0, g = 0, b = 0;
        for (var y = 0; y < 64; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var c = pixels.GetPixelColor(x, y);
                r += c.Red;
                g += c.Green;
                b += c.Blue;
            }
        }

        static byte Mix(long sum, byte to) => (byte)Math.Round((0.4 * sum / 4096) + (0.6 * to));
        using var card = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Rgba8888, SKAlphaType.Premul));
        card.Canvas.Clear(new SKColor(Mix(r, dark.Red), Mix(g, dark.Green), Mix(b, dark.Blue)));
        var scale = Math.Min(1000f / image.Width, 400f / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        card.Canvas.DrawImage(image, new SKRect((1280 - w) / 2, (720 - h) / 2, (1280 + w) / 2, (720 + h) / 2), Smooth);
        return Jpg(card, 92);
    }

    private static SKImage? FromPixels(byte[] bytes)
    {
        using var bitmap = SKBitmap.Decode(bytes);
        return bitmap is null || bitmap.Width == 0 ? null : SKImage.FromBitmap(bitmap);
    }

    private static SKImage? FromSvg(byte[] bytes)
    {
        using var svg = new SKSvg();
        using var stream = new MemoryStream(bytes);
        var picture = svg.Load(stream);
        if (picture is null || picture.CullRect.Width < 1 || picture.CullRect.Height < 1)
        {
            return null;
        }

        var box = picture.CullRect;
        var scale = Math.Min(1000f / box.Width, 400f / box.Height);
        using var surface = SKSurface.Create(new SKImageInfo((int)Math.Ceiling(box.Width * scale), (int)Math.Ceiling(box.Height * scale), SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(scale);
        surface.Canvas.Translate(-box.Left, -box.Top);
        surface.Canvas.DrawPicture(picture);
        return surface.Snapshot();
    }

    private static StashImage Jpg(SKSurface surface, int quality)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
        return new StashImage(data.ToArray(), "image/jpeg");
    }
}
