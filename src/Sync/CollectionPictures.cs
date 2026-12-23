using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using StashPlaybill.Configuration;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

/// <summary>One picture put there by Playbill: the file, what was in it, and the title it's from.</summary>
public sealed record OurPicture(string Path, string Print, Guid From);

public sealed class SetPictures
{
    public OurPicture? Poster { get; set; }

    public List<OurPicture> Backdrops { get; set; } = [];

    /// <summary>Gets or sets when they changed last.</summary>
    public DateTime? Changed { get; set; }

    /// <summary>Gets or sets pictures that turned out to be someone else's, so they aren't compared again.</summary>
    public HashSet<string> NotOurs { get; set; } = [];
}

/// <summary>
/// Posters and backdrops of collections: fills empty ones, and when that's switched on gives them more backdrops and other
/// ones every so many days. Only a picture that still is exactly what Playbill saved gets replaced.
/// </summary>
public sealed class CollectionPictures(ILibraryManager library, IProviderManager providers, SyncState state, ILogger<CollectionPictures> logger)
{
    private const int PosterWidth = 800;
    private const int BackdropWidth = 1920;

    /// <summary>How many titles an older picture is compared with. It was the best rated one when it was made.</summary>
    private const int LookBack = 25;

    /// <summary>Gets or sets a value indicating whether this run changes them all, whenever they changed last. Set by the engine for every run.</summary>
    public bool ChangeNow { get; set; }

