using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace StashPlaybill.Core;

public sealed class StashException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record StashImage(byte[] Bytes, string Mime);

/// <summary>Reads from Stash. Nothing in here ever writes to it.</summary>
public sealed class StashClient(HttpClient http, string url, string apiKey)
{
    private const int PageSize = 250;
    private const int MaxImageBytes = 25 * 1024 * 1024;
    private readonly string _base = Clean(url);

    /// <summary>Stash's address without a slash or /graphql at the end.</summary>
    public static string Clean(string? url)
    {
        var u = (url ?? string.Empty).Trim().TrimEnd('/');
        return u.EndsWith("/graphql", StringComparison.OrdinalIgnoreCase) ? u[..^8].TrimEnd('/') : u;
    }

    public async Task<(string Version, int Scenes)> TestAsync(CancellationToken ct)
    {
        var data = await QueryAsync("{version{version} findScenes(filter:{per_page:0}){count}}", null, ct).ConfigureAwait(false);
        return (data.GetProperty("version").GetProperty("version").GetString() ?? string.Empty, data.GetProperty("findScenes").GetProperty("count").GetInt32());
    }

    public async Task<StashScene?> ByIdAsync(string id, CancellationToken ct)
    {
        var data = await QueryAsync($"query($id:ID){{findScene(id:$id){{{StashScene.Fields}}}}}", new { id }, ct).ConfigureAwait(false);
        var scene = data.GetProperty("findScene");
        return scene.ValueKind == JsonValueKind.Object ? StashScene.Parse(scene) : null;
    }

    /// <summary>The scene with exactly this file. Two scenes with the same file = no answer.</summary>
    public async Task<StashScene?> ByPathAsync(string path, CancellationToken ct)
    {
        var found = await PageAsync(1, new { path = new { value = path, modifier = "EQUALS" } }, ct).ConfigureAwait(false);
        return found.Scenes.Count == 1 ? found.Scenes[0] : null;
    }

    public Task<List<StashScene>> AllAsync(IProgress<double>? progress, CancellationToken ct) => PagesAsync(null, progress, ct);

    /// <summary>Scenes changed after this moment. The value must come from Stash itself: it compares times as text, in its own time zone.</summary>
    public Task<List<StashScene>> ChangedSinceAsync(string stashTime, CancellationToken ct)
        => PagesAsync(new { updated_at = new { value = stashTime, modifier = "GREATER_THAN" } }, null, ct);

    /// <summary>Performers: all of them, the ones changed after a moment, or just these ids.</summary>
    public async Task<List<StashPerson>> PeopleAsync(string? changedSince, IReadOnlyCollection<string>? ids, CancellationToken ct)
    {
        var all = new Dictionary<string, StashPerson>(StringComparer.Ordinal);
        for (var page = 1; ; page++)
        {
            var data = await QueryAsync(
                $"query($f:FindFilterType,$p:PerformerFilterType,$ids:[ID!]){{findPerformers(filter:$f,performer_filter:$p,ids:$ids){{count performers{{{StashPerson.Fields}}}}}}}",
                new { f = new { page, per_page = PageSize, sort = "id", direction = "ASC" }, p = changedSince is null ? null : new { updated_at = new { value = changedSince, modifier = "GREATER_THAN" } }, ids },
                ct).ConfigureAwait(false);
            var found = data.GetProperty("findPerformers");
            var people = found.GetProperty("performers").EnumerateArray().Select(StashPerson.Parse).ToList();
            people.ForEach(p => all[p.Id] = p);
            if (people.Count == 0 || ids is not null || page * PageSize >= found.GetProperty("count").GetInt32())
            {
                return [.. all.Values];
            }
        }
    }

    /// <summary>The camera icon Stash shows for a studio without a logo. Older plugins saved it as if it were one.</summary>
    public async Task<byte[]> StudioPlaceholderAsync(string studioId, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{_base}/studio/{studioId}/image?default=true"), ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : [];
    }

