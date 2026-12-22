using System;
using System.Collections.Generic;
using System.Linq;

namespace StashPlaybill.Core;

public readonly record struct Rgb(double R, double G, double B)
{
    /// <summary>Gets how bright it looks, 0 to 1 (WCAG).</summary>
    public double Light => (0.2126 * Line(R)) + (0.7152 * Line(G)) + (0.0722 * Line(B));

    public Rgb Mix(Rgb other, double share) => new((R * share) + (other.R * (1 - share)), (G * share) + (other.G * (1 - share)), (B * share) + (other.B * (1 - share)));

    private static double Line(double v) => (v / 255) <= 0.03928 ? v / 255 / 12.92 : Math.Pow(((v / 255) + 0.055) / 1.055, 2.4);
}

public enum CardBackground
{
    /// <summary>A blurred picture from one of the studio's videos, with the logo's color over it.</summary>
    Video = 0,

    Plain = 1,
}

public enum CardGlow
{
    Soft = 0,
    Strong = 1,
    Off = 2,
}

/// <summary>
/// The background for a studio's logo. Dark by default, tinted with the logo. Light when a dark logo would drown in it,
/// gray when a logo has both. Tried on all 321 logos in Steven's Stash (22 Dec 2026): 287 dark, 26 light, 8 gray.
/// </summary>
public static class CardColor
{
    private static readonly Rgb Dark = new(32, 32, 32);
    private static readonly Rgb Gray = new(104, 104, 104);
    private static readonly Rgb Pale = new(224, 224, 224);

    /// <summary>Pixels of the logo that aren't see-through, and the part of its box they fill (0 to 1).</summary>
    public static Rgb For(IReadOnlyCollection<Rgb> logo, double filled)
    {
        if (logo.Count == 0)
        {
            return Dark;
        }

        var average = new Rgb(logo.Average(p => p.R), logo.Average(p => p.G), logo.Average(p => p.B));
        Rgb dark = average.Mix(Dark, 0.4 * filled), gray = average.Mix(Gray, 0.12), pale = average.Mix(Pale, 0.15);
        double onDark = Seen(logo, dark), onGray = Seen(logo, gray), onPale = Seen(logo, pale);
        if (onDark >= 0.9)
        {
            return dark;
        }

        if (onDark < 0.3 || (onDark < 0.6 && onPale >= 0.945))
        {
            return pale;
        }

        return onGray >= 0.9 && onGray >= onDark + 0.08 ? gray : dark;
    }

    /// <summary>The part of the logo that stands out from this background.</summary>
    internal static double Seen(IReadOnlyCollection<Rgb> logo, Rgb back)
    {
        var b = back.Light;
        return (double)logo.Count(p => (Math.Max(p.Light, b) + 0.05) / (Math.Min(p.Light, b) + 0.05) >= 1.8) / logo.Count;
    }
}
