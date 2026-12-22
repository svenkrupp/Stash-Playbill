using System;
using System.Globalization;

namespace StashPlaybill.Core;

public static class StampWindow
{
    /// <summary>
    /// The same moment a bit earlier, written the way Stash writes it. Stash compares these as text, so the time zone
    /// at the end has to stay as it was.
    /// </summary>
    public static string Earlier(string stashTime, TimeSpan by)
    {
        if (!DateTimeOffset.TryParse(stashTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
        {
            return string.Empty;
        }

        var earlier = t - by;
        return stashTime.EndsWith('Z')
            ? earlier.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : earlier.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }

    public static string Later(string a, string b) => string.CompareOrdinal(a, b) >= 0 ? a : b;
}
