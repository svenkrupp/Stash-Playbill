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
    private static readonly byte[] Same = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    private static readonly byte[] Opposite = Enumerable.Range(0, 256).Select(i => (byte)(255 - i)).ToArray();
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
    /// A studio's logo in the middle of a 16:9 card (1000 x 400 at most). Behind it a blurred picture from one of its
    /// videos with the logo's color over it, or only that color. Every part of the logo gets a glow of the opposite
    /// color, so light letters get a dark edge and dark letters a light one.
    /// </summary>
    public static StashImage? StudioCard(StashImage logo, byte[]? photo, CardGlow glow)
    {
        using var image = logo.Mime.Contains("svg", StringComparison.OrdinalIgnoreCase) ? FromSvg(logo.Bytes) : FromPixels(logo.Bytes);
        return image is null ? null : Card(image, photo, glow);
    }

    /// <summary>The same for a studio without a logo, with its name in white. Null when there's no font for it.</summary>
    public static StashImage? NameCard(string name, byte[]? photo, CardGlow glow)
    {
        using var text = FromText(name);
        return text is null ? null : Card(text, photo, glow);
    }

    private static StashImage Card(SKImage logo, byte[]? photo, CardGlow glow)
    {
        // look at a small copy to find a background it stands out from
        var fit = Math.Min(200f / logo.Width, 80f / logo.Height);
        int sw = Math.Max(1, (int)Math.Round(logo.Width * fit)), sh = Math.Max(1, (int)Math.Round(logo.Height * fit));
        using var small = SKSurface.Create(new SKImageInfo(sw, sh, SKColorType.Rgba8888, SKAlphaType.Premul));
        small.Canvas.Clear(SKColors.Transparent);
        small.Canvas.DrawImage(logo, new SKRect(0, 0, sw, sh), Smooth);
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
        var color = new SKColor((byte)Math.Round(back.R), (byte)Math.Round(back.G), (byte)Math.Round(back.B));
        using var card = SKSurface.Create(new SKImageInfo(1280, 720, SKColorType.Rgba8888, SKAlphaType.Premul));
        var canvas = card.Canvas;
        canvas.Clear(color);
        if (photo is not null)
        {
            Blurred(canvas, photo, back.Light > 0.35);
            using var cast = new SKPaint { Color = color.WithAlpha(143) };
            canvas.DrawRect(0, 0, 1280, 720, cast);
        }

        var scale = Math.Min(1000f / logo.Width, 400f / logo.Height);
        float w = logo.Width * scale, h = logo.Height * scale;
        var place = new SKRect((1280 - w) / 2, (720 - h) / 2, (1280 + w) / 2, (720 + h) / 2);
        if (glow != CardGlow.Off)
        {
            using var opposite = SKColorFilter.CreateTable(Same, Opposite, Opposite, Opposite);
            foreach (var (size, strength) in glow == CardGlow.Strong ? new[] { (32f, 0.75f), (12f, 0.75f) } : [(28f, 0.5f), (10f, 0.4f)])
            {
                using var blur = SKImageFilter.CreateBlur(size, size);
                using var paint = new SKPaint { ColorFilter = opposite, ImageFilter = blur, Color = SKColors.White.WithAlpha((byte)(strength * 255)) };
                canvas.DrawImage(logo, place, Smooth, paint);
            }
        }

        canvas.DrawImage(logo, place, Smooth);
        return Jpg(card, 90);
    }

    private static void Blurred(SKCanvas canvas, byte[] photo, bool pale)
    {
        using var source = SKBitmap.Decode(photo);
        if (source is null || source.Width == 0)
        {
            return;
        }

        // small first: a big blur doesn't need the detail, and this is many times faster
        using var tiny = SKSurface.Create(new SKImageInfo(320, 180, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var image = SKImage.FromBitmap(source);
        var fill = Math.Max(320f / image.Width, 180f / image.Height) * 1.2f;
        float w = image.Width * fill, h = image.Height * fill;
        tiny.Canvas.Clear(SKColors.Black);
        tiny.Canvas.DrawImage(image, new SKRect((320 - w) / 2, (180 - h) / 2, (320 + w) / 2, (180 + h) / 2), Smooth);
        using var snapshot = tiny.Snapshot();

        // a little more color, and darker behind a light logo
        float s = 1.15f, b = pale ? 1.05f : 0.6f, r = (1 - s) * 0.2126f, g = (1 - s) * 0.7152f, u = (1 - s) * 0.0722f;
        using var tone = SKColorFilter.CreateColorMatrix(
        [
            b * (r + s), b * g, b * u, 0, 0,
            b * r, b * (g + s), b * u, 0, 0,
            b * r, b * g, b * (u + s), 0, 0,
            0, 0, 0, 1, 0,
        ]);
        using var soft = SKImageFilter.CreateBlur(10, 10, SKShaderTileMode.Clamp);
        using var blurred = SKSurface.Create(new SKImageInfo(320, 180, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var paint = new SKPaint { ColorFilter = tone, ImageFilter = soft };
        blurred.Canvas.DrawImage(snapshot, new SKRect(0, 0, 320, 180), Smooth, paint);
        using var done = blurred.Snapshot();
        canvas.DrawImage(done, new SKRect(-24, -14, 1304, 734), new SKSamplingOptions(SKCubicResampler.Mitchell));
    }

    private static SKImage? FromText(string name)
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

        font.Size *= Math.Min(1f, 980f / lines.Max(l => font.MeasureText(l)));
        using var surface = SKSurface.Create(new SKImageInfo(1000, 400, SKColorType.Rgba8888, SKAlphaType.Premul));
        surface.Canvas.Clear(SKColors.Transparent);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true };
        var m = font.Metrics;
        var step = font.Size * 1.2f;
        var y0 = 200 - ((lines.Count - 1) * step / 2) - ((m.Ascent + m.Descent) / 2);
        for (var i = 0; i < lines.Count; i++)
        {
            surface.Canvas.DrawText(lines[i], 500, y0 + (i * step), SKTextAlign.Center, font, paint);
        }

        return surface.Snapshot();
    }

    private static SKImage? FromPixels(byte[] bytes)
    {
        using var bitmap = SKBitmap.Decode(bytes);
        return bitmap is null || bitmap.Width == 0 ? null : SKImage.FromBitmap(bitmap);
    }

    private static SKImage? FromSvg(byte[] bytes)
    {
        // from a file, not from memory: a logo with a picture inside it fails without an address of its own
        var file = Path.Combine(Path.GetTempPath(), $"playbill-{Guid.NewGuid():N}.svg");
        using var svg = new SKSvg();
        SKPicture? picture;
        try
        {
            File.WriteAllBytes(file, SvgFix.WithoutOutsidePictures(bytes));
            picture = svg.Load(file);
        }
        finally
        {
            File.Delete(file);
        }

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
