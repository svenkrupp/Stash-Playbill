using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

/// <summary>Website and StashDB addresses per scene and performer. Kept beside Jellyfin, so no title has to be rewritten for them.</summary>
public sealed class LinkBook
{
    private readonly string _file;
    private readonly ILogger<LinkBook> _logger;
    private volatile Dictionary<string, StashLinks> _links = [];

    public LinkBook(IApplicationPaths paths, ILogger<LinkBook> logger)
    {
        _logger = logger;
        _file = Path.Combine(paths.DataPath, "stash-playbill", "links.json");
        try
        {
            if (File.Exists(_file))
            {
                _links = JsonSerializer.Deserialize<Dictionary<string, StashLinks>>(File.ReadAllText(_file)) ?? [];
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Stash Playbill: no links until the next full check ({Message})", e.Message);
        }
    }

    /// <summary>Adds what's new. With all = true it replaces everything, so deleted scenes go too.</summary>
    public void Add(IEnumerable<StashScene> scenes, IEnumerable<StashPerson> people, bool all)
    {
        var links = all ? [] : new Dictionary<string, StashLinks>(_links);
        var changed = all;
        foreach (var (key, value) in scenes.Select(s => ("scenes/" + s.Id, s.Links)).Concat(people.Select(p => ("performers/" + p.Id, p.Links))))
        {
            if (value.Website.Length + value.StashDb.Length > 0 && !(links.TryGetValue(key, out var old) && old == value))
            {
                links[key] = value;
                changed = true;
            }
        }

        if (!changed)
        {
            return;
        }

        _links = links;
        try
        {
            File.WriteAllText(_file, JsonSerializer.Serialize(links));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Stash Playbill: couldn't write links.json: {Message}", e.Message);
        }
    }

    /// <summary>"scenes/12", "performers/3" or "studios/7": the page in Stash. Null = not from Stash.</summary>
    public static string? Page(BaseItem item) => item switch
    {
        BoxSet => item.ProviderIds.TryGetValue(SyncEngine.IdKey, out var page) && page.Contains('/', StringComparison.Ordinal) ? page : null,
        Person => SyncEngine.KnownId(item) is { } id ? "performers/" + id : null,
        Video => SyncEngine.KnownId(item) is { } id ? "scenes/" + id : null,
        _ => null,
    };

    public StashLinks? Of(BaseItem item) => Page(item) is { } page && _links.TryGetValue(page, out var l) ? l : null;
}

public sealed class StashPageLink : IExternalUrlProvider
{
    public string Name => "Stash";

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (LinkBook.Page(item) is { } page)
        {
            yield return $"{StashClient.Clean(Plugin.Instance.Configuration.StashUrl)}/{page}";
        }
    }
}

public sealed class StashDbLink(LinkBook book) : IExternalUrlProvider
{
    public string Name => "StashDB";

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (book.Of(item) is { StashDb.Length: > 0 } l)
        {
            yield return $"https://stashdb.org/{(item is Person ? "performers" : "scenes")}/{l.StashDb}";
        }
    }
}

public sealed class WebsiteLink(LinkBook book) : IExternalUrlProvider
{
    public string Name => "Website";

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (book.Of(item) is { Website.Length: > 0 } l)
        {
            yield return l.Website;
        }
    }
}
