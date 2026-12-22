using System.Text;
using System.Text.RegularExpressions;

namespace StashPlaybill.Core;

public static partial class SvgFix
{
    /// <summary>
    /// Takes out pictures that sit in a file next to the svg: Stash only has the svg, and one missing picture makes the
    /// whole logo unreadable. Pictures inside the file (data:) stay.
    /// </summary>
    public static byte[] WithoutOutsidePictures(byte[] svg)
    {
        // one byte per letter, so whatever the file's own encoding is, nothing else changes
        var text = Encoding.Latin1.GetString(svg);
        return Encoding.Latin1.GetBytes(Outside().Replace(text, string.Empty));
    }

    [GeneratedRegex("<image\\b(?=[^>]*\\bhref\\s*=\\s*[\"'](?!data:|#))[^>]*?(?:/>|>.*?</image\\s*>)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Outside();
}
