using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace StashPlaybill.Core;

/// <summary>A performer as Stash knows them. Gender is Stash's own word (MALE, FEMALE…), empty when Stash doesn't know.</summary>
public sealed record StashPerformer(string Id, string Name, string Disambiguation, string Gender, string ImageUrl);

/// <summary>Studio plus the network above it (empty when there is none).</summary>
public sealed record StashStudio(string Name, string ImageUrl, string ParentName, string ParentImageUrl);

/// <summary>One Stash scene, only the parts Playbill uses.</summary>
public sealed record StashScene
{
    public const string Fields = "id title code details director date rating100 organized updated_at files{path} paths{screenshot} "
        + "studio{name image_path parent_studio{name image_path}} tags{name} performers{id name disambiguation gender image_path}";

    public string Id { get; init; } = string.Empty;

    public string Title { get; init; } = string.Empty;

    public string Code { get; init; } = string.Empty;

    public string Details { get; init; } = string.Empty;

    public string Director { get; init; } = string.Empty;

    public DateTime? Date { get; init; }

    public int? Rating100 { get; init; }

    public bool Organized { get; init; }

    public string UpdatedAt { get; init; } = string.Empty;

    public string Screenshot { get; init; } = string.Empty;

    public StashStudio? Studio { get; init; }

    public IReadOnlyList<string> Paths { get; init; } = [];

    public IReadOnlyList<string> Tags { get; init; } = [];

    public IReadOnlyList<StashPerformer> Performers { get; init; } = [];

    public static StashScene Parse(JsonElement e)
    {
        StashStudio? studio = null;
        if (e.TryGetProperty("studio", out var s) && s.ValueKind == JsonValueKind.Object)
        {
            var hasParent = s.TryGetProperty("parent_studio", out var p) && p.ValueKind == JsonValueKind.Object;
            studio = new StashStudio(Str(s, "name"), Str(s, "image_path"), hasParent ? Str(p, "name") : string.Empty, hasParent ? Str(p, "image_path") : string.Empty);
        }

        return new StashScene
        {
            Id = Str(e, "id"),
            Title = Str(e, "title"),
            Code = Str(e, "code"),
            Details = Str(e, "details"),
            Director = Str(e, "director"),
            Date = ParseDate(Str(e, "date")),
            Rating100 = e.TryGetProperty("rating100", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : null,
            Organized = e.TryGetProperty("organized", out var o) && o.ValueKind == JsonValueKind.True,
            UpdatedAt = Str(e, "updated_at"),
            Screenshot = e.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.Object ? Str(paths, "screenshot") : string.Empty,
            Studio = studio is { Name.Length: > 0 } ? studio : null,
            Paths = List(e, "files", f => Str(f, "path")),
            Tags = List(e, "tags", t => Str(t, "name")),
            Performers = Items(e, "performers")
                .Select(x => new StashPerformer(Str(x, "id"), Str(x, "name"), Str(x, "disambiguation"), Str(x, "gender").ToUpperInvariant(), Str(x, "image_path")))
                .Where(x => x.Name.Length > 0).ToList(),
        };
    }

    // Stash allows a year or a year and month alone; those count as the first day, like Stash's own pages do.
    internal static DateTime? ParseDate(string value)
    {
        foreach (var format in new[] { "yyyy-MM-dd", "yyyy-MM", "yyyy" })
        {
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d))
            {
                return d;
            }
        }

        return null;
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : string.Empty;

    private static IEnumerable<JsonElement> Items(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToArray() : [];

    private static List<string> List(JsonElement e, string name, Func<JsonElement, string> pick)
        => Items(e, name).Select(pick).Where(x => x.Length > 0).ToList();
}
