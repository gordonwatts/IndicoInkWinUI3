using System.Net;
using System.Text.Json.Nodes;

namespace IndicoInk.Core;

public static class Indico
{
    internal static string Str(this JsonNode? n, params string[] keys)
    {
        if (n is not JsonObject)
            return "";
        foreach (var key in keys)
            if (n[key] is JsonValue j && j.ToString().Trim() is { Length: > 0 } s)
                return s;
        return "";
    }

    internal static IEnumerable<JsonNode> Children(this JsonNode? n, string key) =>
        n is JsonObject && n[key] is JsonArray a ? a.OfType<JsonNode>() : [];

    private static string First(params string[] values) =>
        values.FirstOrDefault(s => s.Length > 0) ?? "";

    public static Conference Parse(Uri url, string json)
    {
        var root =
            JsonNode.Parse(json) as JsonObject
            ?? throw new InvalidDataException("Expected an Indico event export.");
        var ev = root["results"] switch
        {
            JsonArray a => a.FirstOrDefault(),
            JsonObject o => o.FirstOrDefault().Value,
            _ => null,
        };
        if (ev == null && root.ContainsKey("results"))
            throw new KeyRequiredException(url);
        if (
            ev is not JsonObject
            || ev.Str("title").Length == 0
            || (
                ev.Str("id") is { Length: > 0 } id
                && id != Uri.UnescapeDataString(url.Segments.Last())
            )
        )
            throw new InvalidDataException("The server did not return the requested Indico event.");
        var zone = First(ev.Str("timezone"), ev["startDate"].Str("tz"), "UTC");
        string Stamp(JsonNode? value)
        {
            if (value.Str("date") is not { Length: > 0 } date)
                return "";
            var raw = date + " " + value.Str("time");
            var entryZone = value.Str("tz");
            if (entryZone == zone || entryZone.Length == 0)
                return raw;
            if (
                DateTime.TryParse(
                    raw,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var time
                )
                && TimeZoneInfo.TryFindSystemTimeZoneById(entryZone, out var from)
                && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var to)
                && !from.IsInvalidTime(time)
            )
                return TimeZoneInfo
                    .ConvertTime(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), from, to)
                    .ToString("yyyy-MM-dd HH:mm:ss");
            return raw;
        }
        var talks = new Dictionary<string, Talk>();
        List<Material> Materials(JsonNode? node)
        {
            var result = new List<Material>();
            foreach (
                var m in node.Children("material")
                    .Concat(node.Children("folders").SelectMany(x => x.Children("attachments")))
            )
            {
                var raw =
                    Links.GoogleExport(m.Str("link_url")) != null
                        ? m.Str("link_url")
                        : m.Str("url", "download_url", "link_url");
                if (raw.Length == 0 || Links.Https(raw, url) is not Uri link)
                    continue;
                result.Add(
                    new(
                        First(m.Str("title", "filename", "name"), link.Segments.Last()),
                        link.AbsoluteUri,
                        m.Str("mimetype", "content_type", "type")
                    )
                    {
                        SizeBytes = long.TryParse(m.Str("size", "file_size", "fileSize"), out var bytes)
                            && bytes > 0 ? bytes : null
                    }
                );
            }
            return result;
        }
        var shared = Materials(ev);
        void Add(
            JsonNode n,
            string session,
            string room,
            string start,
            string end,
            List<Material> inherited,
            string parent = "",
            bool block = false
        )
        {
            var sub = n.Str("_type") == "SubContribution" || parent.Length > 0;
            var local = n.Str("friendly_id", "id");
            var id = sub
                ? First(n.Str("db_id"), parent + "/" + local)
                : First(local, n.Str("db_id"));
            if (id.Length == 0)
                id = Links.Hash(n.Str("url", "title") + "|" + Stamp(n["startDate"]));
            if (block)
                id = "session/" + id;
            // Keep the remote contribution ID in fallback URLs and parent paths.
            // Only the local identity needs a separate namespace.
            var remoteId = id;
            if (sub)
                id = "sub/" + remoteId;
            var title = First(n.Str("title"), "Untitled contribution");
            session = First(n.Str("session"), n["session"].Str("title"), session, "Unscheduled");
            room = First(n.Str("roomFullname", "room", "location"), room);
            start = First(Stamp(n["startDate"]), start);
            end = First(Stamp(n["endDate"]), end);
            var source = Links.Https(
                First(
                    n.Str("url"),
                    url
                        + (
                            block
                                ? "/sessions/" + Uri.EscapeDataString(id["session/".Length..])
                                : "/contributions/" + Uri.EscapeDataString(remoteId)
                        )
                        + "/"
                ),
                url
            ) ?? url;
            var speakers = string.Join(
                ", ",
                n.Children("speakers")
                    .Select(p =>
                        First(
                            p.Str("fullName"),
                            (p.Str("first_name") + " " + p.Str("last_name")).Trim()
                        )
                    )
                    .Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
            );
            var material = Materials(n).Concat(inherited).DistinctBy(m => m.Url).ToList();
            var linked = block
                ? n.Children("folders")
                    .Concat(n["session"].Children("folders"))
                    .SelectMany(f => f.Children("attachments"))
                    .Select(m => Links.Https(m.Str("link_url"))?.AbsoluteUri)
                    .FirstOrDefault(s => s != null)
                : null;
            var item = new Talk(
                id,
                title,
                speakers,
                session,
                room,
                start,
                end,
                source.AbsoluteUri,
                material,
                n.Str("description") + " " + string.Join(" ", n.Children("keywords")),
                linked ?? "",
                PreviousId: sub ? remoteId : null
            );
            if (talks.TryGetValue(id, out var previous))
                talks[id] = previous with
                {
                    Materials = previous
                        .Materials.Concat(item.Materials)
                        .DistinctBy(m => m.Url)
                        .ToList(),
                };
            else
                talks[id] = item;
            foreach (var child in n.Children("subContributions"))
                Add(child, session, room, start, end, inherited, remoteId);
        }
        foreach (var s in ev.Children("sessions"))
        {
            var material = Materials(s).Concat(Materials(s["session"])).Concat(shared).ToList();
            var children = s.Children("contributions").ToList();
            foreach (var c in children)
                Add(c, s.Str("title"), s.Str("roomFullname", "room", "location"), "", "", material);
            if (children.Count == 0)
                Add(s, s.Str("title"), "", "", "", material, block: true);
        }
        foreach (var c in ev.Children("contributions"))
            Add(c, "", "", "", "", shared);
        var dates = string.Join(
            " – ",
            new[] { ev["startDate"].Str("date"), ev["endDate"].Str("date") }
                .Where(s => s.Length > 0)
                .Distinct()
        );
        return new(url.AbsoluteUri, ev.Str("title"), dates, zone, talks.Values.ToList())
        {
            FetchedEnd = AgendaUpdate.End(ev["endDate"].Str("date"), ev["endDate"].Str("time"),
                First(ev["endDate"].Str("tz"), zone))
        };
    }
}

