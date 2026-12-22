using System;
using System.Collections.Generic;
using System.Linq;

namespace StashPlaybill.Core;

public enum StudioStyle
{
    Both = 0,
    StudioOnly = 1,
    NetworkOnly = 2,
}

public enum TagStyle
{
    Tags = 0,
    Genres = 1,
    None = 2,
}

public enum ReadyWhen
{
    /// <summary>A title and a studio or a performer.</summary>
    HasInfo = 0,

    /// <summary>Marked as organized in Stash.</summary>
    Organized = 1,
}

/// <summary>What may go from Stash into Jellyfin, and how. Built from the settings.</summary>
public sealed record RuleSet
{
    public StudioStyle Studios { get; init; } = StudioStyle.Both;

    public TagStyle Tags { get; init; } = TagStyle.Tags;

    public ReadyWhen Ready { get; init; } = ReadyWhen.HasInfo;

    public bool KeepDirectors { get; init; } = true;

    public bool AddDisambiguation { get; init; }

    /// <summary>Gets the content rating for titles that have none, for example XXX. Empty = leave it.</summary>
    public string ContentRating { get; init; } = string.Empty;

    /// <summary>Gets Stash gender words to leave out, for example MALE.</summary>
    public IReadOnlySet<string> HiddenGenders { get; init; } = new HashSet<string>();

    public IReadOnlySet<string> HiddenPeople { get; init; } = new HashSet<string>();

    public IReadOnlySet<string> AlwaysShownPeople { get; init; } = new HashSet<string>();

    public IReadOnlySet<string> HiddenTags { get; init; } = new HashSet<string>();

    /// <summary>One name per line, capitals and spaces around it don't matter.</summary>
    public static IReadOnlySet<string> Names(string? lines)
        => (lines ?? string.Empty).Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
}

public sealed record WantedPerson(string Name, bool IsDirector, string StashId, string ImageUrl);

public sealed record LeftOut(string Name, string Why);

/// <summary>What a title should look like in Jellyfin. Null or empty = Stash doesn't know, so Jellyfin's value stays.</summary>
public sealed record Wanted
{
    public string? Title { get; init; }

    public string? Code { get; init; }

    public string? Overview { get; init; }

    public DateTime? Date { get; init; }

    public float? Rating { get; init; }

    public string? ContentRating { get; init; }

    public IReadOnlyList<string>? Studios { get; init; }

    public IReadOnlyList<string>? Tags { get; init; }

    public IReadOnlyList<string>? Genres { get; init; }

    /// <summary>Gets the people to show. Null = Stash has none, keep Jellyfin's.</summary>
    public IReadOnlyList<WantedPerson>? People { get; init; }

    public IReadOnlyList<LeftOut> LeftOut { get; init; } = [];
}

public static class Rules
{
    public static bool IsReady(StashScene s, RuleSet r)
        => r.Ready == ReadyWhen.Organized ? s.Organized && s.Title.Length > 0 : s.Title.Length > 0 && (s.Studio is not null || s.Performers.Count > 0);

    public static Wanted Build(StashScene s, RuleSet r)
    {
        var left = new List<LeftOut>();
        var people = new List<WantedPerson>();
        foreach (var p in s.Performers)
        {
            var why = WhyHidden(p, r);
            if (why is not null)
            {
                left.Add(new LeftOut(p.Name, why));
                continue;
            }

            var name = r.AddDisambiguation && p.Disambiguation.Length > 0 ? $"{p.Name} ({p.Disambiguation})" : p.Name;
            if (!people.Any(x => Same(x.Name, name)))
            {
                people.Add(new WantedPerson(name, false, p.Id, p.ImageUrl));
            }
        }

        if (s.Director.Length > 0)
        {
            if (!r.KeepDirectors)
            {
                left.Add(new LeftOut(s.Director, "director"));
            }
            else if (!r.HiddenPeople.Contains(s.Director))
            {
                people.Add(new WantedPerson(s.Director, true, string.Empty, string.Empty));
            }
        }

        // no tags in Stash = it doesn't know. All of them hidden = none wanted.
        var tags = s.Tags.Count == 0 ? null : s.Tags.Where(t => !r.HiddenTags.Contains(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new Wanted
        {
            Title = Filled(s.Title),
            Code = Filled(s.Code),
            Overview = Filled(s.Details),
            Date = s.Date,
            Rating = s.Rating100 is > 0 ? Math.Min(s.Rating100.Value, 100) / 10f : null,
            ContentRating = Filled(r.ContentRating.Trim()),
            Studios = StudioNames(s.Studio, r.Studios),
            // the other place is not ours: a genre can come from the file itself
            Tags = r.Tags == TagStyle.Tags ? tags : null,
            Genres = r.Tags == TagStyle.Genres ? tags : null,
            People = s.Performers.Count == 0 && s.Director.Length == 0 ? null : people,
            LeftOut = left,
        };
    }

    /// <summary>Null = shown, otherwise the reason in one word.</summary>
    public static string? WhyHidden(StashPerformer p, RuleSet r)
    {
        if (r.AlwaysShownPeople.Contains(p.Name))
        {
            return null;
        }

        if (r.HiddenPeople.Contains(p.Name))
        {
            return "name";
        }

        return p.Gender.Length > 0 && r.HiddenGenders.Contains(p.Gender) ? p.Gender : null;
    }

    private static List<string>? StudioNames(StashStudio? s, StudioStyle style)
    {
        if (s is null)
        {
            return null;
        }

        // a studio without a network is its own network
        var names = style switch
        {
            StudioStyle.StudioOnly => new[] { s.Name },
            StudioStyle.NetworkOnly => [s.ParentName.Length > 0 ? s.ParentName : s.Name],
            _ => [s.ParentName, s.Name],
        };
        return names.Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? Filled(string s) => s.Length > 0 ? s : null;

    internal static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
