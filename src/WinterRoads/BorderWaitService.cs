using System.Globalization;

namespace WinterRoads;

public record BorderWait(
    string Crossing, string Location, string Province,
    string TravellerWait, int? TravellerMinutes,
    string CommercialWait, int? CommercialMinutes,
    string LastUpdated, int? AgeMinutes);

/// <summary>Waits to enter Canada, from the Canada Border Services Agency (CBSA) feed.</summary>
public class BorderWaitService(HttpClient http, FeedCache cache, TimeProvider clock)
{
    public const string Url = "https://www.cbsa-asfc.gc.ca/bwt-taf/bwt-eng.csv";

    public async Task<Feed<List<BorderWait>>> GetAsync(CancellationToken ct)
    {
        var feed = await cache.GetAsync("CBSA border wait", TimeSpan.FromMinutes(5),
            async c => Parse(await http.GetStringAsync(Url, c)), ct);
        var now = clock.GetUtcNow();
        return new(feed.Data.Select(w => w with { AgeMinutes = Age(w.LastUpdated, now) }).ToList(),
            feed.FetchedAt, feed.Warning);
    }

    public static List<BorderWait> Parse(string csv)
    {
        var lines = csv.TrimStart('\uFEFF').Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length < 2) throw new FormatException("The border feed is empty.");

        // Find columns by heading, so a reordered feed fails loudly instead of mixing up directions.
        var header = Split(lines[0]).Select(Text.Normalize).ToList();
        int Column(params string[] words)
        {
            var i = header.FindIndex(h => words.All(h.Contains));
            return i >= 0 ? i : throw new FormatException($"The border feed has no '{string.Join(' ', words)}' column.");
        }
        int name = Column("office"), location = Column("location"), updated = Column("updated"),
            commercial = Column("commercial", "canada"), travellers = Column("travellers", "canada");
        var last = new[] { name, location, updated, commercial, travellers }.Max();

        var waits = lines.Skip(1).Select(Split).Where(c => c.Length > last).Select(c => new BorderWait(
            c[name], c[location], Province(c[location]),
            c[travellers], Minutes(c[travellers]),
            c[commercial], Minutes(c[commercial]),
            c[updated], null)).ToList();
        return waits.Count > 0 ? waits : throw new FormatException("The border feed has no readable rows.");
    }

    private static string[] Split(string line) => line.Split(";;", StringSplitOptions.TrimEntries);

    // "Surrey, BC/Blaine, WA" -> "BC"
    private static string Province(string location) => location.Split('/')[0].Split(',')[^1].Trim();

    /// <summary>Null means the feed gives no number (closed, not applicable, or unknown). It never means zero.</summary>
    public static int? Minutes(string value)
    {
        var text = Text.Normalize(value);
        if (text == "no delay") return 0;
        var words = text.Split(' ');
        int total = 0;
        var found = false;
        for (var i = 1; i < words.Length; i++)
        {
            if (!int.TryParse(words[i - 1], out var n)) continue;
            if (words[i].StartsWith("hour")) { total += n * 60; found = true; }
            else if (words[i].StartsWith("min")) { total += n; found = true; }
        }
        return found ? total : null;
    }

    private static readonly Dictionary<string, double> Zones = new()
    {
        ["NST"] = -3.5, ["NDT"] = -2.5, ["AST"] = -4, ["ADT"] = -3, ["EST"] = -5, ["EDT"] = -4,
        ["CST"] = -6, ["CDT"] = -5, ["MST"] = -7, ["MDT"] = -6, ["PST"] = -8, ["PDT"] = -7,
    };

    // "2026-12-21 20:56 AST"
    public static int? Age(string updated, DateTimeOffset now)
    {
        var cut = updated.LastIndexOf(' ');
        if (cut < 0 || !Zones.TryGetValue(updated[(cut + 1)..], out var hours) ||
            !DateTime.TryParseExact(updated[..cut], "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        return Math.Max(0, (int)(now - new DateTimeOffset(local, TimeSpan.FromHours(hours))).TotalMinutes);
    }
}
