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
public sealed class Pictures(ILibraryManager library, IProviderManager providers, SyncState state, ILogger<Pictures> logger)
{
    private static readonly BaseItemKind[] Titles = [BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.Video];

    /// <summary>Raise this when cards should look different, so the ones drawn here are made again.</summary>
    private const string CardStyle = "3";

    /// <summary>Gets or sets a value indicating whether the next run makes every Stash studio's card again, also the ones from before Playbill.</summary>
    public bool RedrawStudios { get; set; }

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

        var logos = Logos(pairs);
        if (c.PicCollectionLogo || c.FillLogo)
        {
            await LogosAsync(pairs, logos, c, stash, report, preview, ct).ConfigureAwait(false);
        }

        progress.Report(0.2);
        if (c.PicStudio)
        {
            await StudiosAsync(pairs, logos, c, stash, report, preview, ct).ConfigureAwait(false);
        }

        progress.Report(0.4);
        if (c.PicPersonBackdrop)
        {
            await PeopleAsync(pairs, c, rules, report, preview, progress, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Each name's own logo: the network the network's, the studio the studio's. Empty = Stash has none.</summary>
    private static Dictionary<string, string> Logos(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs)
    {
        var logos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in pairs.Select(p => p.Scene.Studio).OfType<StashStudio>())
        {
            logos.TryAdd(s.Name, StashClient.IsPlaceholder(s.ImageUrl) ? string.Empty : s.ImageUrl);
            if (s.ParentName.Length > 0)
            {
                logos.TryAdd(s.ParentName, StashClient.IsPlaceholder(s.ParentImageUrl) ? string.Empty : s.ParentImageUrl);
            }
        }

        return logos;
    }

    /// <summary>Logos on collections. Stash's camera icon, saved as a logo by an older plugin, goes away everywhere.</summary>
    private async Task LogosAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, Dictionary<string, string> logos, PluginConfiguration c, StashClient stash, Report report, bool preview, CancellationToken ct)
    {
        byte[] camera = [];
        var without = pairs.Select(p => p.Scene.Studio).OfType<StashStudio>().FirstOrDefault(s => StashClient.IsPlaceholder(s.ImageUrl));
        if (without is not null)
        {
            camera = await stash.StudioPlaceholderAsync(without.Id, ct).ConfigureAwait(false);
        }

        async Task<bool> EmptyAsync(BaseItem item)
        {
            if (!item.HasImage(ImageType.Logo, 0))
            {
                return true;
            }

            if (camera.Length == 0 || Local(item, ImageType.Logo) is not { } file || new FileInfo(file).Length != camera.Length
                || !(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(camera))
            {
                return false;
            }

            await TryAsync(item.Name, "camera icons removed", report, preview, async () =>
            {
                await item.DeleteImageAsync(ImageType.Logo, 0).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
            return true;
        }

        if (c.PicCollectionLogo)
        {
            foreach (var set in library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true }).OfType<BoxSet>())
            {
                ct.ThrowIfCancellationRequested();
                var name = state.Data.Made.GetValueOrDefault(set.Id) ?? set.Name.Trim();
                if (name.StartsWith("rule:", StringComparison.Ordinal))
                {
                    // an own rule about one studio gets that studio's logo, a mix has none of its own
                    var only = c.OwnRules().FirstOrDefault(r => r.Key == name)?.OnlyStudio;
                    var studio = only is null ? null : pairs.Select(p => p.Scene.Studio).FirstOrDefault(s => s is not null && (s.Id == only || s.ParentId == only));
                    name = studio is null ? set.Name.Trim() : studio.Id == only ? studio.Name : studio.ParentName;
                }

                if (logos.TryGetValue(name, out var url) && await EmptyAsync(set).ConfigureAwait(false) && url.Length > 0)
                {
                    await TryAsync(name, "collection logos", report, preview, async () =>
                        await stash.ImageAsync(url, ct).ConfigureAwait(false) is { } logo && await SaveAsync(set, ImageType.Logo, logo, ct).ConfigureAwait(false)).ConfigureAwait(false);
                }
            }
        }

        if (c.FillLogo)
        {
            foreach (var (item, _) in pairs.Where(p => p.Scene.Studio is { } s && StashClient.IsPlaceholder(s.ImageUrl)))
            {
                ct.ThrowIfCancellationRequested();
                await EmptyAsync(item).ConfigureAwait(false);
            }
        }
    }

    private async Task StudiosAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, Dictionary<string, string> logos, PluginConfiguration c, StashClient stash, Report report, bool preview, CancellationToken ct)
    {
        var titles = pairs.Where(p => p.Scene.Studio is not null)
            .SelectMany(p => new[] { p.Scene.Studio!.Name, p.Scene.Studio.ParentName }.Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => (Name: n, p.Item)))
            .ToLookup(x => x.Name, x => x.Item, StringComparer.OrdinalIgnoreCase);
        var redraw = RedrawStudios;
        var used = pairs.SelectMany(p => p.Item.Studios).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, url) in logos)
        {
            ct.ThrowIfCancellationRequested();
            var made = $"{CardStyle}|{c.CardBackground}|{c.CardGlow}|{url}";
            if (!used.Contains(name) || library.GetStudio(name) is not { } studio)
            {
                continue;
            }

            // a card from someone else stays, unless asked. One of ours follows the logo in Stash.
            if (studio.HasImage(ImageType.Thumb, 0) && !redraw && !(state.Data.Cards.TryGetValue(name, out var was) && was != made))
            {
                continue;
            }

            await TryAsync(name, "studio logos", report, preview, async () =>
            {
                byte[]? photo = null;
                if (c.CardBackground == CardBackground.Video)
                {
                    // the best rated one, or another one every time someone asks for new cards
                    var from = Backdrop(redraw ? titles[name].OrderBy(_ => Random.Shared.Next()) : titles[name].OrderByDescending(i => i.CommunityRating ?? 0).ThenBy(i => i.SortName, StringComparer.OrdinalIgnoreCase));
                    photo = from is null ? null : await File.ReadAllBytesAsync(from, ct).ConfigureAwait(false);
                }

                var card = url.Length == 0 ? Drawing.NameCard(name, photo, c.CardGlow)
                    : await stash.ImageAsync(url, ct).ConfigureAwait(false) is { } logo ? Drawing.StudioCard(logo, photo, c.CardGlow) : null;
                if (card is null && url.Length > 0)
                {
                    logger.LogWarning("Stash Playbill: can't read the logo of {Name}, its card gets the name", name);
                    card = Drawing.NameCard(name, photo, c.CardGlow);
                }

                if (card is null || !await SaveAsync(studio, ImageType.Thumb, card, ct).ConfigureAwait(false))
                {
                    return false;
                }

                state.Data.Cards[name] = made;
                return true;
            }).ConfigureAwait(false);
        }

        RedrawStudios &= preview;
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
