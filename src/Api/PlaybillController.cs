using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using StashPlaybill.Configuration;
using StashPlaybill.Core;
using StashPlaybill.Sync;

namespace StashPlaybill.Api;

/// <summary>What the settings page uses. Administrators only.</summary>
[ApiController]
[Route("StashPlaybill")]
[Authorize(Policy = Policies.RequiresElevation)]
public sealed class PlaybillController(SyncEngine engine, Pictures pictures, SyncState state, ILibraryManager library, IPluginManager plugins, IHttpClientFactory http, ILogger<PlaybillController> logger) : ControllerBase
{
    // the same spelling whatever Jellyfin's own setting is
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [HttpGet("Status")]
    public ActionResult Status() => Answer(new
    {
        version = Plugin.Instance.Version.ToString(),
        busy = engine.Busy,
        asked = engine.Asked,
        progress = engine.Progress,
        pending = engine.PendingCount,
        folder = state.Folder,
        olderPlugin = plugins.Plugins.Any(p => p.Name.StartsWith("Stash", StringComparison.Ordinal) && p.Name != Plugin.PluginName && p.Instance is not null),
        libraries = library.GetVirtualFolders().Select(v => new { id = v.ItemId, name = v.Name, type = v.CollectionType?.ToString() ?? string.Empty }),
        full = state.Data.LastFull,
        quick = state.Data.LastQuick,
        change = state.Data.LastChange,
        preview = state.Data.LastPreview,
        collections = state.Data.LastCollections,
        pictures = state.Data.LastPictures,
    });

    [HttpPost("Test")]
    public async Task<ActionResult> Test([FromBody] Address address, CancellationToken ct)
    {
        try
        {
            var (version, scenes) = await SyncEngine.Client(http, new PluginConfiguration { StashUrl = address.Url, StashApiKey = address.Key }).TestAsync(ct).ConfigureAwait(false);
            return Answer(new { ok = true, text = $"Connected to Stash {version}, {scenes} scenes." });
        }
        catch (StashException e)
        {
            return Answer(new { ok = false, text = e.Message });
        }
    }

    [HttpPost("Preview")]
    public ActionResult Preview() => Start(RunKind.Preview);

    [HttpPost("Run")]
    public ActionResult Run() => Start(RunKind.Full);

    /// <summary>Makes the card of every studio from Stash again.</summary>
    [HttpPost("Redraw")]
    public ActionResult Redraw()
    {
        pictures.RedrawStudios = true;
        return Start(RunKind.Pictures);
    }

    // the page asks Status for the progress
    private ActionResult Start(RunKind kind)
    {
        // saving settings starts a check by itself, so "busy" is normal here: this one goes after it
        if (!engine.Ask(kind == RunKind.Preview ? "preview" : "run"))
        {
            return Answer(new { ok = false, text = "One is waiting or running already." });
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await engine.RunAsync(kind, null, CancellationToken.None).ConfigureAwait(false);
                if (kind == RunKind.Full && Plugin.Instance.Configuration.MakeCollections)
                {
                    await engine.RunAsync(RunKind.Collections, null, CancellationToken.None).ConfigureAwait(false);
                }

                if (kind == RunKind.Full && Plugin.Instance.Configuration.MorePictures)
                {
                    await engine.RunAsync(RunKind.Pictures, null, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "Stash Playbill: the check stopped");
            }
            finally
            {
                engine.Answered();
            }
        });
        return Answer(new { ok = true });
    }

    private static JsonResult Answer(object value) => new(value, Json);

    public sealed record Address(string Url, string Key);
}
