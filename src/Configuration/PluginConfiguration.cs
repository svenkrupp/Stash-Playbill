using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Plugins;
using StashPlaybill.Core;

namespace StashPlaybill.Configuration;

public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether Playbill changes anything by itself. Off until the preview looks right.</summary>
    public bool Enabled { get; set; }

    public string StashUrl { get; set; } = "http://localhost:9999";

    public string StashApiKey { get; set; } = string.Empty;

    public string PathJellyfin { get; set; } = string.Empty;

    public string PathStash { get; set; } = string.Empty;

    public int EveryMinutes { get; set; } = 5;

    /// <summary>Gets or sets the ids of the libraries to look after. Empty = every library with files Stash knows.</summary>
    public string[] Libraries { get; set; } = [];

    public ReadyWhen ReadyWhen { get; set; } = ReadyWhen.HasInfo;

    public StudioStyle StudioStyle { get; set; } = StudioStyle.Both;

    public TagStyle TagStyle { get; set; } = TagStyle.Tags;

    public string HideTags { get; set; } = string.Empty;

    public bool HideMen { get; set; } = true;

    public bool HideTransMen { get; set; }

    public bool HideDirectors { get; set; } = true;

    public string HidePeople { get; set; } = string.Empty;

    public string AlwaysShowPeople { get; set; } = string.Empty;

    public bool AddDisambiguation { get; set; }

    public string ContentRating { get; set; } = "XXX";

    public bool FillBackdrop { get; set; } = true;

    public bool FillLogo { get; set; } = true;

    public bool FillPoster { get; set; }

    public bool FillPeople { get; set; } = true;

    public RuleSet Rules()
    {
        var genders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (HideMen)
        {
            genders.Add("MALE");
        }

        if (HideTransMen)
        {
            genders.Add("TRANSGENDER_MALE");
        }

        return new RuleSet
        {
            Ready = ReadyWhen,
            Studios = StudioStyle,
            Tags = TagStyle,
            HiddenTags = RuleSet.Names(HideTags),
            HiddenGenders = genders,
            KeepDirectors = !HideDirectors,
            HiddenPeople = RuleSet.Names(HidePeople),
            AlwaysShownPeople = RuleSet.Names(AlwaysShowPeople),
            AddDisambiguation = AddDisambiguation,
            ContentRating = ContentRating ?? string.Empty,
        };
    }

    public PathMap Paths() => new(PathJellyfin ?? string.Empty, PathStash ?? string.Empty);
}
