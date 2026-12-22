using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    /// <summary>A studio's logo in the middle of a 16:9 card (1000 x 400 at most), on a background it stands out from.</summary>
    public static StashImage? StudioCard(StashImage logo)
    {
        using var image = logo.Mime.Contains("svg", StringComparison.OrdinalIgnoreCase) ? FromSvg(logo.Bytes) : FromPixels(logo.Bytes);
        if (image is null)
        {
            return null;
        }

        // look at a small copy to find a background it stands out from
        var fit = Math.Min(200f / image.Width, 80f / image.Height);
        int sw = Math.Max(1, (int)Math.Round(image.Width * fit)), sh = Math.Max(1, (int)Math.Round(image.Height * fit));
        using var small = SKSurface.Create(new SKImageInfo(sw, sh, SKColorType.Rgba8888, SKAlphaType.Premul));
        small.Canvas.Clear(SKColors.Transparent);
        small.Canvas.DrawImage(image, new SKRect(0, 0, sw, sh), Smooth);
        using var pixels = small.PeekPixels();
        var logoPixels = new List<Rgb>();
        for (var y = 0; y < sh; y++)
        {
            for (var x = 0; x < sw; x++)
            {
                var c = pixels.GetPixelColor(x, y);
                if (c.Alpha > 127)
                {
                    logoPixels.Add(new Rgb(c.Red, c.Green, c.Blue));
                }
            }
        }

        var back = CardColor.For(logoPixels, (double)logoPixels.Count / (sw * sh));
        using var card = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Rgba8888, SKAlphaType.Premul));
        card.Canvas.Clear(new SKColor((byte)Math.Round(back.R), (byte)Math.Round(back.G), (byte)Math.Round(back.B)));
        var scale = Math.Min(1000f / image.Width, 400f / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        card.Canvas.DrawImage(image, new SKRect((1280 - w) / 2, (720 - h) / 2, (1280 + w) / 2, (720 + h) / 2), Smooth);
        return Jpg(card, 92);
    }

    /// <summary>A studio without a logo: its name in white on dark gray, on one line or two. Null when there's no font for it.</summary>
    public static StashImage? NameCard(string name)
    {
        using var face = SKTypeface.FromFamilyName(null, SKFontStyle.Bold) ?? SKTypeface.Default;
        using var font = new SKFont(face, 130) { Edging = SKFontEdging.Antialias };
        if (!font.ContainsGlyphs(name))
        {
            return null;
        }

        var lines = new List<string> { name };
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && font.MeasureText(name) > 1000)
        {
            // where the longest of the two lines is shortest
            lines = Enumerable.Range(1, words.Length - 1).Select(i => new List<string> { string.Join(' ', words[..i]), string.Join(' ', words[i..]) })
                .MinBy(two => two.Max(l => font.MeasureText(l)))!;
        }

        font.Size *= Math.Min(1f, 1000f / lines.Max(l => font.MeasureText(l)));
        using var card = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Rgba8888, SKAlphaType.Premul));
        card.Canvas.Clear(new SKColor(0x33, 0x33, 0x33));
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        var m = font.Metrics;
        var step = font.Size * 1.2f;
        var y0 = 360 - ((lines.Count - 1) * step / 2) - ((m.Ascent + m.Descent) / 2);
        for (var i = 0; i < lines.Count; i++)
        {
            card.Canvas.DrawText(lines[i], 640, y0 + (i * step), SKTextAlign.Center, font, paint);
        }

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
