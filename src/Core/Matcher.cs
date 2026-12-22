using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace StashPlaybill.Core;

/// <summary>Finds the scene that belongs to a file in Jellyfin.</summary>
public sealed class Matcher
{
    private readonly Dictionary<string, StashScene> _byPath = new(StringComparer.Ordinal);
    private readonly HashSet<string> _doubles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StashScene> _byId = new(StringComparer.Ordinal);

    public Matcher(IEnumerable<StashScene> scenes, PathMap map)
    {
        foreach (var s in scenes)
        {
            _byId[s.Id] = s;
            foreach (var path in s.Paths.Select(map.ToJellyfin).Distinct())
            {
                if (!_byPath.TryAdd(path, s))
                {
                    _doubles.Add(path);
                }
            }
        }
    }

    public bool Knows(string path) => _byPath.ContainsKey(path);

    /// <summary>
    /// By exact path. Otherwise by the scene id Jellyfin already has, but only when the file name is the same too:
    /// ids get reused for something else when a scene is deleted and made again.
    /// </summary>
    public StashScene? Find(string path, string? knownId)
    {
        if (_byPath.TryGetValue(path, out var s))
        {
            return _doubles.Contains(path) ? null : s;
        }

        return knownId is not null && _byId.TryGetValue(knownId, out s) && s.Paths.Any(p => FileName(p) == FileName(path)) ? s : null;
    }

    /// <summary>The library folders with at least one file Stash knows. Movie libraries without any are never touched.</summary>
    public IReadOnlyList<string> FoldersInUse(IEnumerable<string> folders, IEnumerable<string> files)
    {
        var known = files.Where(Knows).ToList();
        return folders.Where(f => known.Any(k => Under(k, f))).ToList();
    }

    public static bool Under(string file, string folder)
    {
        folder = folder.TrimEnd('/', '\\');
        return file.Length > folder.Length && file.StartsWith(folder, StringComparison.Ordinal) && (file[folder.Length] is '/' or '\\');
    }

    private static string FileName(string p) => Path.GetFileName(p.Replace('\\', '/'));
}
