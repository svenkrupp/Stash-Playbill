using System;
using System.Collections.Generic;
using System.Linq;

namespace StashPlaybill.Core;

/// <summary>A title as far as collections care. Network is empty when the studio has none above it.</summary>
public sealed record CollectionTitle(Guid Id, string Studio, string Network, IReadOnlyList<string> Performers);

/// <summary>Which collections to make. A minimum of 0 or 1 = any.</summary>
public sealed record CollectionRules
{
    public bool Studios { get; init; }

    public int StudioMin { get; init; }

    public bool Networks { get; init; }

    public int NetworkMin { get; init; }

    public bool Performers { get; init; }

    public int PerformerMin { get; init; }

    /// <summary>Gets names that have a collection of ours already: those are kept right, also below the minimum.</summary>
    public IReadOnlySet<string> Keep { get; init; } = new HashSet<string>();

    public IReadOnlySet<string> Skip { get; init; } = new HashSet<string>();
}

public sealed record WantedCollection(string Name, string Kind, IReadOnlyList<Guid> Titles);

public static class CollectionPlan
{
    /// <summary>
    /// One collection per name. A name can be a network and a studio at once (or a performer with a site of her own):
    /// those share one collection with the titles of both.
    /// </summary>
    public static IReadOnlyList<WantedCollection> Make(IReadOnlyCollection<CollectionTitle> titles, CollectionRules rules)
    {
        var all = new Dictionary<string, (string Name, SortedSet<string> Kinds, List<Guid> Ids)>(StringComparer.OrdinalIgnoreCase);
        void Add(bool on, string kind, int min, Func<CollectionTitle, IEnumerable<string>> names)
        {
            if (!on)
            {
                return;
            }

            foreach (var g in titles.SelectMany(t => names(t).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => (Name: n, t.Id)))
                .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Where(g => (g.Count() >= Math.Max(1, min) || rules.Keep.Contains(g.Key)) && !rules.Skip.Contains(g.Key)))
            {
                if (!all.TryGetValue(g.Key, out var c))
                {
                    all[g.Key] = c = (g.First().Name, [], []);
                }

                c.Kinds.Add(kind);
                c.Ids.AddRange(g.Select(x => x.Id));
            }
        }

        // titles can also be filed under the network itself, those are the network's too
        var networks = titles.Select(t => t.Network).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Add(rules.Studios, "studio", rules.StudioMin, t => networks.Contains(t.Studio) && rules.Networks ? [] : [t.Studio]);
        Add(rules.Networks, "network", rules.NetworkMin, t => networks.Contains(t.Studio) ? [t.Network, t.Studio] : [t.Network]);
        Add(rules.Performers, "performer", rules.PerformerMin, t => t.Performers);
        return all.Values.Select(c => new WantedCollection(c.Name, string.Join(" + ", c.Kinds), c.Ids.Distinct().ToList()))
            .OrderByDescending(c => c.Titles.Count).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
