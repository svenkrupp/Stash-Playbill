using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

public sealed record CollectionLine(string Name, string Kind, int Titles, bool New, int Added, int Removed, int Others);

/// <summary>Collections from studios, networks and performers. Only titles from Stash go in.</summary>
public sealed class Collections(ILibraryManager library, ICollectionManager manager, SyncState state, ILogger<Collections> logger)
{
    public async Task RunAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, CollectionRules rules, IReadOnlyList<OwnRule> own, RuleSet people, Report report, bool preview, CancellationToken ct)
    {
        var titles = pairs.Select(p => new CollectionTitle(
            p.Item.Id,
            p.Scene.Studio?.Name ?? string.Empty,
            p.Scene.Studio?.ParentName ?? string.Empty,
            Rules.Build(p.Scene, people).People?.Where(x => !x.IsDirector).Select(x => x.Name).ToList() ?? [])).ToList();
        var pages = Pages(pairs.Select(p => p.Scene), people);
        var made = state.Data.Made;
        var ownKeys = own.Select(r => r.Key).ToHashSet();

        // what's left of a rule that's gone is an ordinary collection with its name
        string KeyOf(BoxSet b) => made.TryGetValue(b.Id, out var key) && (!key.StartsWith("rule:", StringComparison.Ordinal) || ownKeys.Contains(key)) ? key : b.Name.Trim();
        var known = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true }).OfType<BoxSet>()
            .OrderByDescending(b => made.ContainsKey(b.Id))
            .GroupBy(KeyOf, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var keep = known.Where(k => made.ContainsKey(k.Value.Id)).Select(k => k.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var want in CollectionPlan.All(pairs.Select(p => (p.Item.Id, p.Scene)), own, CollectionPlan.Make(titles, rules with { Keep = keep })))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                report.Collections.Add(await OneAsync(want, known.GetValueOrDefault(want.Key) ?? known.GetValueOrDefault(want.Name), pages.GetValueOrDefault(want.Name), preview).ConfigureAwait(false));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                report.Failed++;
                logger.LogError(e, "Stash Playbill: couldn't update the collection {Name}", want.Name);
            }
        }
    }

    private async Task<CollectionLine> OneAsync(WantedCollection want, BoxSet? set, string? page, bool preview)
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
                state.Data.Made[set.Id] = want.Key;
                state.Data.CollectionsTouched = DateTime.UtcNow;
                await TidyAsync(set, page).ConfigureAwait(false);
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
            if (state.Data.Made.ContainsKey(set.Id))
            {
                state.Data.Made[set.Id] = want.Key;
                if (want.Kind == CollectionPlan.OwnKind && set.Name != want.Name)
                {
                    set.Name = want.Name;
                    await library.UpdateItemAsync(set, set.GetParent(), ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
                }
            }

            await TidyAsync(set, page).ConfigureAwait(false);
            if (add.Count > 0)
            {
                await manager.AddToCollectionAsync(set.Id, add).ConfigureAwait(false);
                state.Data.CollectionsTouched = DateTime.UtcNow;
            }

            if (remove.Count > 0)
            {
                await manager.RemoveFromCollectionAsync(set.Id, remove).ConfigureAwait(false);
            }
        }

        return new CollectionLine(want.Name, want.Kind, want.Titles.Count, false, add.Count, remove.Count, others.Count - remove.Count);
    }

    /// <summary>The page in Stash for every name: studios/7 or performers/3.</summary>
    private static Dictionary<string, string> Pages(IEnumerable<StashScene> scenes, RuleSet rules)
    {
        var pages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var all = scenes.ToList();
        foreach (var s in all.Select(x => x.Studio).OfType<StashStudio>())
        {
            pages.TryAdd(s.Name, "studios/" + s.Id);
            if (s.ParentName.Length > 0)
            {
                pages.TryAdd(s.ParentName, "studios/" + s.ParentId);
            }
        }

        foreach (var (name, id) in People.Names(all, rules))
        {
            pages.TryAdd(name, "performers/" + id);
        }

        return pages;
    }

    /// <summary>
    /// Jellyfin writes a collection's titles to collection.xml, with every id as an element name. The older plugin's
    /// "Stash (Extended)" can't be one, so that file was cut off halfway. Those ids go, ours comes.
    /// </summary>
    private async Task TidyAsync(BoxSet set, string? page)
    {
        var bad = set.ProviderIds.Keys.Where(k => !XmlReader.IsName(k + "Id")).ToList();
        if (bad.Count == 0 && (page is null || (set.ProviderIds.TryGetValue(SyncEngine.IdKey, out var old) && old == page)))
        {
            return;
        }

        bad.ForEach(k => set.ProviderIds.Remove(k));
        if (page is not null)
        {
            set.SetProviderId(SyncEngine.IdKey, page);
        }

        await library.UpdateItemAsync(set, set.GetParent(), ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
    }
}
