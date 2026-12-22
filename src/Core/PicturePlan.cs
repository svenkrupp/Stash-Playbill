using System;
using System.Collections.Generic;
using System.Linq;

namespace StashPlaybill.Core;

/// <summary>How many backdrops a kind of collection gets, and after how many days they change. 0 days = never.</summary>
public sealed record Turn(int Backdrops, int Days);

/// <summary>Which titles' pictures a collection shows next.</summary>
public static class PicturePlan
{
    /// <summary>Daily tasks don't start on the second, so a turn counts as over a few hours early.</summary>
    private static readonly TimeSpan Slack = TimeSpan.FromHours(6);

    public static bool Due(DateTime? changed, int days, DateTime now) => days > 0 && changed is { } at && now - at >= TimeSpan.FromDays(days) - Slack;

    /// <summary>
    /// What stays and what's new. Pictures of someone else count for the number but are never on the list. When it's time
    /// for others, every title that isn't shown now goes first; with too few of those some stay.
    /// </summary>
    /// <param name="number">How many there should be.</param>
    /// <param name="others">How many are there that aren't ours.</param>
    /// <param name="ours">The titles ours come from, oldest picture first.</param>
    /// <param name="titles">All titles, best first.</param>
    /// <param name="usable">Whether a title has a picture. Asked only as often as needed.</param>
    /// <param name="change">Time for other ones.</param>
    /// <param name="random">Null = best first.</param>
    public static (IReadOnlyList<Guid> Keep, IReadOnlyList<Guid> Add) Next(int number, int others, IReadOnlyList<Guid> ours, IReadOnlyList<Guid> titles, Func<Guid, bool> usable, bool change, Random? random)
    {
        var room = Math.Max(0, number - others);
        var need = change ? room : Math.Max(0, room - ours.Count);
        var line = titles.Where(t => !ours.Contains(t)).ToArray();
        if (change && random is not null)
        {
            random.Shuffle(line);
        }

        var add = need == 0 ? [] : line.Where(usable).Take(need).ToList();
        // the newest stay, or a small collection would show its first picture forever
        return (ours.TakeLast(room - add.Count).ToList(), add);
    }
}
