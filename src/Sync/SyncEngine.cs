using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using StashPlaybill.Configuration;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

public enum RunKind
{
    Quick,
    Full,
    Preview,
    Collections,
    Pictures,
}

/// <summary>Compares Jellyfin with Stash and writes the difference.</summary>
public sealed class SyncEngine(ILibraryManager library, IProviderManager providers, IHttpClientFactory http, SyncState state, LinkBook book, People people, Collections collections, Pictures pictures, CollectionPictures sets, ILogger<SyncEngine> logger)
{
    /// <summary>Where Playbill keeps the scene id on a title.</summary>
    public const string IdKey = "StashPlaybill";

    // the older Stash plugins' ids are read too, never changed
    private static readonly string[] IdKeys = [IdKey, "Stash (Extended)", "Stash"];
    private static readonly BaseItemKind[] Kinds = [BaseItemKind.Movie, BaseItemKind.Video];
    private static readonly TimeSpan Overlap = TimeSpan.FromHours(2);
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(60);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly ConcurrentDictionary<Guid, DateTime> _fresh = new();
    private readonly ConcurrentDictionary<Guid, byte> _own = new();

    public string Busy { get; private set; } = string.Empty;

    public double Progress { get; private set; }

    /// <summary>Gets what someone asked for on the page and hasn't started or finished yet. Empty = nothing.</summary>
    public string Asked { get; private set; } = string.Empty;

    /// <summary>Takes one request from the page. It waits its turn when something else is running. False = there is one already.</summary>
    public bool Ask(string what)
    {
        lock (_fresh)
        {
            if (Asked.Length > 0)
            {
                return false;
            }

            Asked = what;
            return true;
        }
    }

    public void Answered() => Asked = string.Empty;

    /// <summary>Gets a value indicating whether Jellyfin added something that waits for its first look.</summary>
    public bool HasFresh => !_fresh.IsEmpty;

    public int PendingCount => _fresh.Count + state.Data.Pending.Count;

    private static PluginConfiguration Config => Plugin.Instance.Configuration;

    public static StashClient Client(IHttpClientFactory http, PluginConfiguration c)
        => new(http.CreateClient(MediaBrowser.Common.Net.NamedClient.Default), c.StashUrl, c.StashApiKey);

    public static string? KnownId(IHasProviderIds item)
        => IdKeys.Select(k => item.ProviderIds.TryGetValue(k, out var id) ? id : null).FirstOrDefault(id => !string.IsNullOrEmpty(id));

    /// <summary>Jellyfin added a title or fetched its info again: look at it once it has settled.</summary>
    public void Noticed(BaseItem item)
    {
        if (item is MediaBrowser.Controller.Entities.Movies.Movie or Video && item is not Trailer && !string.IsNullOrEmpty(item.Path) && !_own.ContainsKey(item.Id))
        {
            _fresh[item.Id] = DateTime.UtcNow;
        }
    }

