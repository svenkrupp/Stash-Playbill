using System;
using System.Collections.Generic;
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
        void Saved(object? sender, MediaBrowser.Model.Plugins.BasePluginConfiguration e)
        {
            state.Data.NeedsFull = true;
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
                    try
                    {
                        await engine.RunAsync(RunKind.Quick, null, stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        logger.LogError(e, "Stash Playbill: the quick check stopped");
                    }
                }

                await wake.WaitAsync(TimeSpan.FromMinutes(Math.Clamp(c.EveryMinutes, 1, 1440)), stoppingToken).ConfigureAwait(false);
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
}

/// <summary>Once a day everything gets compared, for what the quick check can't see (moved files, a renamed studio…).</summary>
public sealed class FullCheckTask(SyncEngine engine) : IScheduledTask
{
    public string Name => "Compare everything with Stash";

    public string Key => "StashPlaybillFullCheck";

    public string Description => "Makes every title the same as in Stash. Does nothing while \"Keep Jellyfin the same as Stash\" is off.";

    public string Category => Plugin.PluginName;

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (Plugin.Instance.Configuration.Enabled)
        {
            var report = await engine.RunAsync(RunKind.Full, progress, cancellationToken).ConfigureAwait(false);
            if (report.Error.Length > 0)
            {
                throw new InvalidOperationException(report.Error);
            }
        }
    }

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        => [new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(5).Ticks }];
}
