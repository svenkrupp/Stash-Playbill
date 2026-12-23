using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace StashPlaybill.Core;

/// <summary>
/// A collection someone put together: studios or networks (any of them), tags and performers (any or all of them), minus
/// some tags. Groups that are filled in must all fit. By Stash's ids, so a new name in Stash changes nothing.
/// </summary>
public sealed record OwnRule
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary>Gets studio ids. A network counts for everything right below it.</summary>
    public IReadOnlyList<string> Studios { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public bool AllTags { get; init; }

    public IReadOnlyList<string> Performers { get; init; } = [];

    public bool AllPerformers { get; init; }

    public IReadOnlyList<string> NotTags { get; init; } = [];

    public string Key => "rule:" + Id;

    /// <summary>Gets a value indicating whether there's anything to look for. Only "not" would be nearly everything.</summary>
    public bool IsComplete => Id.Length > 0 && Name.Trim().Length > 0 && Studios.Count + Tags.Count + Performers.Count > 0;

    /// <summary>Gets the one studio this is about, when it's about nothing else. Its logo fits then.</summary>
    public string? OnlyStudio => Studios.Count == 1 && Tags.Count + Performers.Count == 0 ? Studios[0] : null;

    /// <summary>Gets the one performer this is about, when it's about nothing else. Their photo fits then.</summary>
    public string? OnlyPerformer => Performers.Count == 1 && Tags.Count + Studios.Count == 0 ? Performers[0] : null;

    public bool Fits(StashScene s)
        => (Studios.Count == 0 || (s.Studio is not null && (Studios.Contains(s.Studio.Id) || (s.Studio.ParentId.Length > 0 && Studios.Contains(s.Studio.ParentId)))))
            && Group(Tags, AllTags, s.TagIds)
            && Group(Performers, AllPerformers, s.Performers.Select(p => p.Id).ToList())
            && !NotTags.Any(s.TagIds.Contains);

    private static bool Group(IReadOnlyList<string> wanted, bool all, IReadOnlyList<string> has)
        => wanted.Count == 0 || (all ? wanted.All(has.Contains) : wanted.Any(has.Contains));
}

/// <summary>One thing a rule of the Auto Collections plugin looks for. Kind: studio, tag or performer.</summary>
public sealed record AutoPart(string Kind, string Text);

public sealed record AutoRule(string Name, IReadOnlyList<AutoPart> Parts);

/// <summary>Reads the Auto Collections plugin's rules, only the ones about studios, tags and actors joined with AND.</summary>
public static partial class AutoCollections
{
    public static IReadOnlyList<AutoRule> Parse(string xml)
    {
        XElement? root;
        try
        {
            root = XDocument.Parse(xml).Root;
        }
        catch (XmlException)
        {
            return [];
        }

        var rules = new List<AutoRule>();
        foreach (var p in root?.Element("TitleMatchPairs")?.Elements() ?? [])
        {
            var kind = p.Element("MatchType")?.Value switch { "Studio" => "studio", "Tag" => "tag", "Actor" => "performer", _ => null };
            var text = p.Element("TitleMatch")?.Value.Trim() ?? string.Empty;
            if (kind is not null && text.Length > 0)
            {
                rules.Add(new AutoRule(Named(p, text), [new AutoPart(kind, text)]));
            }
        }

        foreach (var e in root?.Element("ExpressionCollections")?.Elements() ?? [])
        {
            var text = e.Element("Expression")?.Value.Trim() ?? string.Empty;
            if (Whole().IsMatch(text))
            {
                var parts = One().Matches(text).Select(m => new AutoPart(m.Groups[1].Value.ToUpperInvariant() switch { "STUDIO" => "studio", "TAG" => "tag", _ => "performer" }, m.Groups[2].Value.Trim())).ToList();
                rules.Add(new AutoRule(Named(e, text), parts));
            }
        }

        return rules;
    }

    private static string Named(XElement e, string otherwise) => e.Element("CollectionName")?.Value.Trim() is { Length: > 0 } name ? name : otherwise;

    [GeneratedRegex("^\\s*(?:STUDIO|TAG|ACTOR)\\s+\"[^\"]+\"(?:\\s+AND\\s+(?:STUDIO|TAG|ACTOR)\\s+\"[^\"]+\")*\\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Whole();

    [GeneratedRegex("(STUDIO|TAG|ACTOR)\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex One();
}