    public async Task<Report> RunAsync(RunKind kind, IProgress<double>? progress, CancellationToken ct, bool change = false)
    {
        await _one.WaitAsync(ct).ConfigureAwait(false);
        var report = new Report { Kind = kind.ToString().ToLowerInvariant() };
        Busy = report.Kind;
        Progress = 0;
        sets.ChangeNow = change;
        try
        {
            var step = new Step(p =>
            {
                Progress = p;
                progress?.Report(p * 100);
            });
            if (kind == RunKind.Quick && state.Data.NeedsFull)
            {
                kind = RunKind.Full;
                Busy = report.Kind = "full";
            }

            if (kind == RunKind.Quick)
            {
                await QuickAsync(report, ct).ConfigureAwait(false);
            }
            else if (kind == RunKind.Preview)
            {
                // the preview shows it all, also what isn't switched on yet
                var c = Config;
                var (pairs, _, _) = await FullAsync(report, true, new Step(p => step.Report(p * 0.6)), ct).ConfigureAwait(false);
                await collections.RunAsync(pairs, c.Collections(), c.OwnRules(), c.Rules(), report, true, ct).ConfigureAwait(false);
                await pictures.RunAsync(pairs, c, c.Rules(), Client(http, c), report, true, new Step(p => step.Report(0.7 + (p * 0.3))), ct).ConfigureAwait(false);
            }
            else if (kind is RunKind.Collections or RunKind.Pictures)
            {
                var c = Config;
                var (pairs, _, _) = await PairsAsync(c, c.Rules(), Client(http, c), report, true, new Step(p => step.Report(p * 0.4)), ct).ConfigureAwait(false);
                if (kind == RunKind.Collections)
                {
                    state.Data.CollectionsDue = false;
                    await collections.RunAsync(pairs, c.Collections(), c.OwnRules(), c.Rules(), report, false, ct).ConfigureAwait(false);
                }
                else
                {
                    // let Jellyfin finish with a fresh collection first; the loop looks once more later
                    var rest = TimeSpan.FromSeconds(15) - (DateTime.UtcNow - (state.Data.CollectionsTouched ?? DateTime.MinValue));
                    if (rest > TimeSpan.Zero)
                    {
                        await Task.Delay(rest, ct).ConfigureAwait(false);
                    }

                    await pictures.RunAsync(pairs, c, c.Rules(), Client(http, c), report, false, new Step(p => step.Report(0.4 + (p * 0.6))), ct).ConfigureAwait(false);
                }
            }
            else
            {
                // off before and not after: settings saved while this runs must count
                state.Data.NeedsFull = false;
                var ok = false;
                try
                {
                    await FullAsync(report, false, step, ct).ConfigureAwait(false);
                    ok = true;
                }
                finally
                {
                    state.Data.NeedsFull |= !ok;
                }
            }
        }
        catch (StashException e)
        {
            report.Error = e.Message;
            logger.LogWarning("Stash Playbill: {Message}", e.Message);
        }
        finally
        {
            Busy = string.Empty;
            report.Finished = DateTime.UtcNow;
            Remember(kind, report);
            report.All.Clear();
            _one.Release();
        }

        return report;
    }

    private void Remember(RunKind kind, Report report)
    {
        report.PickExamples();
        report.LeftOut = report.LeftOut.OrderByDescending(x => x.Value).Take(300).ToDictionary();
        switch (kind)
        {
            case RunKind.Preview:
                state.Data.LastPreview = report;
                break;
            case RunKind.Full:
                state.Data.LastFull = report;
                break;
            case RunKind.Collections:
                state.Data.LastCollections = report;
                break;
            case RunKind.Pictures:
                // saving settings and a button right after make two runs: the one that did nothing doesn't hide the other
                if (report.Filled.Count + report.Failed + report.Error.Length > 0 || state.Data.LastPictures is not { Failed: 0, Error: "" } last || DateTime.UtcNow - last.Started > TimeSpan.FromMinutes(5))
                {
                    state.Data.LastPictures = report;
                }

                break;
            default:
                state.Data.LastQuick = report;
                if (report.Changed + report.PeopleChanged > 0)
                {
                    state.Data.LastChange = report;
                }

                break;
        }

        state.Data.CollectionsDue |= kind is RunKind.Full or RunKind.Quick && report.Changed > 0;
        if (kind is RunKind.Collections or RunKind.Pictures)
        {
            state.SaveReport(report, report.Kind + ".json");
            state.Save();
            logger.LogInformation(
                "Stash Playbill {Kind}: {New} collections made, {Added} titles added to others, {Pictures} pictures filled, {Failed} failed",
                report.Kind,
                report.Collections.Count(x => x.New),
                report.Collections.Where(x => !x.New).Sum(x => x.Added),
                report.Filled.Values.Sum(),
                report.Failed);
            return;
        }

        if (kind != RunKind.Quick)
        {
            if (kind == RunKind.Preview)
            {
                state.SaveList(report.All);
            }

            state.SaveReport(report);
        }

        state.Save();
        if (report.Changed + report.PeopleChanged + report.Failed > 0 || kind != RunKind.Quick)
        {
            logger.LogInformation(
                "Stash Playbill {Kind}: {Linked} titles compared, {Changed} {Word}, {Failed} failed, {Missing} not in Stash, {NotReady} not ready",
                report.Kind,
                report.Linked,
                report.Changed,
                kind == RunKind.Preview ? "would change" : "changed",
                report.Failed,
                report.NotInStash,
                report.NotReady);
        }
    }