public sealed class BrowserVerificationException(Uri uri)
    : IOException($"{uri.Host} requires browser verification. An Indico API key cannot complete this check.")
{
    public Uri Resource { get; } = uri;
}

public sealed class KeyRequiredException(Uri uri, CancellationToken cancellation = default)
    : Exception("An Indico access key is required for " + uri.Authority + ".")
{
    public Uri Origin { get; } = new(uri.GetLeftPart(UriPartial.Authority));
    public string Resource { get; } = uri.AbsolutePath;
    internal CancellationToken Cancellation { get; } = cancellation;
}

public sealed partial class Network
{
    private readonly HttpClient client;
    private readonly Func<string, string?> readKey;

    public Network(Func<string, string?> readKey, HttpMessageHandler? handler = null)
    {
        this.readKey = readKey;
        client = new(
            handler
                ?? new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.All,
                    UseCookies = false,
                }
        );
        client.Timeout = TimeSpan.FromMinutes(2);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("IndicoInk-Windows/1.0");
    }

    // Credentials are bound to the exact HTTPS origin. Redirect destinations are
    // processed from scratch so neither bearer tokens nor legacy query keys travel.
    public async Task<Uri> Read(
        Uri url,
        Uri? credentialOrigin,
        Stream output,
        long limit,
        CancellationToken token,
        Action<long, long?>? progress = null
    )
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var localRequest = url.IsLoopback;
        for (int hop = 0; hop < 6; hop++)
        {
            if (Links.Web(url.AbsoluteUri) == null || (!localRequest && url.IsLoopback))
                throw new InvalidDataException("An HTTPS download URL is required.");
            var origin = url.GetLeftPart(UriPartial.Authority);
            string? key =
                credentialOrigin?.GetLeftPart(UriPartial.Authority) == origin
                    ? TrialKey(origin) ?? readKey(origin)
                    : null;
            var requestUri = new UriBuilder(url);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrEmpty(key))
            {
                if (key.StartsWith("indp_") || key.StartsWith("indo_"))
                    req.Headers.Authorization = new("Bearer", key);
                else
                {
                    requestUri.Query =
                        (url.Query.Length > 1 ? url.Query[1..] + "&" : "")
                        + "ak="
                        + Uri.EscapeDataString(key);
                    req.RequestUri = requestUri.Uri;
                }
            }
            using var response = await client
                .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (
                (int)response.StatusCode is >= 300 and < 400
                && response.Headers.Location is Uri next
            )
            {
                url = new Uri(url, next);
                // Some legacy servers echo the auth query in Location.
                var b = new UriBuilder(url);
                b.Query = string.Join(
                    "&",
                    b.Query.TrimStart('?')
                        .Split('&')
                        .Where(p =>
                            !Uri.UnescapeDataString(p.Split('=')[0])
                                .Equals("ak", StringComparison.OrdinalIgnoreCase)
                        )
                );
                url = b.Uri;
                continue;
            }
            // A browser challenge may intercept a completely public attachment
            // before Indico sees it. Never ask for a key on that response.
            if (response.Headers.TryGetValues("cf-mitigated", out var values)
                && values.Contains("challenge", StringComparer.OrdinalIgnoreCase))
                throw new BrowserVerificationException(url);
            if (
                response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                && credentialOrigin?.GetLeftPart(UriPartial.Authority) == origin
            )
                throw new KeyRequiredException(url, token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException(
                    $"Download from {url.Host} returned HTTP {(int)response.StatusCode}.",
                    null,
                    response.StatusCode
                );
            var expected = response.Content.Headers.ContentLength;
            if (expected > limit)
                throw new InvalidDataException("Download exceeds the size limit.");
            using var input = await response
                .Content.ReadAsStreamAsync(timeout.Token)
                .ConfigureAwait(false);
            byte[] buffer = new byte[65536];
            long total = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > limit)
                    throw new InvalidDataException("Download exceeds the size limit.");
                await output
                    .WriteAsync(buffer.AsMemory(0, count), timeout.Token)
                    .ConfigureAwait(false);
                progress?.Invoke(total, expected);
            }
            if (key != null && trial.Value is { } pending && pending.Origin == origin)
                pending.Verified = true;
            // Return the final navigation URL, never the request URI with a legacy key.
            return url;
        }
        throw new InvalidDataException("Too many download redirects.");
    }

    public async Task<Conference> Event(Uri url, CancellationToken ct)
    {
        var endpoint = new Uri(
            url,
            "/export/event/" + url.Segments.Last() + ".json?detail=sessions&pretty=yes"
        );
        using var data = new MemoryStream();
        await Read(endpoint, url, data, 15_000_000, ct).ConfigureAwait(false);
        try
        {
            return Indico.Parse(url, System.Text.Encoding.UTF8.GetString(data.ToArray()));
        }
        catch (KeyRequiredException)
        {
            // Some Indico sites return an empty results array for protected events.
            throw new KeyRequiredException(endpoint, ct);
        }
    }
}
