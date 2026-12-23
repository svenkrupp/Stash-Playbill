using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using StashPlaybill.Configuration;
using StashPlaybill.Core;
using StashPlaybill.Providers;
using StashPlaybill.Sync;

namespace StashPlaybill;

public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginName = "Stash Playbill";

    public Plugin(IApplicationPaths paths, IXmlSerializer xml, ILogger<Plugin> logger)
        : base(paths, xml)
    {
        Instance = this;
        if (!File.Exists(ConfigurationFilePath))
        {
            TakeOverSettings(Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.Stash.xml"), logger);
        }
    }

    public static Plugin Instance { get; private set; } = null!;

    public override string Name => PluginName;

    public override string Description => "Keeps Jellyfin the same as Stash, also when Jellyfin scanned a file before Stash knew it.";

    public override Guid Id => Guid.Parse("6f0b1f3e-6c0a-4a53-9b0e-3f6f5b2f7c41");

    public IEnumerable<PluginPageInfo> GetPages() =>
    [
        new PluginPageInfo { Name = Name, EmbeddedResourcePath = "StashPlaybill.Configuration.config.html" },
    ];

    // first start: address, key and paths from the older Stash plugin, so there's nothing to type again
    private void TakeOverSettings(string file, ILogger logger)
    {
        var c = Configuration;
        try
        {
            if (File.Exists(file))
            {
                var root = XDocument.Load(file).Root!;
                string Get(string name) => root.Element(name)?.Value.Trim() ?? string.Empty;
                c.StashUrl = StashClient.Clean(Get("StashEndpoint"));
                c.StashApiKey = Get("StashAPIKey");
                c.PathJellyfin = Get("PathPrefixJellyfin");
                c.PathStash = Get("PathPrefixStash");
                c.AddDisambiguation = Get("AddDisambiguation") == "true";
                c.TagStyle = Get("TagStyle") switch { "Genre" => TagStyle.Genres, "Disabled" => TagStyle.None, _ => TagStyle.Tags };
                logger.LogInformation("Stash Playbill: took the address and paths over from the older Stash plugin");
            }
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            logger.LogWarning("Stash Playbill: couldn't read the older plugin's settings: {Message}", e.Message);
        }

        SaveConfiguration();
    }
}

public sealed class Services : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        services.AddSingleton<SyncState>();
        services.AddSingleton<LinkBook>();
        services.AddSingleton<People>();
        services.AddSingleton<Collections>();
        services.AddSingleton<CollectionPictures>();
        services.AddSingleton<Pictures>();
        services.AddSingleton<SyncEngine>();
        services.AddSingleton<PickBook>();
        services.AddHttpContextAccessor();
        services.Configure<MvcOptions>(o => o.Filters.Add<PickFilter>());
        services.AddHostedService<SyncLoop>();
    }
}