    /// <summary>Every title Playbill looks after, with its scene when that's ready.</summary>
    private async Task<(List<(BaseItem Item, StashScene Scene)> Pairs, string Stamp, List<StashScene> Scenes)> PairsAsync(PluginConfiguration c, RuleSet rules, StashClient stash, Report report, bool preview, IProgress<double> progress, CancellationToken ct)
    {
        var (items, matcher, _, stamp, scenes, _) = await LoadAsync(c, stash, report, preview, progress, ct).ConfigureAwait(false);
        return (items.Select(i => (Item: i, Scene: matcher.Find(i.Path, KnownId(i)))).Where(p => p.Scene is not null && Rules.IsReady(p.Scene, rules)).Select(p => (p.Item, p.Scene!)).ToList(), stamp, scenes);
    }

    private async Task<(List<BaseItem> Items, Matcher Matcher, List<string> Folders, string Stamp, List<StashScene> Scenes, List<Guid> Pending)> LoadAsync(PluginConfiguration c, StashClient stash, Report report, bool preview, IProgress<double> progress, CancellationToken ct)
    {
        // read the time first: what changes during this run is picked up by the next quick one
        var stamp = await stash.LatestChangeAsync(ct).ConfigureAwait(false);
        var scenes = await stash.AllAsync(progress, ct).ConfigureAwait(false);
        var matcher = new Matcher(scenes, c.Paths());

        // whoever was waiting for a look gets it now
        var pending = TakeSettled(TimeSpan.Zero, preview);
        var items = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = Kinds, Recursive = true, IsVirtualItem = false })
            .Where(i => !string.IsNullOrEmpty(i.Path) && i.ExtraType is null).DistinctBy(i => i.Id).ToList();
        var folders = Folders(c, matcher, items, report);
        items = items.Where(i => folders.Any(f => Matcher.Under(i.Path, f))).ToList();
        report.Titles = items.Count;
        return (items, matcher, folders, stamp, scenes, pending);
    }

    private async Task<(List<(BaseItem Item, StashScene Scene)> Pairs, string Stamp, List<StashScene> Scenes)> FullAsync(Report report, bool preview, IProgress<double> progress, CancellationToken ct)
    {
        var c = Config;
        var rules = c.Rules();
        var stash = Client(http, c);
        var (items, matcher, folders, stamp, scenes, pending) = await LoadAsync(c, stash, report, preview, new Step(p => progress.Report(p * 0.2)), ct).ConfigureAwait(false);
        var pairs = new List<(BaseItem Item, StashScene Scene)>();
        var done = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var scene = matcher.Find(item.Path, KnownId(item));
            if (scene is not null && Rules.IsReady(scene, rules))
            {
                pairs.Add((item, scene));
            }

            await OneAsync(item, scene, rules, c, stash, report, preview, ct).ConfigureAwait(false);
            progress.Report(0.2 + (0.8 * ++done / items.Count));
        }

        if (!preview)
        {
            state.Data.Watermark = stamp;
            state.Data.Folders = folders;
            state.Data.SeenPeople = [];
            state.Data.Seen = scenes.Where(s => string.CompareOrdinal(s.UpdatedAt, StampWindow.Earlier(stamp, Overlap)) > 0).ToDictionary(s => s.Id, s => s.UpdatedAt);
            state.Data.Pending.ExceptWith(pending);
        }

        if (c.PeopleInfo)
        {
            var info = await stash.PeopleAsync(null, null, ct).ConfigureAwait(false);
            await people.RunAsync(People.Names(pairs.Select(p => p.Scene), rules), info, rules, report, preview, ct).ConfigureAwait(false);
            book.Add(scenes, info, true);
        }
        else
        {
            book.Add(scenes, [], true);
        }

        return (pairs, stamp, scenes);
    }

    private async Task QuickAsync(Report report, CancellationToken ct)
    {
        var c = Config;
        var rules = c.Rules();
        var stash = Client(http, c);
        var map = c.Paths();
        var data = state.Data;

        // look back a little further than needed and skip what was seen: two changes can share one second
        var from = StampWindow.Earlier(data.Watermark, Overlap);
        var recent = await stash.ChangedSinceAsync(from, ct).ConfigureAwait(false);
        var todo = new Dictionary<Guid, (BaseItem Item, StashScene? Scene)>();
        foreach (var s in recent.Where(s => !data.Seen.TryGetValue(s.Id, out var seen) || seen != s.UpdatedAt))
        {
            foreach (var path in s.Paths.Select(map.ToJellyfin))
            {
                if (library.FindByPath(path, false) is { } item && Wants(item, data.Folders))
                {
                    todo[item.Id] = (item, s);
                }
            }
        }

        var settled = TakeSettled(Settle, false);
        foreach (var id in settled.Where(id => !todo.ContainsKey(id)))
        {
            if (library.GetItemById(id) is { } item && Wants(item, data.Folders))
            {
                todo[id] = (item, await stash.ByPathAsync(map.ToStash(item.Path), ct).ConfigureAwait(false));
            }
        }

        report.Titles = todo.Count;
        foreach (var (item, scene) in todo.Values)
        {
            ct.ThrowIfCancellationRequested();
            await OneAsync(item, scene, rules, c, stash, report, false, ct).ConfigureAwait(false);
        }

        // the performers of these titles, and the ones that were changed themselves
        var handled = todo.Values.Select(x => x.Scene).OfType<StashScene>().Where(s => Rules.IsReady(s, rules)).ToList();
        var info = new List<StashPerson>();
        if (c.PeopleInfo)
        {
            var names = People.Names(handled, rules);
            if (names.Count > 0)
            {
                info.AddRange(await stash.PeopleAsync(null, names.Values.Distinct().ToList(), ct).ConfigureAwait(false));
            }

            foreach (var p in (await stash.PeopleAsync(from, null, ct).ConfigureAwait(false)).Where(p => !data.SeenPeople.TryGetValue(p.Id, out var seen) || seen != p.UpdatedAt))
            {
                data.SeenPeople[p.Id] = p.UpdatedAt;
                if (info.All(x => x.Id != p.Id) && names.TryAdd(p.Name, p.Id))
                {
                    info.Add(p);
                }
            }

            await people.RunAsync(names, info, rules, report, false, ct).ConfigureAwait(false);
        }

        book.Add(handled, info, false);
        data.Watermark = recent.Aggregate(data.Watermark, (a, s) => StampWindow.Later(a, s.UpdatedAt));
        data.Seen = recent.ToDictionary(s => s.Id, s => s.UpdatedAt);
        data.Pending.ExceptWith(settled);
    }

    private static bool Wants(BaseItem item, IReadOnlyCollection<string> folders)
        => item is Video and not Trailer && item.ExtraType is null && !string.IsNullOrEmpty(item.Path) && folders.Any(f => Matcher.Under(item.Path, f));

    // Titles stay on the saved list until a run has really handled them, so a restart or a Stash that's down loses nothing.
    private List<Guid> TakeSettled(TimeSpan age, bool lookOnly)
    {
        var before = DateTime.UtcNow - age;
        if (!lookOnly)
        {
            foreach (var (id, at) in _fresh.ToArray())
            {
                if (at <= before && _fresh.TryRemove(new KeyValuePair<Guid, DateTime>(id, at)))
                {
                    state.Data.Pending.Add(id);
                }
            }
        }

        return [.. state.Data.Pending];
    }

    private List<string> Folders(PluginConfiguration c, Matcher matcher, List<BaseItem> items, Report report)
    {
        var all = library.GetVirtualFolders();
        var picked = c.Libraries.Length > 0
            ? all.Where(v => c.Libraries.Contains(v.ItemId, StringComparer.OrdinalIgnoreCase)).ToList()
            : all.Where(v => matcher.FoldersInUse(v.Locations, items.Select(i => i.Path)).Count > 0).ToList();
        report.Libraries = picked.Select(v => v.Name).ToList();
        return picked.SelectMany(v => v.Locations).Distinct().ToList();
    }

    private async Task OneAsync(BaseItem item, StashScene? scene, RuleSet rules, PluginConfiguration c, StashClient stash, Report report, bool preview, CancellationToken ct)
    {
        if (scene is null)
        {
            report.NotInStash++;
            Wait(report, item, "not in Stash yet");
            return;
        }

        if (!Rules.IsReady(scene, rules))
        {
            report.NotReady++;
            Wait(report, item, rules.Ready == ReadyWhen.Organized && !scene.Organized ? "not marked organized in Stash" : "Stash has no title, studio or performers for it yet");
            return;
        }

        report.Linked++;
        var want = Rules.Build(scene, rules);
        foreach (var l in want.LeftOut)
        {
            var key = $"{l.Name} ({l.Why.ToLowerInvariant().Replace('_', ' ')})";
            report.LeftOut[key] = report.LeftOut.GetValueOrDefault(key) + 1;
        }

        foreach (var p in scene.Performers.Where(p => p.Gender.Length == 0))
        {
            report.NoGender[p.Name] = report.NoGender.GetValueOrDefault(p.Name) + 1;
        }

        if (item.IsLocked)
        {
            report.Locked++;
            return;
        }

        try
        {
            var people = library.GetPeople(item);
            var changes = Compare.Changes(Read(item, people), want, rules.KeepDirectors);
            var print = string.Join('\n', changes.Select(x => x.Field + "=" + x.After));
            if (changes.Count > 0 && state.Data.Stuck.TryGetValue(item.Id, out var stuck) && stuck == print)
            {
                changes = [];
            }

            if (changes.Count == 0)
            {
                report.Same++;
            }
            else
            {
                report.Changed++;
                foreach (var change in changes)
                {
                    report.Fields[change.Field] = report.Fields.GetValueOrDefault(change.Field) + 1;
                }

                report.All.Add(new Example(want.Title ?? item.Name, Path.GetFileName(item.Path), changes));
            }

            if (preview)
            {
                return;
            }

            _own[item.Id] = 0;
            if (changes.Count > 0)
            {
                state.Log(item.Id.ToString("N"), item.Path, changes);
                await WriteAsync(item, scene, want, changes, people, rules, ct).ConfigureAwait(false);
                var left = Compare.Changes(Read(item, library.GetPeople(item)), want, rules.KeepDirectors);
                if (left.Count > 0)
                {
                    state.Data.Stuck[item.Id] = string.Join('\n', left.Select(x => x.Field + "=" + x.After));
                }
                else
                {
                    state.Data.Stuck.Remove(item.Id);
                }
            }

            report.Pictures += await PicturesAsync(item, scene, want, c, stash, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not (OperationCanceledException or StashException))
        {
            report.Failed++;
            logger.LogError(e, "Stash Playbill: couldn't update {File}", item.Path);
        }
        finally
        {
            _own.TryRemove(item.Id, out _);
        }
    }

    private static void Wait(Report report, BaseItem item, string why)
    {
        if (report.Waiting.Count < 500)
        {
            report.Waiting.Add(new Waiting(item.Path, why));
        }
    }

    private static Current Read(BaseItem item, IReadOnlyList<PersonInfo> people)
    {
        var locked = item.LockedFields.Select(f => f.ToString()).ToHashSet();
        if (item.IsLocked)
        {
            locked.Add("*");
        }

        return new Current
        {
            Title = item.Name,
            Code = item.OriginalTitle,
            Overview = item.Overview,
            Date = item.PremiereDate,
            Year = item.ProductionYear,
            Rating = item.CommunityRating,
            ContentRating = item.OfficialRating,
            Studios = item.Studios,
            Tags = item.Tags,
            Genres = item.Genres,
            People = people.Select(p => new CurrentPerson(p.Name, p.Type.ToString())).ToList(),
            Locked = locked,
        };
    }

    private async Task WriteAsync(BaseItem item, StashScene scene, Wanted want, IReadOnlyList<Change> changes, IReadOnlyList<PersonInfo> people, RuleSet rules, CancellationToken ct)
    {
        foreach (var field in changes.Select(c => c.Field))
        {
            switch (field)
            {
                case "title": item.Name = want.Title; break;
                case "code": item.OriginalTitle = want.Code; break;
                case "description": item.Overview = want.Overview; break;
                case "date":
                    item.PremiereDate = want.Date;
                    item.ProductionYear = want.Date!.Value.Year;
                    break;
                case "rating": item.CommunityRating = want.Rating; break;
                case "content rating": item.OfficialRating = want.ContentRating; break;
                case "studio": item.SetStudios(want.Studios!); break;
                case "tags": item.Tags = [.. want.Tags!]; break;
                case "genres": item.Genres = [.. want.Genres!]; break;
                case "people":
                    await library.UpdatePeopleAsync(item, PeopleFor(Read(item, people), want, people, rules), ct).ConfigureAwait(false);
                    break;
            }
        }

        item.SetProviderId(IdKey, scene.Id);
        await library.UpdateItemAsync(item, item.GetParent(), ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
    }

    private static List<PersonInfo> PeopleFor(Current now, Wanted want, IReadOnlyList<PersonInfo> people, RuleSet rules)
    {
        var list = new List<PersonInfo>();
        foreach (var p in Compare.PeopleAfter(now, want, rules.KeepDirectors))
        {
            var person = people.FirstOrDefault(x => x.Type.ToString() == p.Kind && string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase))
                ?? new PersonInfo { Name = p.Name, Type = Enum.Parse<PersonKind>(p.Kind) };
            var id = want.People?.FirstOrDefault(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase))?.StashId;
            if (!string.IsNullOrEmpty(id))
            {
                person.ProviderIds[IdKey] = id;
            }

            person.SortOrder = list.Count;
            list.Add(person);
        }

        return list;
    }

    // only empty places are filled, a picture that's there always stays
    private async Task<int> PicturesAsync(BaseItem item, StashScene scene, Wanted want, PluginConfiguration c, StashClient stash, CancellationToken ct)
    {
        var added = 0;
        var logo = scene.Studio is null ? string.Empty : StashClient.IsPlaceholder(scene.Studio.ImageUrl) ? scene.Studio.ParentImageUrl : scene.Studio.ImageUrl;
        if (c.FillBackdrop)
        {
            added += await FillAsync(item, ImageType.Backdrop, scene.Screenshot, stash, ct).ConfigureAwait(false);
        }

        if (c.FillLogo)
        {
            added += await FillAsync(item, ImageType.Logo, logo, stash, ct).ConfigureAwait(false);
        }

        if (c.FillPoster)
        {
            added += await FillAsync(item, ImageType.Primary, scene.Screenshot, stash, ct).ConfigureAwait(false);
        }

        if (c.FillPeople)
        {
            foreach (var p in want.People?.Where(p => !StashClient.IsPlaceholder(p.ImageUrl)) ?? [])
            {
                if (library.GetPerson(p.Name) is { } person)
                {
                    added += await FillAsync(person, ImageType.Primary, p.ImageUrl, stash, ct).ConfigureAwait(false);
                }
            }
        }

        return added;
    }

    private async Task<int> FillAsync(BaseItem item, ImageType type, string url, StashClient stash, CancellationToken ct)
    {
        if (item.HasImage(type, 0) || await stash.ImageAsync(url, ct).ConfigureAwait(false) is not { } image)
        {
            return 0;
        }

        using var stream = new MemoryStream(image.Bytes);
        await providers.SaveImage(item, stream, image.Mime, type, null, ct).ConfigureAwait(false);
        await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
        return 1;
    }

    // System.Progress reports on another thread, out of order
    private sealed class Step(Action<double> tell) : IProgress<double>
    {
        public void Report(double value) => tell(value);
    }
}
