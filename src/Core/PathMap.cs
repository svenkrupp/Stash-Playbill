using System;

namespace StashPlaybill.Core;

/// <summary>Turns a Jellyfin path into the path Stash knows and back. Both prefixes empty = the same paths.</summary>
public sealed record PathMap(string Jellyfin, string Stash)
{
    public string ToStash(string path) => Swap(path, Jellyfin, Stash);

    public string ToJellyfin(string path) => Swap(path, Stash, Jellyfin);

    private static string Swap(string path, string from, string to)
    {
        from = (from ?? string.Empty).Trim().TrimEnd('/', '\\');
        to = (to ?? string.Empty).Trim().TrimEnd('/', '\\');
        // whole folders only: /data must not match /database
        return from.Length > 0 && path.StartsWith(from, StringComparison.Ordinal) && path.Length > from.Length && (path[from.Length] is '/' or '\\')
            ? to + path[from.Length..] : path;
    }
}
