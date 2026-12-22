using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Configuration;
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
public sealed class PlaybillController(SyncEngine engine, Pictures pictures, SyncState state, ILibraryManager library, IPluginManager plugins, IApplicationPaths paths, IHttpClientFactory http, ILogger<PlaybillController> logger) : ControllerBase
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

    /// <summary>For the pickers: studios, tags or performers by a part of their name.</summary>
    [HttpGet("Names")]
    public async Task<ActionResult> Names([FromQuery] string kind, [FromQuery] string q, CancellationToken ct)
    {
        try
        {
            return Answer(new { ok = true, names = await SyncEngine.Client(http, Plugin.Instance.Configuration).FindAsync(kind, q ?? string.Empty, 12, ct).ConfigureAwait(false) });
        }
        catch (StashException e)
        {
            return Answer(new { ok = false, text = e.Message });
        }
    }

    /// <summary>How many videos an own rule finds, before it's saved.</summary>
    [HttpPost("Try")]
    public async Task<ActionResult> Try([FromBody] OwnCollection rule, CancellationToken ct)
    {
        try
        {
            var (count, titles) = await SyncEngine.Client(http, Plugin.Instance.Configuration).TryAsync(rule.Rule(), ct).ConfigureAwait(false);
            return Answer(new { ok = true, count, titles });
        }
        catch (StashException e)
        {
            return Answer(new { ok = false, text = e.Message });
        }
    }

    /// <summary>Rules of the Auto Collections plugin that are about things in Stash. Only read, that plugin isn't changed.</summary>
    [HttpGet("AutoRules")]
    public async Task<ActionResult> AutoRules(CancellationToken ct)
    {
        var file = Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.AutoCollections.xml");
        var found = new List<OwnCollection>();
        try
        {
            var stash = SyncEngine.Client(http, Plugin.Instance.Configuration);
            foreach (var rule in System.IO.File.Exists(file) ? AutoCollections.Parse(await System.IO.File.ReadAllTextAsync(file, ct).ConfigureAwait(false)) : [])
            {
                var picks = new List<(string Kind, List<Pick> Picks)>();
                foreach (var part in rule.Parts)
                {
                    // the name itself, or else every name it's a part of: that's how the other plugin looks
                    var names = await stash.FindAsync(part.Kind, part.Text, 25, ct).ConfigureAwait(false);
                    var same = names.Where(n => string.Equals(n.Name, part.Text, StringComparison.OrdinalIgnoreCase)).ToList();
                    var use = same.Count > 0 ? same : names.Where(n => n.Name.Contains(part.Text, StringComparison.OrdinalIgnoreCase)).ToList();
                    picks.Add((part.Kind, use.Select(n => new Pick { Id = n.Id, Name = n.Name }).ToList()));
                }

                // two studios or so in one AND can't be said here, and a normal movie's rule has nothing in Stash
                if (picks.Count > 0 && picks.All(p => p.Picks.Count > 0) && picks.Select(p => p.Kind).Distinct().Count() == picks.Count)
                {
                    Pick[] Of(string kind) => picks.Where(p => p.Kind == kind).SelectMany(p => p.Picks).ToArray();
                    found.Add(new OwnCollection { Name = rule.Name, Studios = Of("studio"), Tags = Of("tag"), Performers = Of("performer") });
                }
            }

            return Answer(new { ok = true, rules = found });
        }
        catch (Exception e) when (e is StashException or IOException or UnauthorizedAccessException)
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

    /// <summary>Other pictures on every collection now, without waiting for its day.</summary>
    [HttpPost("Rotate")]
    public ActionResult Rotate() => Start(RunKind.Pictures, true);

    // the page asks Status for the progress
    private ActionResult Start(RunKind kind, bool change = false)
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
                await engine.RunAsync(kind, null, CancellationToken.None, change).ConfigureAwait(false);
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
