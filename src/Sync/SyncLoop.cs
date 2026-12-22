using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace StashPlaybill.Sync;

/// <summary>The quick check every few minutes: what changed in Stash, and what's new in Jellyfin.</summary>
public sealed class SyncLoop(SyncEngine engine, SyncState state, ILibraryManager library, ILogger<SyncLoop> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // a picture or a manual edit is no reason to look again; new info from a scan is
        void Changed(object? sender, ItemChangeEventArgs e)
        {
            if ((e.UpdateReason & (ItemUpdateType.MetadataDownload | ItemUpdateType.MetadataImport)) != 0)
            {
                engine.Noticed(e.Item);
            }
        }

        void Added(object? sender, ItemChangeEventArgs e) => engine.Noticed(e.Item);

        // new settings can change every title, so the next look is a full one and it starts right away
        using var wake = new SemaphoreSlim(0, 1);
        var asked = false;
        void Saved(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
        {
            state.Data.NeedsFull = true;
            asked = true;
            if (wake.CurrentCount == 0)
            {
                wake.Release();
            }
        }

        Plugin.Instance.ConfigurationChanged += Saved;
        library.ItemAdded += Added;
        library.ItemUpdated += Changed;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            while (true)
            {
                var c = Plugin.Instance.Configuration;
                if (c.Enabled)
                {
                    await TryAsync(RunKind.Quick, stoppingToken).ConfigureAwait(false);
                }

                // collections follow within the hour, a big round of changes in Stash counts as one
                var now = asked;
                asked = false;
                var last = state.Data.LastCollections?.Finished ?? DateTime.MinValue;
                var made = false;
                if (c.MakeCollections && (now || (state.Data.CollectionsDue && DateTime.UtcNow - last > TimeSpan.FromHours(1))))
                {
                    await TryAsync(RunKind.Collections, stoppingToken).ConfigureAwait(false);
                    made = state.Data.LastCollections?.Collections.Any(x => x.New) == true;
                }

                // a second look, a few minutes after collections were made or got titles
                var again = state.Data.CollectionsTouched is { } touched && DateTime.UtcNow - touched > TimeSpan.FromMinutes(2);
                if (again)
                {
                    state.Data.CollectionsTouched = null;
                }

                if (c.MorePictures && (now || made || again))
                {
                    await TryAsync(RunKind.Pictures, stoppingToken).ConfigureAwait(false);
                }

                await wake.WaitAsync(engine.HasFresh ? TimeSpan.FromSeconds(65) : TimeSpan.FromMinutes(Math.Clamp(c.EveryMinutes, 1, 1440)), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Jellyfin is stopping
        }
        finally
        {
            Plugin.Instance.ConfigurationChanged -= Saved;
            library.ItemAdded -= Added;
            library.ItemUpdated -= Changed;
        }
    }

    private async Task TryAsync(RunKind kind, CancellationToken ct)
    {
        try
        {
            await engine.RunAsync(kind, null, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Stash Playbill: the {Kind} check stopped", kind);
        }
    }
}

public abstract class PlaybillTask(SyncEngine engine) : IScheduledTask
{
    public abstract string Name { get; }

    public abstract string Key { get; }

    public abstract string Description { get; }

    public string Category => Plugin.PluginName;

    protected abstract RunKind Kind { get; }

    protected abstract bool On { get; }

    protected abstract TimeSpan At { get; }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (On)
        {
            var report = await engine.RunAsync(Kind, progress, cancellationToken).ConfigureAwait(false);
            if (report.Error.Length > 0)
            {
                throw new InvalidOperationException(report.Error);
            }
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        => [new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = At.Ticks }];
}

/// <summary>Once a day everything gets compared, for what the quick check can't see (moved files, a renamed studio…).</summary>
public sealed class FullCheckTask(SyncEngine engine) : PlaybillTask(engine)
{
    public override string Name => "Compare everything with Stash";

    public override string Key => "StashPlaybillFullCheck";

    public override string Description => "Makes every title the same as in Stash. Does nothing while \"Keep Jellyfin the same as Stash\" is off.";

    protected override RunKind Kind => RunKind.Full;

    protected override bool On => Plugin.Instance.Configuration.Enabled;

    protected override TimeSpan At => TimeSpan.FromHours(5);
}

public sealed class CollectionsTask(SyncEngine engine) : PlaybillTask(engine)
{
    public override string Name => "Update collections";

    public override string Key => "StashPlaybillCollections";

    public override string Description => "Collections from studios, networks and performers. Does nothing while collections are off in Stash Playbill.";

    protected override RunKind Kind => RunKind.Collections;

    protected override bool On => Plugin.Instance.Configuration.MakeCollections;

    protected override TimeSpan At => TimeSpan.FromMinutes(330);
}

public sealed class PicturesTask(SyncEngine engine) : PlaybillTask(engine)
{
    public override string Name => "Fill in missing pictures";

    public override string Key => "StashPlaybillPictures";

    public override string Description => "Collections, studios and performers. Does nothing while those pictures are off in Stash Playbill.";

    protected override RunKind Kind => RunKind.Pictures;

    protected override bool On => Plugin.Instance.Configuration.MorePictures;

    protected override TimeSpan At => TimeSpan.FromHours(6);
}
