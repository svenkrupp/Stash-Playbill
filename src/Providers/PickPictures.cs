using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Providers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;
using StashPlaybill.Sync;

namespace StashPlaybill.Providers;

/// <summary>Hands out addresses for pictures that can be picked, and gets the picture behind one.</summary>
public sealed class PickBook(ILibraryManager library, IHttpClientFactory http)
{
    public const string Route = "/StashPlaybill/Picture/";
    private const int ShownWidth = 600;

    // new every start: an address is only good for the page it was made for
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    /// <summary>A picture in Stash. Only the path is kept, so neither Stash's address nor its key gets into a page.</summary>
    public string FromStash(string start, ImageType type, string url)
        => start + Route + PictureTicket.Make(_key, $"{type}|stash|{(Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.PathAndQuery : url)}");

    /// <summary>The picture another title already has in Jellyfin.</summary>
    public string FromItem(string start, ImageType type, BaseItem item, ImageType its)
        => start + Route + PictureTicket.Make(_key, $"{type}|item|{item.Id.ToString("N", CultureInfo.InvariantCulture)}|{its}");

    /// <summary>The picture itself. Small = to look at, otherwise exactly as it is.</summary>
    public async Task<StashImage?> ReadAsync(string? ticket, bool small, CancellationToken ct)
    {
        if (!Plugin.Instance.Configuration.PickPictures || PictureTicket.Read(_key, ticket) is not { } what)
        {
            return null;
        }

        StashImage? image = null;
        var parts = what.Split('|', 3);
        if (parts[1] == "stash")
        {
            image = await SyncEngine.Client(http, Plugin.Instance.Configuration).ImageAsync(parts[2], ct).ConfigureAwait(false);
        }
        else
        {
            var from = parts[2].Split('|');
            if (library.GetItemById(Guid.Parse(from[0])) is { } item && Pictures.Local(item, Enum.Parse<ImageType>(from[1])) is { } file)
            {
                image = new StashImage(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false), MimeTypes.GetMimeType(file));
            }
        }

        // logos are see-through, a jpg can't be
        return image is null || !small || parts[0] == nameof(ImageType.Logo) || image.Mime.Contains("svg", StringComparison.OrdinalIgnoreCase)
            ? image : Drawing.Shrink(image.Bytes, ShownWidth) ?? image;
    }
}

/// <summary>
/// Pictures to choose from under Edit images > search. Only answers when an administrator is looking there: Jellyfin asks
/// the same question by itself during a scan, and then it would fill places on its own.
/// </summary>
public sealed class PickPictures(PickBook book, IHttpContextAccessor context, ILibraryManager library, IHttpClientFactory http, ILogger<PickPictures> logger) : IRemoteImageProvider
{
    private const int Most = 300;

    public string Name => Plugin.PluginName;

    public bool Supports(BaseItem item)
        => Plugin.Instance.Configuration.PickPictures && (item is BoxSet || (item is Video or Person && SyncEngine.KnownId(item) is not null));

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => item switch
    {
        BoxSet => [ImageType.Primary, ImageType.Backdrop, ImageType.Logo],
        Person => [ImageType.Primary, ImageType.Backdrop],
        _ => PosterBeside(item) ? [ImageType.Backdrop, ImageType.Thumb, ImageType.Logo] : [ImageType.Primary, ImageType.Backdrop, ImageType.Thumb, ImageType.Logo],
    };

    public async Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        if (context.HttpContext is not { } now || now.Request.Path.Value?.TrimEnd('/').EndsWith("/RemoteImages", StringComparison.OrdinalIgnoreCase) != true || !now.User.IsInRole("Administrator"))
        {
            return [];
        }

