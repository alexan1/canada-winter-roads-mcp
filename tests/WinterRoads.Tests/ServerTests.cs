using System.Net;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using WinterRoads;

public class ServerTests
{
    private const string Csv = """
        Customs Office;; Location;; Last updated;; Commercial Flow - Canada bound;; Commercial Flow - U.S. bound;; Travellers Flow - Canada bound;; Travellers Flow - U.S. bound;;
        St-Bernard-de-Lacolle;; Saint-Bernard-de-Lacolle, QC/Champlain, NY;; 2026-12-21 20:52 EST;; No Delay;; --;; 15 minutes;; --;;
        Pacific Highway;; Surrey, BC/Blaine, WA;; 2026-12-21 19:20 PDT;; 5 minutes;; --;; 1 hour 10 minutes;; --;;
        Douglas;; Surrey, BC/Blaine, WA;; 2026-12-21 19:20 PDT;; Not Applicable;; --;; No Delay;; --;;
        """;

    private const string Bc = """
        {"events":[
          {"event_type":"CONSTRUCTION","severity":"MINOR","description":"Paving","roads":[{"name":"Highway 1","state":"ALL_LANES_OPEN"}]},
          {"event_type":"ROAD_CONDITION","severity":"MINOR","description":"Compact snow near Hope","roads":[{"name":"Highway 1","state":"ALL_LANES_OPEN"}],"areas":[{"name":"Lower Mainland"}]},
          {"event_type":"ROAD_CONDITION","severity":"MAJOR","description":"Ice","roads":[{"name":"Highway 16"}]},
          {"event_type":"CONSTRUCTION","severity":"MINOR","description":"Bridge work","roads":[{"name":"Highway 1","state":"CLOSED"}],"schedule":{"intervals":["2026-12-20T00:00/"]}},
          {"event_type":"CONSTRUCTION","severity":"MAJOR","description":"Avalanche control","roads":[{"name":"Highway 93","state":"CLOSED"}],"schedule":{"intervals":["2026-12-22T03:00/2026-12-22T04:00"]}},
          {"event_type":"CONSTRUCTION","severity":"MAJOR","description":"Bridge work from Gilbert Road. From 10:00 PM to 6:00 AM PDT the next day.","roads":[{"name":"Other Roads","state":"CLOSED"}],"schedule":{"intervals":["2026-09-15T05:00/2027-01-31T13:00"]}}
        ]}
        """;

    private const string Qc = """
        {"features":[
          {"properties":{"NumeroRoute":199,"NomRoute":"","NomRegion":"Bas-Saint-Laurent—Gaspésie","LocalisationDebutEN":"Cap Gridley","LocalisationFinEN":"Étang-du-Nord","CodeEtatChaussee":"Dm","DescriptionEtatChausseeEN":"Bare and wet","CodeVisibilite":"B","DescriptionVisibiliteEN":"Good"}},
          {"properties":{"NumeroRoute":132,"NomRegion":"Gaspésie","CodeEtatChaussee":"G","DescriptionEtatChausseeEN":"Icy","CodeVisibilite":"R"}}
        ]}
        """;

    private sealed class Stub : HttpMessageHandler
    {
        public int Calls;
        public bool Down;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls++;
            var body = r.RequestUri!.Host switch { "www.cbsa-asfc.gc.ca" => Csv, "api.open511.gov.bc.ca" => Bc, _ => Qc };
            return Task.FromResult(new HttpResponseMessage(Down ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 22, 2, 52, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Stub _stub = new();
    private readonly Clock _clock = new();
    private readonly WinterRoadTools _tools;

    public ServerTests()
    {
        var http = new HttpClient(_stub);
        var cache = new FeedCache(_clock);
        _tools = new(new BorderWaitService(http, cache, _clock), new RoadConditionService(http, cache, _clock));
    }

    [Fact]
    public async Task Border_reads_waits_directions_and_age()
    {
        var w = Assert.Single((await _tools.GetBorderWaits("lacolle")).Crossings);
        Assert.Equal((15, 0, "QC", 60), (w.TravellerMinutes, w.CommercialMinutes, w.Province, w.AgeMinutes));
    }

    [Fact]
    public async Task Border_missing_number_is_null_and_hours_are_added()
    {
        var bc = (await _tools.GetBorderWaits(province: "bc")).Crossings;
        Assert.Equal(70, bc[0].TravellerMinutes);
        Assert.Null(bc[1].CommercialMinutes);
    }

    [Fact]
    public void Border_changed_columns_fail() =>
        Assert.Throws<FormatException>(() => BorderWaitService.Parse("Name;; Wait\nPeace Bridge;; 5 minutes"));

    [Fact]
    public async Task Bc_matches_whole_road_numbers_and_puts_closures_first()
    {
        var r = await _tools.GetRoadConditions("BC", "Highway 1");
        Assert.Equal(["Bridge work", "Compact snow near Hope"], r.Reports.Select(x => x.Condition));
        Assert.Equal("closed now", r.Reports[0].Closure);
        Assert.Equal(3, (await _tools.GetRoadConditions("BC", "1", includeConstruction: true)).Matched);
    }

    [Fact]
    public async Task Bc_closure_follows_its_schedule()
    {
        async Task<List<string?>> Closure(string road) =>
            (await _tools.GetRoadConditions("BC", road)).Reports.Select(x => x.Closure).ToList();
        Assert.Equal(["closed at set hours"], await Closure("Gilbert Road"));
        Assert.Equal(["planned"], await Closure("93")); // 02:52, starts 03:00
        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.Equal(["closed now"], await Closure("93"));
        _clock.Now += TimeSpan.FromHours(1);
        Assert.Empty(await Closure("93"));
    }

    [Fact]
    public async Task Qc_sorts_worst_first_and_ignores_accents()
    {
        var r = await _tools.GetRoadConditions("Québec", place: "gaspesie");
        Assert.Equal(["Icy", "Bare and wet"], r.Reports.Select(x => x.Condition));
        Assert.Equal(1, (await _tools.GetRoadConditions("QC", "199")).Matched);
    }

    [Fact]
    public async Task Other_provinces_are_refused() =>
        await Assert.ThrowsAsync<McpException>(() => _tools.GetRoadConditions("ON"));

    [Fact]
    public async Task Cache_limits_calls_then_serves_old_copy_with_warning_then_fails()
    {
        await _tools.GetBorderWaits();
        await _tools.GetBorderWaits();
        Assert.Equal(1, _stub.Calls);

        _stub.Down = true;
        _clock.Now += TimeSpan.FromMinutes(10);
        Assert.NotNull((await _tools.GetBorderWaits()).Warning);

        _clock.Now += TimeSpan.FromHours(1);
        await Assert.ThrowsAsync<McpException>(() => _tools.GetBorderWaits());
    }

    [Fact]
    public async Task Real_client_can_start_the_server_and_list_tools()
    {
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new()
        {
            Command = "dotnet",
            Arguments = [typeof(WinterRoadTools).Assembly.Location],
        }));
        Assert.Equal(["get_border_waits", "get_road_conditions"], (await client.ListToolsAsync()).Select(t => t.Name).Order());
    }
}
