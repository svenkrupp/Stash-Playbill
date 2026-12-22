using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

/// <summary>Birthday, country, aliases and so on, on performers' own pages.</summary>
public sealed class People(ILibraryManager library, SyncState state, ILogger<People> logger)
{
    /// <summary>Who belongs to which name in Jellyfin. Two performers with the same name share one page: the one with the most titles gets it.</summary>
    public static Dictionary<string, string> Names(IEnumerable<StashScene> scenes, RuleSet rules)
        => scenes.SelectMany(s => Rules.Build(s, rules).People ?? []).Where(p => p.StashId.Length > 0)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.GroupBy(p => p.StashId).OrderByDescending(x => x.Count()).First().Key, StringComparer.OrdinalIgnoreCase);

    public async Task RunAsync(IReadOnlyDictionary<string, string> names, IReadOnlyCollection<StashPerson> info, RuleSet rules, Report report, bool preview, CancellationToken ct)
    {
        var byId = info.ToDictionary(p => p.Id);
        foreach (var (name, id) in names)
        {
            ct.ThrowIfCancellationRequested();
            if (!byId.TryGetValue(id, out var p) || library.GetPerson(name) is not { } person)
            {
                continue;
            }

            try
            {
                var changes = PersonRules.Changes(Read(person), p, rules);
                if (changes.Count == 0)
                {
                    continue;
                }

                report.PeopleChanged++;
                foreach (var c in changes)
                {
                    report.PeopleFields[c] = report.PeopleFields.GetValueOrDefault(c) + 1;
                }

                if (!preview)
                {
                    await WriteAsync(person, p, changes, rules, ct).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                report.Failed++;
                logger.LogError(e, "Stash Playbill: couldn't update {Name}", name);
            }
        }
    }

    private static CurrentPage Read(Person p)
    {
        var locked = p.LockedFields.Select(f => f.ToString()).ToHashSet();
        if (p.IsLocked)
        {
            locked.Add("*");
        }

        return new CurrentPage
        {
            Born = p.PremiereDate,
            Died = p.EndDate,
            Places = p.ProductionLocations,
            Aliases = p.OriginalTitle,
            Overview = p.Overview,
            Rating = p.CommunityRating,
            Tags = p.Tags,
            Genres = p.Genres,
            Locked = locked,
        };
    }

    private async Task WriteAsync(Person person, StashPerson p, IReadOnlyList<string> changes, RuleSet rules, CancellationToken ct)
    {
        state.Log(person.Id.ToString("N"), person.Name, changes.Select(c => new Change(c, Before(person, c), string.Empty)).ToList());
        foreach (var c in changes)
        {
            switch (c)
            {
                case "birthday":
                    person.PremiereDate = p.Born;
                    person.ProductionYear = p.Born!.Value.Year;
                    break;
                case "date of death": person.EndDate = p.Died; break;
                case "country": person.ProductionLocations = [p.Country]; break;
                case "aliases": person.OriginalTitle = PersonRules.Aliases(p); break;
                case "bio": person.Overview = p.Details; break;
                case "rating": person.CommunityRating = p.Rating100!.Value / 10f; break;
                case "tags": person.Tags = [.. PersonRules.Tags(p, rules)!]; break;
                case "genres": person.Genres = [.. PersonRules.Tags(p, rules)!]; break;
            }
        }

        person.SetProviderId(SyncEngine.IdKey, p.Id);
        await person.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, ct).ConfigureAwait(false);
    }

    private static string Before(Person p, string field) => field switch
    {
        "birthday" => p.PremiereDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        "date of death" => p.EndDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
        "country" => string.Join(", ", p.ProductionLocations),
        "aliases" => p.OriginalTitle ?? string.Empty,
        "bio" => p.Overview ?? string.Empty,
        "tags" => string.Join(", ", p.Tags),
        "genres" => string.Join(", ", p.Genres),
        _ => string.Empty,
    };
}
