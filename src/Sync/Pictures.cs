using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using StashPlaybill.Configuration;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

/// <summary>Fills empty pictures on collections, studios and people. One that's there always stays.</summary>
public sealed class Pictures(ILibraryManager library, IProviderManager providers, ILogger<Pictures> logger)
{
    private static readonly BaseItemKind[] Titles = [BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Video];

    public async Task RunAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, PluginConfiguration c, RuleSet rules, StashClient stash, Report report, bool preview, IProgress<double> progress, CancellationToken ct)
    {
        var ours = pairs.Select(p => p.Item.Id).ToHashSet();
        if (c.PicCollectionBackdrop || c.PicCollectionPoster)
        {
            foreach (var set in library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true }).OfType<BoxSet>())
            {
                ct.ThrowIfCancellationRequested();
                var back = c.PicCollectionBackdrop && !set.HasImage(ImageType.Backdrop, 0);
                var poster = c.PicCollectionPoster && !set.HasImage(ImageType.Primary, 0);
                if (!back && !poster)
                {
                    continue;
                }

                var members = set.GetLinkedChildren();
                if (!c.PicEverything && !members.Any(m => ours.Contains(m.Id)))
                {
                    continue;
                }

                var best = members.OrderByDescending(m => m.CommunityRating ?? 0).ThenBy(m => m.SortName, StringComparer.OrdinalIgnoreCase).ToList();
                if (back)
                {
                    await CopyAsync(set, ImageType.Backdrop, Backdrop(best), 1920, "collection backdrops", report, preview, ct).ConfigureAwait(false);
                }

                if (poster)
                {
                    await CopyAsync(set, ImageType.Primary, best.Select(m => Local(m, ImageType.Primary)).FirstOrDefault(p => p is not null), 800, "collection posters", report, preview, ct).ConfigureAwait(false);
                }
            }
        }

        progress.Report(0.2);
        if (c.PicStudio)
        {
            await StudiosAsync(pairs, c, stash, report, preview, ct).ConfigureAwait(false);
        }

        progress.Report(0.4);
        if (c.PicPersonBackdrop)
        {
            await PeopleAsync(pairs, c, rules, report, preview, progress, ct).ConfigureAwait(false);
        }
    }

    private async Task StudiosAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, PluginConfiguration c, StashClient stash, Report report, bool preview, CancellationToken ct)
    {
        // each name gets its own logo: the network the network's, the studio the studio's
        var logos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in pairs.Select(p => p.Scene.Studio).OfType<StashStudio>())
        {
            if (c.StudioStyle != StudioStyle.StudioOnly && s.ParentName.Length > 0)
            {
                logos.TryAdd(s.ParentName, s.ParentImageUrl);
            }

            if (c.StudioStyle != StudioStyle.NetworkOnly || s.ParentName.Length == 0)
            {
                logos.TryAdd(s.Name, s.ImageUrl);
            }
        }

        foreach (var (name, url) in logos.Where(l => !StashClient.IsPlaceholder(l.Value)))
        {
            ct.ThrowIfCancellationRequested();
            if (library.GetStudio(name) is not { } studio || studio.HasImage(ImageType.Thumb, 0))
            {
                continue;
            }

            await TryAsync(name, "studio logos", report, preview, async () =>
                await stash.ImageAsync(url, ct).ConfigureAwait(false) is { } logo && Drawing.StudioCard(logo) is { } card
                    && await SaveAsync(studio, ImageType.Thumb, card, ct).ConfigureAwait(false)).ConfigureAwait(false);
        }
    }

    private async Task PeopleAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, PluginConfiguration c, RuleSet rules, Report report, bool preview, IProgress<double> progress, CancellationToken ct)
    {
        var done = new HashSet<Guid>();
        var byName = pairs.SelectMany(p => (Rules.Build(p.Scene, rules).People ?? []).Where(x => !x.IsDirector).Select(x => (x.Name, p.Item)))
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var at = 0;
        foreach (var g in byName)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(0.4 + (0.4 * ++at / byName.Count));
            if (library.GetPerson(g.Key) is not { } person || !done.Add(person.Id) || person.HasImage(ImageType.Backdrop, 0))
            {
                continue;
            }

            var picture = Backdrop(g.Select(x => x.Item).OrderByDescending(i => i.CommunityRating ?? 0).ThenBy(i => i.SortName, StringComparer.OrdinalIgnoreCase).Take(10));
            await CopyAsync(person, ImageType.Backdrop, picture, 1280, "performer backdrops", report, preview, ct).ConfigureAwait(false);
        }

        if (!c.PicEverything)
        {
            return;
        }

        foreach (var person in library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Person] }).Where(p => !p.HasImage(ImageType.Backdrop, 0) && done.Add(p.Id)).ToList())
        {
            ct.ThrowIfCancellationRequested();
            var credits = library.GetItemList(new InternalItemsQuery
            {
                PersonIds = [person.Id],
                IncludeItemTypes = Titles,
                Recursive = true,
                Limit = 10,
                OrderBy = [(ItemSortBy.CommunityRating, SortOrder.Descending)],
            });
            await CopyAsync(person, ImageType.Backdrop, Backdrop(credits), 1280, "actor backdrops (other movies)", report, preview, ct).ConfigureAwait(false);
        }
    }

    // some titles have the studio's logo as their backdrop: only if there's nothing better
    private static string? Backdrop(IEnumerable<BaseItem> items)
    {
        string? second = null;
        foreach (var item in items)
        {
            if (Local(item, ImageType.Backdrop) is not { } back)
            {
                continue;
            }

            if (Local(item, ImageType.Logo) is not { } logo || new FileInfo(logo).Length != new FileInfo(back).Length)
            {
                return back;
            }

            second ??= back;
        }

        return second;
    }

    private static string? Local(BaseItem item, ImageType type)
        => item.GetImageInfo(type, 0) is { IsLocalFile: true } i && File.Exists(i.Path) ? i.Path : null;

    private Task CopyAsync(BaseItem to, ImageType type, string? from, int width, string what, Report report, bool preview, CancellationToken ct)
        => from is null ? Task.CompletedTask : TryAsync(to.Name, what, report, preview, async () =>
            Drawing.Shrink(await File.ReadAllBytesAsync(from, ct).ConfigureAwait(false), width) is { } small && await SaveAsync(to, type, small, ct).ConfigureAwait(false));

    private async Task TryAsync(string name, string what, Report report, bool preview, Func<Task<bool>> make)
    {
        try
        {
            if (preview || await make().ConfigureAwait(false))
            {
                report.Filled[what] = report.Filled.GetValueOrDefault(what) + 1;
            }
        }
        catch (Exception e) when (e is not (OperationCanceledException or StashException))
        {
            report.Failed++;
            logger.LogError(e, "Stash Playbill: no picture for {Name}", name);
        }
    }

    private async Task<bool> SaveAsync(BaseItem item, ImageType type, StashImage image, CancellationToken ct)
    {
        using var stream = new MemoryStream(image.Bytes);
        await providers.SaveImage(item, stream, image.Mime, type, null, ct).ConfigureAwait(false);
        await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
        return true;
    }
}
