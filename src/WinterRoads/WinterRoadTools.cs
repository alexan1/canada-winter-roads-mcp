using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace WinterRoads;

public record BorderWaitResult(
    string Direction, int Matched, List<BorderWait> Crossings, DateTimeOffset FetchedAt,
    string? Warning, string Note, string Attribution);

public record RoadResult(
    string Province, int Matched, int Returned, List<RoadReport> Reports, DateTimeOffset FetchedAt,
    string? Warning, string Note, string Attribution);

[McpServerToolType]
public class WinterRoadTools(BorderWaitService border, RoadConditionService roads)
{
    [McpServerTool(Name = "get_border_waits", ReadOnly = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Current waits to ENTER CANADA from the US by land at the busiest crossings, for travellers and commercial trucks. Does not cover waits to enter the US.")]
    public async Task<BorderWaitResult> GetBorderWaits(
        [Description("Part of a crossing or town name on either side, such as 'Peace Bridge', 'Surrey' or 'Detroit'. Leave out for all.")] string? crossing = null,
        [Description("Two-letter Canadian province, such as BC, ON or QC. Leave out for all.")] string? province = null,
        CancellationToken ct = default)
    {
        var feed = await Load(() => border.GetAsync(ct));
        var matches = feed.Data
            .Where(w => string.IsNullOrWhiteSpace(crossing) || Text.Contains($"{w.Crossing} {w.Location}", crossing))
            .Where(w => string.IsNullOrWhiteSpace(province) || w.Province.Equals(province.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new("Entering Canada", matches.Count, matches, feed.FetchedAt, feed.Warning,
            "Waits are estimates. Null minutes mean the feed gives no number, not that there is no wait. AgeMinutes is how old each crossing's report is; reports can be hours old. A crossing that is missing here is not in the feed.",
            "Contains information licensed under the Open Government Licence - Canada (Canada Border Services Agency).");
    }

    [McpServerTool(Name = "get_road_conditions", ReadOnly = true, OpenWorld = true, UseStructuredContent = true)]
    [Description("Current highway conditions in British Columbia (closures, incidents, weather and winter conditions) or Quebec (winter surface and visibility by road section). Worst first. Other provinces are not covered.")]
    public async Task<RoadResult> GetRoadConditions(
        [Description("BC or QC.")] string province,
        [Description("Highway number or name, such as '1', 'Highway 99' or '20'. Leave out for all.")] string? road = null,
        [Description("Place or region to look for, such as 'Hope' or 'Gaspésie'. Accents are optional. Leave out for all.")] string? place = null,
        [Description("BC only: also include construction and special events that do not close the road.")] bool includeConstruction = false,
        [Description("Most reports to return, 1 to 100.")] int limit = 25,
        CancellationToken ct = default)
    {
        var code = Text.Normalize(province) switch
        {
            "bc" or "british columbia" => "BC",
            "qc" or "quebec" => "QC",
            _ => throw new McpException("Only BC and QC are covered. Do not infer conditions for other provinces from this tool."),
        };
        var feed = await Load(() => code == "BC" ? roads.GetBcAsync(ct) : roads.GetQcAsync(ct));
        var matches = feed.Data
            .Where(r => includeConstruction || r.Closure is not null || r.Type is not ("CONSTRUCTION" or "SPECIAL_EVENT"))
            .Where(r => string.IsNullOrWhiteSpace(road) || IsOn(r, road))
            .Where(r => string.IsNullOrWhiteSpace(place) || Text.Contains($"{r.Section} {r.Area} {r.Condition}", place))
            .OrderByDescending(r => r.Rank)
            .ToList();
        var shown = matches.Take(Math.Clamp(limit, 1, 100)).ToList();
        return code == "BC"
            ? new("BC", matches.Count, shown.Count, shown, feed.FetchedAt, feed.Warning,
                "DriveBC lists events, so no report for a road means nothing was reported, not that it is clear. Closure says whether a road is closed now, closed at set hours, or only planned to close; a closure can be one ramp or short section, so read Condition, which can also mention a closure that Closure misses. Starts and Ends are UTC. Rank is only this server's sort order.",
                "Contains information licensed under the Open Government Licence - British Columbia (DriveBC).")
            : new("QC", matches.Count, shown.Count, shown, feed.FetchedAt, feed.Warning,
                "Covers winter surface and visibility only, not closures or accidents: check Quebec 511 for those. Since is when the current condition began. Rank is only this server's sort order.",
                "Source: Ministère des Transports et de la Mobilité durable du Québec, via Données Québec, CC BY 4.0. Reformatted.");
    }

    // DriveBC files smaller roads under "Other Roads" and names them only in the description.
    private static bool IsOn(RoadReport r, string road) =>
        Text.MatchesRoad(r.Road, road) ||
        (r.Road == "Other Roads" && road.Any(char.IsLetter) && !road.Any(char.IsDigit) && Text.Contains(r.Condition, road));

    // McpException messages reach the AI; other exceptions are hidden behind a generic error.
    private static async Task<T> Load<T>(Func<Task<T>> load)
    {
        try { return await load(); }
        catch (FeedUnavailableException ex) { throw new McpException(ex.Message, ex); }
    }
}
