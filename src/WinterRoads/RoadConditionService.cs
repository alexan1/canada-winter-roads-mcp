using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WinterRoads;

/// <param name="Closure">
/// Null if no closure is reported. Otherwise "closed now", "planned" (has not started),
/// or "closed at set hours" (the hours are only in Condition).
/// </param>
/// <param name="Rank">Sort order only: higher is worse. Not an official rating.</param>
public record RoadReport(
    string Road, string Section, string Area, string Type, string Condition,
    string? Visibility, string? Closure, DateTimeOffset? Starts, DateTimeOffset? Ends,
    string? Since, string? Updated, int Rank);

/// <summary>Road reports from DriveBC (events) and Quebec's transport ministry (every monitored segment).</summary>
public partial class RoadConditionService(HttpClient http, FeedCache cache, TimeProvider clock)
{
    public const string BcUrl = "https://api.open511.gov.bc.ca/events?status=ACTIVE&format=json&limit=500&offset=";
    public const string QcUrl =
        "https://ws.mapserver.transports.gouv.qc.ca/swtq?service=wfs&version=2.0.0&request=getfeature" +
        "&typename=ms:conditions_routieres&srsname=EPSG:4326&outputformat=geojson";

    private const int BcPage = 500;
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public async Task<Feed<List<RoadReport>>> GetBcAsync(CancellationToken ct)
    {
        var feed = await cache.GetAsync("DriveBC", Ttl, async c =>
        {
            var all = new List<RoadReport>();
            for (var offset = 0; ; offset += BcPage)
            {
                using var doc = await LoadAsync(BcUrl + offset, c);
                var events = doc.RootElement.GetProperty("events");
                all.AddRange(ParseBc(events));
                if (events.GetArrayLength() < BcPage) return all;
            }
        }, ct);

        // Work out closures on every call, because one can start or end while the feed is cached.
        var now = clock.GetUtcNow();
        return new(feed.Data.Where(r => r.Ends is null || r.Ends > now).Select(r => AtTime(r, now)).ToList(),
            feed.FetchedAt, feed.Warning);
    }

    private static RoadReport AtTime(RoadReport r, DateTimeOffset now)
    {
        if (r.Closure is null) return r;
        var (closure, rank) = r.Starts > now ? ("planned", 35)
            : SetHours().IsMatch(r.Condition) ? ("closed at set hours", 50)
            : ("closed now", 100);
        return r with { Closure = closure, Rank = r.Rank + rank };
    }

    // "From 10:00 PM to 6:00 AM PDT the next day, Monday to Thursday and Sunday."
    [GeneratedRegex(@"\bFrom \d{1,2}:\d{2} [AP]M to \d", RegexOptions.IgnoreCase)]
    private static partial Regex SetHours();

    // "2026-12-23T18:00/2026-12-23T20:00" in UTC; the end is empty when it is not known.
    private static (DateTimeOffset? Start, DateTimeOffset? End) Interval(JsonElement e)
    {
        if (!e.TryGetProperty("schedule", out var schedule)) return (null, null);
        var intervals = Items(schedule, "intervals").Select(i => (i.GetString() ?? "").Split('/')).ToList();
        if (intervals.Count == 0) return (null, null);
        var ends = intervals.Select(i => i.Length > 1 ? Utc(i[1]) : null).ToList();
        return (intervals.Min(i => Utc(i[0])), ends.Contains(null) ? null : ends.Max());
    }

    private static DateTimeOffset? Utc(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    public Task<Feed<List<RoadReport>>> GetQcAsync(CancellationToken ct) =>
        cache.GetAsync("Quebec road conditions", Ttl, async c =>
        {
            using var doc = await LoadAsync(QcUrl, c);
            return ParseQc(doc.RootElement.GetProperty("features")).ToList();
        }, ct);

    private async Task<JsonDocument> LoadAsync(string url, CancellationToken ct)
    {
        await using var stream = await http.GetStreamAsync(url, ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    public static IEnumerable<RoadReport> ParseBc(JsonElement events)
    {
        foreach (var e in events.EnumerateArray())
        {
            var roads = Items(e, "roads").ToList();
            var type = Str(e, "event_type") ?? "UNKNOWN";
            var closed = roads.Any(r => Str(r, "state") == "CLOSED");
            var severity = Str(e, "severity");
            var (starts, ends) = Interval(e);
            yield return new RoadReport(
                string.Join(", ", roads.Select(r => Str(r, "name")).Where(n => n is not null).Distinct()),
                "", // DriveBC puts the section in the description
                string.Join(", ", Items(e, "areas").Select(a => Str(a, "name"))),
                type, Str(e, "description") ?? Str(e, "headline") ?? "", null,
                closed ? "closed" : null, starts, ends,
                Str(e, "created"), Str(e, "updated"),
                severity switch { "MAJOR" => 30, "MODERATE" => 20, "MINOR" => 10, _ => 0 });
        }
    }

    public static IEnumerable<RoadReport> ParseQc(JsonElement features)
    {
        foreach (var f in features.EnumerateArray())
        {
            var p = f.GetProperty("properties");
            var code = Str(p, "CodeEtatChaussee") ?? "";
            var visibility = Str(p, "CodeVisibilite") ?? "";
            yield return new RoadReport(
                QcRoad(Str(p, "NumeroRoute"), Str(p, "NomRoute")),
                $"{Str(p, "LocalisationDebutEN") ?? Str(p, "LocalisationDebutFR")} to {Str(p, "LocalisationFinEN") ?? Str(p, "LocalisationFinFR")}",
                Str(p, "NomRegion") ?? "", "ROAD_CONDITION",
                Str(p, "DescriptionEtatChausseeEN") ?? Str(p, "DescriptionEtatChausseeFR") ?? code,
                Str(p, "DescriptionVisibiliteEN") ?? Str(p, "DescriptionVisibiliteFR"),
                null, null, null, Str(p, "EnVigueurDepuis"), null,
                code switch { "G" => 40, "E" or "CND" => 30, "PG" => 25, "PE" or "PCND" => 20, "Dm" => 5, "Ds" => 0, _ => 10 }
                + visibility switch { "N" => 35, "R" => 10, _ => 0 });
        }
    }

    // The name is usually "autoroute 40", but can be "Autoroute Dufferin-Montmorency" without its number.
    private static string QcRoad(string? number, string? name) =>
        string.IsNullOrEmpty(name) ? $"Route {number}"
        : Text.MatchesRoad(name, number ?? "") ? char.ToUpperInvariant(name[0]) + name[1..]
        : $"{name} ({number})";

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private static string? Str(JsonElement e, string name) => !e.TryGetProperty(name, out var v) ? null : v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()!.Trim(),
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    };
}
