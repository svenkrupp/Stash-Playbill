using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;
using StashPlaybill.Sync;

namespace StashPlaybill.Providers;

/// <summary>
/// Answers Jellyfin's own scan and "Refresh metadata". The regular check would get there too, this is just quicker.
/// Used only in libraries where "Stash Playbill" is ticked as a metadata downloader.
/// </summary>
public sealed class Scenes(IHttpClientFactory http, ILogger<Scenes> logger) : IRemoteMetadataProvider<Movie, MovieInfo>
{
    public string Name => Plugin.PluginName;

    public async Task<MetadataResult<Movie>> GetMetadata(MovieInfo info, CancellationToken cancellationToken)
    {
        var result = new MetadataResult<Movie>();
        var c = Plugin.Instance.Configuration;
        if (!c.Enabled || string.IsNullOrEmpty(info.Path))
        {
            return result;
        }

        try
        {
            var scene = await SyncEngine.Client(http, c).ByPathAsync(c.Paths().ToStash(info.Path), cancellationToken).ConfigureAwait(false);
            var rules = c.Rules();
            if (scene is null || !Rules.IsReady(scene, rules))
            {
                // "nothing found" and not an empty title: the title stays as it is until Stash has it
                return result;
            }

            var want = Rules.Build(scene, rules);
            var movie = new Movie
            {
                Name = want.Title,
                OriginalTitle = want.Code,
                Overview = want.Overview,
                PremiereDate = want.Date,
                ProductionYear = want.Date?.Year,
                CommunityRating = want.Rating,
                OfficialRating = want.ContentRating,
                Tags = [.. want.Tags ?? []],
                Genres = [.. want.Genres ?? []],
            };
            movie.SetStudios(want.Studios ?? []);
            movie.SetProviderId(SyncEngine.IdKey, scene.Id);
            foreach (var p in want.People ?? [])
            {
                var person = new PersonInfo { Name = p.Name, Type = p.IsDirector ? PersonKind.Director : PersonKind.Actor };
                if (p.StashId.Length > 0)
                {
                    person.ProviderIds[SyncEngine.IdKey] = p.StashId;
                }

                result.AddPerson(person);
            }

            result.Item = movie;
            result.HasMetadata = true;
        }
        catch (StashException e)
        {
            logger.LogWarning("Stash Playbill: {Message}", e.Message);
        }

        return result;
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(MovieInfo searchInfo, CancellationToken cancellationToken)
        => Task.FromResult(Enumerable.Empty<RemoteSearchResult>());

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
}

/// <summary>The scene id in "Edit metadata", and the link to Stash on the page.</summary>
public sealed class SceneId : IExternalId
{
    public string ProviderName => Plugin.PluginName;

    public string Key => SyncEngine.IdKey;

    public ExternalIdMediaType? Type => null;

    public bool Supports(IHasProviderIds item) => item is Video or Person;
}

public sealed class SceneLink : IExternalUrlProvider
{
    public string Name => Plugin.PluginName;

    public IEnumerable<string> GetExternalUrls(BaseItem item)
    {
        if (item is Video or Person && item.TryGetProviderId(SyncEngine.IdKey, out var id))
        {
            yield return $"{StashClient.Clean(Plugin.Instance.Configuration.StashUrl)}/{(item is Person ? "performers" : "scenes")}/{id}";
        }
    }
}
