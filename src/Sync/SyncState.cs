using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;
using StashPlaybill.Core;

namespace StashPlaybill.Sync;

public sealed record Example(string Title, string File, IReadOnlyList<Change> Changes);

public sealed record Waiting(string File, string Why);

/// <summary>What one run did, or would do.</summary>
public sealed class Report
{
    public string Kind { get; set; } = string.Empty;

    public DateTime Started { get; set; } = DateTime.UtcNow;

    public DateTime? Finished { get; set; }

    public string Error { get; set; } = string.Empty;

    public int Titles { get; set; }

    public int Linked { get; set; }

    public int Same { get; set; }

    public int Changed { get; set; }

    public int Failed { get; set; }

    public int Locked { get; set; }

    public int Pictures { get; set; }

    public int NotInStash { get; set; }

    public int NotReady { get; set; }

    public List<string> Libraries { get; set; } = [];

    /// <summary>Gets or sets how many titles each field changes on.</summary>
    public SortedDictionary<string, int> Fields { get; set; } = [];

    /// <summary>Gets or sets who gets left out, with the number of titles.</summary>
    public Dictionary<string, int> LeftOut { get; set; } = [];

    /// <summary>Gets or sets performers Stash has no gender for. They are shown, so this is where a man can slip through.</summary>
    public SortedDictionary<string, int> NoGender { get; set; } = [];

    public int PeopleChanged { get; set; }

    /// <summary>Gets or sets what changes on performers' own pages, with how many.</summary>
    public SortedDictionary<string, int> PeopleFields { get; set; } = [];

    /// <summary>Gets or sets every collection that belongs to a studio, network or performer, biggest first.</summary>
    public List<CollectionLine> Collections { get; set; } = [];

    /// <summary>Gets or sets how many pictures were filled on collections, studios and people.</summary>
    public SortedDictionary<string, int> Filled { get; set; } = [];

    public List<Example> Examples { get; set; } = [];

    /// <summary>Gets every change of this run. Not kept in memory or in the report, only the preview writes it to a file.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<Example> All { get; } = [];

    public List<Waiting> Waiting { get; set; } = [];

    /// <summary>Some of every kind of change, the rare kinds first: those are the ones worth a look.</summary>
    public void PickExamples()
        => Examples = All.GroupBy(e => string.Join('+', e.Changes.Select(c => c.Field))).OrderBy(g => g.Count()).SelectMany(g => g.Take(25)).Take(200).ToList();
}

public sealed class Saved
{
    /// <summary>Gets or sets a value indicating whether the next look has to be a full one: first time, or other settings.</summary>
    public bool NeedsFull { get; set; } = true;

    public string Watermark { get; set; } = string.Empty;

    public List<string> Folders { get; set; } = [];

    public Dictionary<string, string> Seen { get; set; } = [];

    public Dictionary<string, string> SeenPeople { get; set; } = [];

    /// <summary>Gets or sets titles where Jellyfin wouldn't take a value, so it isn't tried again every time.</summary>
    public Dictionary<Guid, string> Stuck { get; set; } = [];

    public HashSet<Guid> Pending { get; set; } = [];

    /// <summary>Gets or sets the collections Playbill made itself: only from those it takes titles out again. With the name they were made for, so they can be renamed.</summary>
    public Dictionary<Guid, string> Made { get; set; } = [];

    /// <summary>Gets or sets the studio cards drawn here, with the logo they were made from. A new logo in Stash = a new card.</summary>
    public Dictionary<string, string> Cards { get; set; } = [];

    /// <summary>Gets or sets the pictures Playbill put on collections. Those can be changed for others, anyone else's stay.</summary>
    public Dictionary<Guid, SetPictures> Shown { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether titles changed since the collections were last looked at.</summary>
    public bool CollectionsDue { get; set; }

    /// <summary>Gets or sets when a collection was made or got titles. Jellyfin refreshes it by itself after that, which can drop a picture saved meanwhile.</summary>
    public DateTime? CollectionsTouched { get; set; }

    public Report? LastCollections { get; set; }

    public Report? LastPictures { get; set; }

    public Report? LastFull { get; set; }

    public Report? LastQuick { get; set; }

    public Report? LastPreview { get; set; }

    /// <summary>Gets or sets the last quick check that changed something.</summary>
    public Report? LastChange { get; set; }
}

/// <summary>Playbill's own folder in Jellyfin's data: state.json, report.json (last full check or preview) and changes.log.</summary>
public sealed class SyncState
{
    private const long MaxLog = 20 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions Line = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly ILogger<SyncState> _logger;
    private readonly string _folder;

    public SyncState(IApplicationPaths paths, ILogger<SyncState> logger)
    {
        _logger = logger;
        _folder = Path.Combine(paths.DataPath, "stash-playbill");
        try
        {
            Directory.CreateDirectory(_folder);
            var file = Path.Combine(_folder, "state.json");
            if (File.Exists(file))
            {
                Data = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file)) ?? new Saved();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // only a memory of what was done: without it the next run is a full check
            _logger.LogWarning("Stash Playbill: starting with a clean memory ({Message})", e.Message);
        }
    }

    public Saved Data { get; } = new();

    public string Folder => _folder;

    public void Save() => Write("state.json", Data);

    public void SaveReport(Report report, string name = "report.json") => Write(name, report);

    /// <summary>The whole preview, one title per line.</summary>
    public void SaveList(IEnumerable<Example> all)
    {
        try
        {
            File.WriteAllLines(Path.Combine(_folder, "preview.log"), all.Select(x => JsonSerializer.Serialize(x, Line)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Stash Playbill: couldn't write preview.log: {Message}", e.Message);
        }
    }

    /// <summary>Every change with the value before it, so anything can be put back.</summary>
    public void Log(string itemId, string file, IReadOnlyList<Change> changes)
    {
        try
        {
            var log = Path.Combine(_folder, "changes.log");
            if (File.Exists(log) && new FileInfo(log).Length > MaxLog)
            {
                File.Move(log, log + ".1", true);
            }

            File.AppendAllText(log, JsonSerializer.Serialize(new { at = DateTime.UtcNow, id = itemId, file, changes }, Line) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Stash Playbill: couldn't write changes.log: {Message}", e.Message);
        }
    }

    private void Write(string name, object value)
    {
        try
        {
            var file = Path.Combine(_folder, name);
            File.WriteAllText(file + ".new", JsonSerializer.Serialize(value, Json));
            File.Move(file + ".new", file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("Stash Playbill: couldn't write {File}: {Message}", name, e.Message);
        }
    }
}