    public async Task RunAsync(IReadOnlyList<(BaseItem Item, StashScene Scene)> pairs, PluginConfiguration c, RuleSet rules, Report report, bool preview, CancellationToken ct)
    {
        var now = !preview && ChangeNow;
        if (!c.PicCollectionBackdrop && !c.PicCollectionPoster)
        {
            return;
        }

        var ours = pairs.Select(p => p.Item.Id).ToHashSet();
        var kinds = c.RotatePictures || c.PerformerPoster ? new Kinds(pairs.Select(p => p.Scene).ToList(), c, rules, state.Data.Made) : null;
        var sets = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], Recursive = true }).OfType<BoxSet>().ToList();
        foreach (var set in sets)
        {
            ct.ThrowIfCancellationRequested();
            var turn = c.RotatePictures ? kinds?.Of(set) : null;
            var person = c.PerformerPoster && c.PicCollectionPoster && kinds?.About(set) is { } name && library.GetPerson(name) is { } p && Pictures.Local(p, ImageType.Primary) is not null ? p : null;
            // a photo from when that was switched on goes back to a title's poster
            var wasPhoto = person is null && !c.PerformerPoster && state.Data.Shown.GetValueOrDefault(set.Id)?.Poster is { } old && library.GetItemById(old.From) is Person;
            if (turn is null && person is null && !wasPhoto && (!c.PicCollectionBackdrop || set.HasImage(ImageType.Backdrop, 0)) && (!c.PicCollectionPoster || set.HasImage(ImageType.Primary, 0)))
            {
                continue;
            }

            var members = set.GetLinkedChildren().DistinctBy(m => m.Id).ToList();
            var fromStash = members.Any(m => ours.Contains(m.Id));
            if (!fromStash && !c.PicEverything)
            {
                continue;
            }

            try
            {
                await OneAsync(set, members, ours, fromStash ? turn : null, fromStash ? person : null, wasPhoto, now, c, report, preview, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                report.Failed++;
                logger.LogError(e, "Stash Playbill: no pictures for the collection {Name}", set.Name);
            }
        }

        if (!preview && sets.Count > 0)
        {
            var there = sets.Select(s => s.Id).ToHashSet();
            foreach (var gone in state.Data.Shown.Keys.Where(k => !there.Contains(k)).ToList())
            {
                state.Data.Shown.Remove(gone);
            }
        }
    }

    private async Task OneAsync(BoxSet set, List<BaseItem> members, HashSet<Guid> ours, Turn? turn, BaseItem? person, bool wasPhoto, bool now, PluginConfiguration c, Report report, bool preview, CancellationToken ct)
    {
        var best = members.OrderByDescending(m => m.CommunityRating ?? 0).ThenBy(m => m.SortName, StringComparer.OrdinalIgnoreCase).ToList();
        var byId = best.ToDictionary(m => m.Id);
        var ids = best.Where(m => turn is null || ours.Contains(m.Id)).Select(m => m.Id).ToList();
        var known = state.Data.Shown.GetValueOrDefault(set.Id) ?? new SetPictures();
        var mine = await CheckAsync(set, known, turn is null && person is null ? [] : best, ct).ConfigureAwait(false);
        var due = turn is not null && (now || PicturePlan.Due(mine.Changed, turn.Days, DateTime.UtcNow));
        var changed = false;

        if (c.PicCollectionBackdrop)
        {
            var have = set.GetImages(ImageType.Backdrop).Count();
            if (turn is not null || have == 0)
            {
                var (keep, add) = PicturePlan.Next(turn?.Backdrops ?? 1, have - mine.Backdrops.Count, mine.Backdrops.Select(b => b.From).ToList(), ids, id => Pictures.RealBackdrop(byId[id]) is not null, due, Random.Shared);
                if (add.Count == 0 && have == 0 && best.FirstOrDefault(m => Pictures.Local(m, ImageType.Backdrop) is not null) is { } copy)
                {
                    // nothing but backdrops that are a copy of the logo: better than nothing
                    add = [copy.Id];
                }

                // read them all before anything goes
                var fresh = new List<(Guid From, StashImage Image)>();
                foreach (var id in add)
                {
                    if (await ReadAsync(Pictures.Local(byId[id], ImageType.Backdrop), BackdropWidth, ct).ConfigureAwait(false) is { } image)
                    {
                        fresh.Add((id, image));
                    }
                }

                // ones that would go but have nothing to take their place stay
                var room = Math.Max(0, (turn?.Backdrops ?? 1) - (have - mine.Backdrops.Count));
                var stay = mine.Backdrops.OrderBy(b => keep.Contains(b.From)).TakeLast(Math.Max(0, room - fresh.Count)).ToList();
                var go = mine.Backdrops.Except(stay).ToList();
                Count(report, due && go.Count > 0 ? "collection backdrops changed" : "collection backdrops", fresh.Count);
                if (!preview)
                {
                    foreach (var old in go)
                    {
                        var at = set.GetImages(ImageType.Backdrop).ToList().FindIndex(i => i.Path == old.Path);
                        if (at >= 0)
                        {
                            await set.DeleteImageAsync(ImageType.Backdrop, at).ConfigureAwait(false);
                        }

                        mine.Backdrops.Remove(old);
                        Keep(set, mine);
                    }

                    foreach (var (from, image) in fresh)
                    {
                        await Pictures.SaveAsync(providers, set, ImageType.Backdrop, image, ct).ConfigureAwait(false);
                        mine.Backdrops.Add(new OurPicture(set.GetImages(ImageType.Backdrop).Last().Path, Print(image.Bytes), from));
                        Keep(set, mine);
                    }
                }

                changed |= fresh.Count > 0;
            }
        }

        if (c.PicCollectionPoster)
        {
            var empty = !set.HasImage(ImageType.Primary, 0);
            if (person is not null)
            {
                // only when it isn't on there yet, or the photo is another one now
                if ((empty || mine.Poster is not null) && await ReadAsync(Pictures.Local(person, ImageType.Primary), PosterWidth, ct).ConfigureAwait(false) is { } photo && mine.Poster?.Print != Print(photo.Bytes))
                {
                    Count(report, "performers' photos on their collections", 1);
                    if (!preview)
                    {
                        await Pictures.SaveAsync(providers, set, ImageType.Primary, photo, ct).ConfigureAwait(false);
                        mine.Poster = new OurPicture(set.GetImageInfo(ImageType.Primary, 0).Path, Print(photo.Bytes), person.Id);
                    }

                    changed = true;
                }
            }
            else if (empty || (mine.Poster is not null && (wasPhoto || (due && c.RotatePoster))))
            {
                var (_, add) = PicturePlan.Next(1, 0, mine.Poster is null ? [] : [mine.Poster.From], ids, id => Pictures.Local(byId[id], ImageType.Primary) is not null, !empty, Random.Shared);
                if (add.Count > 0 && await ReadAsync(Pictures.Local(byId[add[0]], ImageType.Primary), PosterWidth, ct).ConfigureAwait(false) is { } image)
                {
                    Count(report, empty ? "collection posters" : "collection posters changed", 1);
                    if (!preview)
                    {
                        await Pictures.SaveAsync(providers, set, ImageType.Primary, image, ct).ConfigureAwait(false);
                        mine.Poster = new OurPicture(set.GetImageInfo(ImageType.Primary, 0).Path, Print(image.Bytes), add[0]);
                    }

                    changed = true;
                }
            }
        }

        if (!preview)
        {
            if (due || mine.Changed is null)
            {
                mine.Changed = DateTime.UtcNow;
            }

            if (changed || turn is not null || person is not null)
            {
                Keep(set, mine);
            }
        }
    }

    /// <summary>What's still there and still ours. With titles: also looks whether pictures from before this was kept are ours.</summary>
    private static async Task<SetPictures> CheckAsync(BoxSet set, SetPictures known, IReadOnlyList<BaseItem> best, CancellationToken ct)
    {
        var mine = new SetPictures { Changed = known.Changed };
        async Task<OurPicture?> LookAsync(ItemImageInfo image, IEnumerable<OurPicture> had, ImageType type, int width)
        {
            if (!image.IsLocalFile || !File.Exists(image.Path))
            {
                return null;
            }

            var print = Print(await File.ReadAllBytesAsync(image.Path, ct).ConfigureAwait(false));
            if (had.FirstOrDefault(h => h.Path == image.Path && h.Print == print) is { } same)
            {
                return same;
            }

            if (best.Count == 0)
            {
                return null;
            }

            if (!known.NotOurs.Contains(print))
            {
                foreach (var m in best.Where(m => Pictures.Local(m, type) is not null).Take(LookBack))
                {
                    if (await ReadAsync(Pictures.Local(m, type), width, ct).ConfigureAwait(false) is { } made && Print(made.Bytes) == print)
                    {
                        return new OurPicture(image.Path, print, m.Id);
                    }
                }
            }

            mine.NotOurs.Add(print);
            return null;
        }

        foreach (var image in set.GetImages(ImageType.Backdrop).ToList())
        {
            if (await LookAsync(image, known.Backdrops, ImageType.Backdrop, BackdropWidth).ConfigureAwait(false) is { } b)
            {
                mine.Backdrops.Add(b);
            }
        }

        // oldest first, as they were added: Jellyfin doesn't promise to give them back in that order
        mine.Backdrops = mine.Backdrops.OrderBy(b => known.Backdrops.FindIndex(k => k.Path == b.Path && k.Print == b.Print)).ToList();
        if (set.GetImageInfo(ImageType.Primary, 0) is { } poster)
        {
            mine.Poster = await LookAsync(poster, known.Poster is null ? [] : [known.Poster], ImageType.Primary, PosterWidth).ConfigureAwait(false);
        }

        return mine;
    }

    private void Keep(BoxSet set, SetPictures mine) => state.Data.Shown[set.Id] = mine;

    private static async Task<StashImage?> ReadAsync(string? path, int width, CancellationToken ct)
        => path is null ? null : Drawing.Shrink(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false), width);

    private static string Print(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes), 0, 12);

    private static void Count(Report report, string what, int n)
    {
        if (n > 0)
        {
            report.Filled[what] = report.Filled.GetValueOrDefault(what) + n;
        }
    }

    /// <summary>What a collection is about, so which numbers count for it. Null = none of ours.</summary>
    private sealed class Kinds(List<StashScene> scenes, PluginConfiguration c, RuleSet rules, Dictionary<Guid, string> made)
    {
        private readonly HashSet<string> _own = c.OwnRules().Where(r => r.IsComplete).SelectMany(r => new[] { r.Key, r.Name.Trim() }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _networks = scenes.Select(s => s.Studio?.ParentName ?? string.Empty).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _studios = scenes.Select(s => s.Studio?.Name ?? string.Empty).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _people = People.Names(scenes, rules);

        public Turn? Of(BoxSet set)
        {
            var name = set.Name.Trim();
            var key = made.GetValueOrDefault(set.Id) ?? name;
            bool In(HashSet<string> names) => names.Contains(key) || names.Contains(name);
            return In(_own) ? Make(c.OwnBackdrops, c.OwnDays)
                : In(_networks) ? Make(c.NetworkBackdrops, c.NetworkDays)
                : In(_studios) ? Make(c.StudioBackdrops, c.StudioDays)
                : _people.ContainsKey(key) || _people.ContainsKey(name) ? Make(c.PerformerBackdrops, c.PerformerDays)
                : null;
        }

        /// <summary>The performer a collection is about, also one of the own ones. Null = about something else.</summary>
        public string? About(BoxSet set)
        {
            var name = set.Name.Trim();
            var key = made.GetValueOrDefault(set.Id) ?? name;
            if (c.OwnRules().FirstOrDefault(r => r.IsComplete && (r.Key == key || r.Name.Trim().Equals(name, StringComparison.OrdinalIgnoreCase))) is { } rule)
            {
                return rule.OnlyPerformer is { } id ? Seen(_people.FirstOrDefault(p => p.Value == id).Key) : null;
            }

            return _networks.Contains(key) || _studios.Contains(key) ? null : Seen(_people.ContainsKey(key) ? key : name);
        }

        /// <summary>Only with a photo in Stash: without one Jellyfin can still have Stash's silhouette from an older plugin.</summary>
        private string? Seen(string? name)
            => name is not null && _people.TryGetValue(name, out var id) && scenes.SelectMany(s => s.Performers).FirstOrDefault(p => p.Id == id) is { } p && !StashClient.IsPlaceholder(p.ImageUrl) ? name : null;

        private static Turn Make(int backdrops, int days) => new(Math.Clamp(backdrops, 1, 20), Math.Clamp(days, 0, 3650));
    }
}
