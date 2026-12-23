using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.Plugins;
using StashPlaybill.Core;

namespace StashPlaybill.Configuration;

/// <summary>Something picked from Stash. The name is only for the page, the id is what counts.</summary>
public class Pick
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}

public class OwnCollection
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Pick[] Studios { get; set; } = [];

    public Pick[] Tags { get; set; } = [];

    public bool AllTags { get; set; }

    public Pick[] Performers { get; set; } = [];

    public bool AllPerformers { get; set; }

    public Pick[] NotTags { get; set; } = [];

    public OwnRule Rule() => new()
    {
        Id = Id ?? string.Empty,
        Name = Name ?? string.Empty,
        Studios = Ids(Studios),
        Tags = Ids(Tags),
        AllTags = AllTags,
        Performers = Ids(Performers),
        AllPerformers = AllPerformers,
        NotTags = Ids(NotTags),
    };

    private static List<string> Ids(Pick[]? picks) => (picks ?? []).Select(p => p.Id).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
}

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

    /// <summary>Gets or sets a value indicating whether birthday, country, aliases and tags go on performers' pages.</summary>
    public bool PeopleInfo { get; set; } = true;

    public bool AddDisambiguation { get; set; }

    public string ContentRating { get; set; } = "XXX";

    public bool FillBackdrop { get; set; } = true;

    public bool FillLogo { get; set; } = true;

    public bool FillPoster { get; set; }

    public bool FillPeople { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether collections are made and kept up to date.</summary>
    public bool MakeCollections { get; set; }

    public bool StudioCollections { get; set; } = true;

    /// <summary>Gets or sets how many titles a studio needs. 0 = any.</summary>
    public int StudioMin { get; set; } = 50;

    public bool NetworkCollections { get; set; } = true;

    public int NetworkMin { get; set; } = 50;

    public bool PerformerCollections { get; set; } = true;

    public int PerformerMin { get; set; } = 10;

    public OwnCollection[] OwnCollections { get; set; } = [];

    public string SkipCollections { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether collections, studios and people get pictures too.</summary>
    public bool MorePictures { get; set; }

    public bool PicCollectionPoster { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a performer's collection has the performer's photo as its poster.</summary>
    public bool PerformerPoster { get; set; }

    public bool PicCollectionBackdrop { get; set; } = true;

    public bool PicCollectionLogo { get; set; } = true;

    public bool PicStudio { get; set; } = true;

    public CardBackground CardBackground { get; set; } = CardBackground.Video;

    public CardGlow CardGlow { get; set; } = CardGlow.Soft;

    public bool PicPersonBackdrop { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether normal movies' collections and actors are filled too.</summary>
    public bool PicEverything { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether collections get more backdrops and other pictures every so many days.</summary>
    public bool RotatePictures { get; set; }

    public bool RotatePoster { get; set; } = true;

    public int StudioBackdrops { get; set; } = 3;

    /// <summary>Gets or sets after how many days a studio's collection gets other pictures. 0 = never.</summary>
    public int StudioDays { get; set; } = 7;

    public int NetworkBackdrops { get; set; } = 3;

    public int NetworkDays { get; set; } = 7;

    public int PerformerBackdrops { get; set; } = 3;

    public int PerformerDays { get; set; } = 7;

    public int OwnBackdrops { get; set; } = 3;

    public int OwnDays { get; set; } = 7;

    /// <summary>Gets or sets a value indicating whether Edit images can search pictures from Stash.</summary>
    public bool PickPictures { get; set; }

    public IReadOnlyList<OwnRule> OwnRules() => (OwnCollections ?? []).Select(o => o.Rule()).ToList();

    public CollectionRules Collections() => new()
    {
        Studios = StudioCollections,
        StudioMin = StudioMin,
        Networks = NetworkCollections,
        NetworkMin = NetworkMin,
        Performers = PerformerCollections,
        PerformerMin = PerformerMin,
        Skip = RuleSet.Names(SkipCollections),
    };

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
