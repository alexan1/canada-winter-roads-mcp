using WinterRoads;

// Default: stdio, for a desktop AI app that starts the server itself.
// With --http: a stateless HTTP server at /mcp.
if (args.Contains("--http"))
{
    // Load appsettings.json from beside the program, whatever folder it is started from.
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args.Where(a => a != "--http").ToArray(),
        ContentRootPath = AppContext.BaseDirectory,
    });
    AddServices(builder.Services).WithHttpTransport();
    var app = builder.Build();
    app.MapMcp("/mcp");
    await app.RunAsync();
}
else
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory,
    });
    // stdout carries the MCP protocol, so logs must go to stderr.
    builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    AddServices(builder.Services).WithStdioServerTransport();
    await builder.Build().RunAsync();
}

static IMcpServerBuilder AddServices(IServiceCollection services)
{
    services.AddSingleton(TimeProvider.System);
    services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
    services.AddSingleton<FeedCache>();
    services.AddSingleton<BorderWaitService>();
    services.AddSingleton<RoadConditionService>();
    return services.AddMcpServer().WithTools<WinterRoadTools>();
}
