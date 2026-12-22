using System;
using System.Collections.Generic;
using System.Linq;

namespace StashPlaybill.Core;

/// <summary>A person as Jellyfin has them.</summary>
public sealed record CurrentPage
{
    public DateTime? Born { get; init; }

    public DateTime? Died { get; init; }

    public IReadOnlyList<string> Places { get; init; } = [];

    public string? Aliases { get; init; }

    public string? Overview { get; init; }

    public float? Rating { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlySet<string> Locked { get; init; } = new HashSet<string>();
}

public static class PersonRules
{
    /// <summary>The names of what has to change. What Stash doesn't know, or is locked in Jellyfin, isn't in it.</summary>
    public static IReadOnlyList<string> Changes(CurrentPage now, StashPerson p, RuleSet rules)
    {
        var list = new List<string>();
        if (now.Locked.Contains("*"))
        {
            return list;
        }

        void If(bool differs, string field)
        {
            if (differs)
            {
                list.Add(field);
            }
        }

        If(p.Born is not null && now.Born?.Date != p.Born, "birthday");
        If(p.Died is not null && now.Died?.Date != p.Died, "date of death");
        If(p.Country.Length > 0 && !now.Locked.Contains("ProductionLocations") && !now.Places.SequenceEqual([p.Country]), "country");
        If(p.Aliases.Count > 0 && now.Aliases != Aliases(p), "aliases");
        If(p.Details.Length > 0 && !now.Locked.Contains("Overview") && now.Overview?.Trim() != p.Details, "bio");
        If(p.Rating100 is > 0 && (now.Rating is null || Math.Abs(now.Rating.Value - (p.Rating100.Value / 10f)) > 0.05f), "rating");
        var tags = Tags(p, rules);
        If(tags is not null && rules.Tags == TagStyle.Tags && !now.Locked.Contains("Tags") && !tags.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(now.Tags), "tags");
        If(tags is not null && rules.Tags == TagStyle.Genres && !now.Locked.Contains("Genres") && !tags.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(now.Genres), "genres");
        return list;
    }

    public static string Aliases(StashPerson p) => string.Join(", ", p.Aliases);

    public static IReadOnlyList<string>? Tags(StashPerson p, RuleSet rules)
        => p.Tags.Count == 0 ? null : p.Tags.Where(t => !rules.HiddenTags.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