    public async Task<string> LatestChangeAsync(CancellationToken ct)
    {
        var data = await QueryAsync("{findScenes(filter:{per_page:1,sort:\"updated_at\",direction:DESC}){scenes{updated_at}}}", null, ct).ConfigureAwait(false);
        return data.GetProperty("findScenes").GetProperty("scenes").EnumerateArray().Select(s => s.GetProperty("updated_at").GetString()).FirstOrDefault() ?? string.Empty;
    }

    /// <summary>True for the grey silhouette Stash shows when someone has no picture.</summary>
    public static bool IsPlaceholder(string imageUrl) => imageUrl.Length == 0 || imageUrl.Contains("default=true", StringComparison.OrdinalIgnoreCase);

    public async Task<StashImage?> ImageAsync(string imageUrl, CancellationToken ct)
    {
        if (IsPlaceholder(imageUrl) || !Uri.TryCreate(new Uri(_base + "/"), imageUrl, out var image))
        {
            return null;
        }

        // Stash may hand out another address for itself; always ask the one from the settings, so the key goes nowhere else
        var path = image.AbsolutePath;
        var prefix = new Uri(_base).AbsolutePath.TrimEnd('/');
        if (prefix.Length > 0 && path.StartsWith(prefix + "/", StringComparison.Ordinal))
        {
            path = path[prefix.Length..];
        }

        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, _base + path + image.Query), ct).ConfigureAwait(false);
        var mime = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (!response.IsSuccessStatusCode || !mime.StartsWith("image/", StringComparison.Ordinal) || response.Content.Headers.ContentLength > MaxImageBytes)
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return bytes.Length is > 0 and <= MaxImageBytes ? new StashImage(bytes, mime) : null;
    }

    private async Task<List<StashScene>> PagesAsync(object? filter, IProgress<double>? progress, CancellationToken ct)
    {
        // by id: scenes that change while we page must not shift the pages. Doubles are dropped by id.
        var all = new Dictionary<string, StashScene>(StringComparer.Ordinal);
        for (var page = 1; ; page++)
        {
            var (count, scenes) = await PageAsync(page, filter, ct).ConfigureAwait(false);
            foreach (var s in scenes)
            {
                all[s.Id] = s;
            }

            progress?.Report(count == 0 ? 1 : Math.Min(1, (double)page * PageSize / count));
            if (scenes.Count == 0 || page * PageSize >= count)
            {
                return [.. all.Values];
            }
        }
    }

    private async Task<(int Count, List<StashScene> Scenes)> PageAsync(int page, object? filter, CancellationToken ct)
    {
        var data = await QueryAsync(
            $"query($f:FindFilterType,$s:SceneFilterType){{findScenes(filter:$f,scene_filter:$s){{count scenes{{{StashScene.Fields}}}}}}}",
            new { f = new { page, per_page = PageSize, sort = "id", direction = "ASC" }, s = filter },
            ct).ConfigureAwait(false);
        var found = data.GetProperty("findScenes");
        return (found.GetProperty("count").GetInt32(), found.GetProperty("scenes").EnumerateArray().Select(StashScene.Parse).ToList());
    }

    private async Task<JsonElement> QueryAsync(string query, object? variables, CancellationToken ct)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, _base + "/graphql") { Content = JsonContent.Create(new { query, variables }) }, ct).ConfigureAwait(false);
        if ((int)response.StatusCode is 401 or 403 or (>= 300 and < 400))
        {
            throw new StashException("Stash refused the API key.");
        }

        JsonElement root;
        try
        {
            root = await response.Content.ReadFromJsonAsync<JsonElement>(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new StashException($"That address answered, but not like Stash ({(int)response.StatusCode}).", e);
        }

        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            throw new StashException("Stash said: " + (errors[0].TryGetProperty("message", out var m) ? m.GetString() : "error"));
        }

        return root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object ? data : throw new StashException("Stash gave an empty answer.");
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        if (!Uri.TryCreate(_base, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
        {
            throw new StashException("The Stash address isn't filled in right. It should look like http://10.0.0.5:9999");
        }

        try
        {
            using var request = make();
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                request.Headers.TryAddWithoutValidation("ApiKey", apiKey.Trim());
            }

            return await http.SendAsync(request, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new StashException("Can't reach Stash: " + e.Message, e);
        }
    }
}
