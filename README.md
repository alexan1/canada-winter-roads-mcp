# Canada winter roads MCP server

A small MCP server in C# that lets an AI app answer "can I drive there today?" from official Canadian data.

| Tool | What it answers |
| --- | --- |
| `get_border_waits` | Waits to enter Canada from the US by land, for travellers and trucks |
| `get_road_conditions` | Highway reports for BC (closures, incidents, winter conditions) and Quebec (winter surface and visibility) |

No API key is needed. Each source is downloaded at most once every five minutes.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). In this folder:

    dotnet publish src/WinterRoads -c Release -o publish

Then add the server to your AI app. For Claude Desktop, open Settings > Developer > Edit Config, add this with your own full path, and restart the app:

    {
      "mcpServers": {
        "winter-roads": {
          "command": "dotnet",
          "args": ["C:\\path\\to\\canada-winter-roads-mcp\\publish\\WinterRoads.dll"]
        }
      }
    }

Try asking: "How long is the wait at the Peace Bridge?" or "How is Highway 1 in BC right now?"

To run it over HTTP instead, use `dotnet publish/WinterRoads.dll --http`. The address is `http://localhost:5000/mcp`.

## Before hosting it publicly

- `AllowedHosts` in `appsettings.json` accepts only localhost. Add your own domain.
- There is no sign-in or per-user rate limit. Add a rate limit first.

## Limits

- It covers waits entering Canada only. The Canadian feed has no US-bound waits.
- DriveBC lists events. Check whether a closure is marked as closed now, closed at set hours, or planned. No report for a road does not mean the road is clear.
- Quebec data covers winter surface and visibility, not closures or accidents.
- Check official sources before you drive.

## Tests

    dotnet test

## Data sources

- Contains information licensed under the [Open Government Licence - Canada](https://open.canada.ca/en/open-government-licence-canada): [CBSA border wait times](https://open.canada.ca/data/en/dataset/d4a716f5-a2fc-4c3c-88ed-451fe05900e4).
- Contains information licensed under the Open Government Licence - British Columbia: [DriveBC Open511](https://api.open511.gov.bc.ca/help).
- Ministère des Transports et de la Mobilité durable du Québec, [winter road conditions](https://www.donneesquebec.ca/recherche/dataset/condition-routiere-hivernale-du-reseau-routier-mtq), CC BY 4.0.
