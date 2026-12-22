using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

public sealed record CollectionLine(string Name, string Kind, int Titles, bool New, int Added, int Removed, int Others);

/// <summary>Collections from studios, networks and performers. Only titles from Stash go in.</summary>
public sealed class Collections(ILibraryManager library, ICollectionManager manager, SyncState state, ILogger<Collections> logger)
{
    public async Task RunAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, CollectionRules rules, RuleSet people, Report report, bool preview, CancellationToken ct)
    {
        var titles = pairs.Select(p => new CollectionTitle(
            p.Item.Id,
            p.Scene.Studio?.Name ?? string.Empty,
            p.Scene.Studio?.ParentName ?? string.Empty,
            Rules.Build(p.Scene, people).People?.Where(x => !x.IsDirector).Select(x => x.Name).ToList() ?? [])).ToList();
        var made = state.Data.Made;
        var known = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true }).OfType<BoxSet>()
            .OrderByDescending(b => made.ContainsKey(b.Id))
            .GroupBy(b => made.GetValueOrDefault(b.Id) ?? b.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var keep = known.Where(k => made.ContainsKey(k.Value.Id)).Select(k => k.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var want in CollectionPlan.Make(titles, rules with { Keep = keep }))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                report.Collections.Add(await OneAsync(want, known.GetValueOrDefault(want.Name.Trim()), preview).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                report.Failed++;
                logger.LogError(e, "Stash Playbill: couldn't update the collection {Name}", want.Name);
            }
        }
    }

    private async Task<CollectionLine> OneAsync(WantedCollection want, BoxSet? set, bool preview)
    {
        if (set is null)
        {
            if (!preview)
            {
                // locked: otherwise Jellyfin looks the name up online and can come back with some movie series
                set = await manager.CreateCollectionAsync(new CollectionCreationOptions
                {
                    Name = want.Name,
                    IsLocked = true,
                    ItemIdList = want.Titles.Select(id => id.ToString("N")).ToList(),
                }).ConfigureAwait(false);
                state.Data.Made[set.Id] = want.Name.Trim();
            }

            return new CollectionLine(want.Name, want.Kind, want.Titles.Count, true, want.Titles.Count, 0, 0);
        }

        var have = set.GetLinkedChildren().Select(i => i.Id).ToHashSet();
        var add = want.Titles.Where(id => !have.Contains(id)).ToList();
        var others = have.Except(want.Titles).ToList();

        // a collection that was there before can hold things on purpose: only take out of the ones made here
        var remove = state.Data.Made.ContainsKey(set.Id) ? others : [];
        if (!preview)
        {
            if (add.Count > 0)
            {
                await manager.AddToCollectionAsync(set.Id, add).ConfigureAwait(false);
            }

            if (remove.Count > 0)
            {
                await manager.RemoveFromCollectionAsync(set.Id, remove).ConfigureAwait(false);
            }
        }

        return new CollectionLine(want.Name, want.Kind, want.Titles.Count, false, add.Count, remove.Count, others.Count - remove.Count);
    }
}