        var start = now.Request.PathBase.Value ?? string.Empty;
        try
        {
            return item switch
            {
                BoxSet set => OfCollection(set, start),
                Person => await OfPersonAsync(item, start, cancellationToken).ConfigureAwait(false),
                _ => await OfTitleAsync(item, start, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (StashException e)
        {
            logger.LogWarning("Stash Playbill: no pictures to pick from: {Message}", e.Message);
            return [];
        }
    }

    // Jellyfin gets picked ones through PickFilter and automatic ones never come from here
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    /// <summary>A poster next to the video comes back with every scan, so another one wouldn't stay.</summary>
    private static bool PosterBeside(BaseItem item)
        => Pictures.Local(item, ImageType.Primary) is { } poster && !string.IsNullOrEmpty(item.Path) && Path.GetDirectoryName(poster) == Path.GetDirectoryName(item.Path);

    private async Task<List<RemoteImageInfo>> OfTitleAsync(BaseItem item, string start, CancellationToken ct)
    {
        var c = Plugin.Instance.Configuration;
        var list = new List<RemoteImageInfo>();
        if (SyncEngine.KnownId(item) is not { } id || await SyncEngine.Client(http, c).ByIdAsync(id, ct).ConfigureAwait(false) is not { } scene)
        {
            return list;
        }

        void Add(ImageType type, string url)
        {
            if (!StashClient.IsPlaceholder(url))
            {
                list.Add(Info(type, book.FromStash(start, type, url)));
            }
        }

        if (!PosterBeside(item))
        {
            foreach (var p in Rules.Build(scene, c.Rules()).People ?? [])
            {
                Add(ImageType.Primary, p.ImageUrl);
            }

            Add(ImageType.Primary, scene.Screenshot);
        }

        Add(ImageType.Backdrop, scene.Screenshot);
        Add(ImageType.Thumb, scene.Screenshot);
        if (scene.Studio is { } studio)
        {
            Add(ImageType.Logo, studio.ImageUrl);
            Add(ImageType.Logo, studio.ParentImageUrl);
        }

        return list;
    }

    private async Task<List<RemoteImageInfo>> OfPersonAsync(BaseItem person, string start, CancellationToken ct)
    {
        var list = new List<RemoteImageInfo>();
        if (SyncEngine.KnownId(person) is { } id)
        {
            var photo = await SyncEngine.Client(http, Plugin.Instance.Configuration).PerformerImageAsync(id, ct).ConfigureAwait(false);
            if (!StashClient.IsPlaceholder(photo))
            {
                list.Add(Info(ImageType.Primary, book.FromStash(start, ImageType.Primary, photo)));
            }
        }

        var titles = library.GetItemList(new InternalItemsQuery
        {
            PersonIds = [person.Id],
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Video],
            Recursive = true,
            Limit = Most,
            OrderBy = [(ItemSortBy.CommunityRating, SortOrder.Descending), (ItemSortBy.SortName, SortOrder.Ascending)],
        });
        list.AddRange(OfTitles(titles, start));
        return list;
    }

    private List<RemoteImageInfo> OfCollection(BoxSet set, string start)
    {
        // a collection of normal movies has nothing from Stash
        var titles = set.GetLinkedChildren().DistinctBy(m => m.Id).Where(m => SyncEngine.KnownId(m) is not null)
            .OrderByDescending(m => m.CommunityRating ?? 0).ThenBy(m => m.SortName, StringComparer.OrdinalIgnoreCase).ToList();
        var list = OfTitles(titles.Take(Most), start);

        // every studio's logo once, the one with the most titles first
        list.AddRange(titles.Where(t => t.HasImage(ImageType.Logo, 0)).GroupBy(t => string.Join('|', t.Studios.Order(StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Take(60)
            .Select(g => g.FirstOrDefault(t => Pictures.Local(t, ImageType.Logo) is not null)).OfType<BaseItem>()
            .Select(t => Info(ImageType.Logo, book.FromItem(start, ImageType.Logo, t, ImageType.Logo), t.GetImageInfo(ImageType.Logo, 0))));
        return list;
    }

    private List<RemoteImageInfo> OfTitles(IEnumerable<BaseItem> titles, string start)
    {
        var list = new List<RemoteImageInfo>();
        foreach (var t in titles)
        {
            if (Pictures.Local(t, ImageType.Primary) is not null)
            {
                list.Add(Info(ImageType.Primary, book.FromItem(start, ImageType.Primary, t, ImageType.Primary), t.GetImageInfo(ImageType.Primary, 0)));
            }

            if (Pictures.RealBackdrop(t) is not null)
            {
                list.Add(Info(ImageType.Backdrop, book.FromItem(start, ImageType.Backdrop, t, ImageType.Backdrop), t.GetImageInfo(ImageType.Backdrop, 0)));
            }
        }

        return list;
    }

    private static RemoteImageInfo Info(ImageType type, string url, ItemImageInfo? size = null) => new()
    {
        ProviderName = Plugin.PluginName,
        Type = type,
        Url = url,
        ThumbnailUrl = url,
        Width = size is { Width: > 0 } ? size.Width : null,
        Height = size is { Height: > 0 } ? size.Height : null,
    };
}

/// <summary>
/// Picking one: Jellyfin would download the address itself, but it has no login for Stash and may not reach itself under the
/// name in the browser. For addresses from here the picture is saved directly. Jellyfin checked the login before this runs.
/// </summary>
public sealed class PickFilter(PickBook book, ILibraryManager library, IProviderManager providers, ILogger<PickFilter> logger) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "RemoteImage", ActionName: "DownloadRemoteImage" }
            || Given(context, "imageUrl") is not string url
            || url.IndexOf(PickBook.Route, StringComparison.OrdinalIgnoreCase) is not (>= 0 and var at))
        {
            await next().ConfigureAwait(false);
            return;
        }

        var ct = context.HttpContext.RequestAborted;
        try
        {
            if (Given(context, "itemId") is not Guid id || Given(context, "type") is not ImageType type
                || library.GetItemById(id) is not { } item || await book.ReadAsync(url[(at + PickBook.Route.Length)..], false, ct).ConfigureAwait(false) is not { } image)
            {
                context.Result = new NotFoundResult();
                return;
            }

            using var stream = new MemoryStream(image.Bytes);
            await providers.SaveImage(item, stream, image.Mime, type, null, ct).ConfigureAwait(false);
            await item.UpdateToRepositoryAsync(ItemUpdateType.ImageUpdate, ct).ConfigureAwait(false);
            logger.LogInformation("Stash Playbill: {Type} picked for {Name}", type, item.Name);
            context.Result = new NoContentResult();
        }
        catch (StashException e)
        {
            logger.LogWarning("Stash Playbill: couldn't get the picked picture: {Message}", e.Message);
            context.Result = new StatusCodeResult(StatusCodes.Status502BadGateway);
        }
    }

    private static object? Given(ActionExecutingContext context, string name) => context.ActionArguments.TryGetValue(name, out var value) ? value : null;
}
