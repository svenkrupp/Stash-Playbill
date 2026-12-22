using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace StashPlaybill.Core;

/// <summary>Someone on a title in Jellyfin now. Kind is Jellyfin's word: Actor, Director, Writer…</summary>
public sealed record CurrentPerson(string Name, string Kind);

/// <summary>What a title looks like in Jellyfin now.</summary>
public sealed record Current
{
    public string? Title { get; init; }

    public string? Code { get; init; }

    public string? Overview { get; init; }

    public DateTime? Date { get; init; }

    public int? Year { get; init; }

    public float? Rating { get; init; }

    public string? ContentRating { get; init; }

    public IReadOnlyList<string> Studios { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<string> Genres { get; init; } = [];

    public IReadOnlyList<CurrentPerson> People { get; init; } = [];

    /// <summary>Gets the fields locked in Jellyfin (Name, Overview, Cast, Studios, Tags, Genres). "*" = the whole title.</summary>
    public IReadOnlySet<string> Locked { get; init; } = new HashSet<string>();
}

public sealed record Change(string Field, string Before, string After);

public static class Compare
{
    /// <summary>Everything that has to change so the title follows Stash and the rules. Locked fields and things Stash doesn't know are left alone.</summary>
    public static IReadOnlyList<Change> Changes(Current now, Wanted want, bool keepDirectors)
    {
        var list = new List<Change>();
        if (now.Locked.Contains("*"))
        {
            return list;
        }

        if (want.Title is not null && !now.Locked.Contains("Name") && !string.Equals(now.Title, want.Title, StringComparison.Ordinal))
        {
            list.Add(new Change("title", now.Title ?? string.Empty, want.Title));
        }

        if (want.Code is not null && !string.Equals(now.Code, want.Code, StringComparison.Ordinal))
        {
            list.Add(new Change("code", now.Code ?? string.Empty, want.Code));
        }

        if (want.Overview is not null && !now.Locked.Contains("Overview") && !string.Equals(Text(now.Overview), Text(want.Overview), StringComparison.Ordinal))
        {
            list.Add(new Change("description", now.Overview ?? string.Empty, want.Overview));
        }

        if (want.Date is { } d && (now.Date?.Date != d.Date || now.Year != d.Year))
        {
            list.Add(new Change("date", now.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        if (want.Rating is { } rating && (now.Rating is null || Math.Abs(now.Rating.Value - rating) > 0.05f))
        {
            list.Add(new Change("rating", now.Rating?.ToString("0.#", CultureInfo.InvariantCulture) ?? string.Empty, rating.ToString("0.#", CultureInfo.InvariantCulture)));
        }

        if (want.ContentRating is not null && !now.Locked.Contains("OfficialRating") && string.IsNullOrEmpty(now.ContentRating))
        {
            list.Add(new Change("content rating", string.Empty, want.ContentRating));
        }

        Names(list, now, "studio", "Studios", now.Studios, want.Studios);
        Names(list, now, "tags", "Tags", now.Tags, want.Tags);
        Names(list, now, "genres", "Genres", now.Genres, want.Genres);

        if (!now.Locked.Contains("Cast"))
        {
            var after = PeopleAfter(now, want, keepDirectors);
            // capitals and order don't count: Jellyfin keeps one spelling per person and its own order
            if (!now.People.Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(after.Select(Key)))
            {
                list.Add(new Change("people", Show(now.People), Show(after)));
            }
        }

        return list;
    }

    /// <summary>
    /// The full list of people afterwards. Performers come from Stash. Others already in Jellyfin (writers, producers…)
    /// stay, except directors when those are turned off or when Stash names its own.
    /// </summary>
    public static IReadOnlyList<CurrentPerson> PeopleAfter(Current now, Wanted want, bool keepDirectors)
    {
        var others = now.People.Where(p => p.Kind != "Actor" && (p.Kind != "Director" || (keepDirectors && !(want.People?.Any(x => x.IsDirector) ?? false)))).ToList();
        var actors = want.People is null
            ? now.People.Where(p => p.Kind == "Actor").ToList()
            : want.People.Where(p => !p.IsDirector).Select(p => new CurrentPerson(p.Name, "Actor")).ToList();
        var directors = want.People?.Where(p => p.IsDirector).Select(p => new CurrentPerson(p.Name, "Director")) ?? [];
        return [.. actors, .. directors, .. others];
    }

    private static void Names(List<Change> list, Current now, string field, string lockName, IReadOnlyList<string> before, IReadOnlyList<string>? after)
    {
        // Jellyfin leaves an empty name in the list on many titles; that's no difference
        before = before.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (after is null || now.Locked.Contains(lockName) || before.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(after))
        {
            return;
        }

        list.Add(new Change(field, string.Join(", ", before), string.Join(", ", after)));
    }

    private static string Key(CurrentPerson p) => p.Kind + "\t" + p.Name;

    private static string Show(IEnumerable<CurrentPerson> people)
        => string.Join(", ", people.Select(p => p.Kind == "Actor" ? p.Name : $"{p.Name} ({p.Kind.ToLowerInvariant()})"));

    // line ends and trailing spaces don't count as a difference
    private static string Text(string? s) => (s ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
}
