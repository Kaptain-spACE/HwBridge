using System.Security.Principal;
using HwBridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

switch (args)
{
    // Die SID nennt den einen Benutzer, der die Werte lesen darf.
    case ["hintergrund", var sid]:
        return await Hintergrund.LaufenAsync(new SecurityIdentifier(sid));

    case ["mcp"]:
        var bau = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        // stdout gehört allein dem MCP-Protokoll.
        bau.Logging.ClearProviders();
        bau.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        bau.Logging.SetMinimumLevel(LogLevel.Warning);
        bau.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "hwbridge", Title = "HwBridge", Version = "0.1.0" };
                o.ServerInstructions = Werkzeuge.Anleitung;
            })
            .WithStdioServerTransport()
            .WithTools<Werkzeuge>();
        await bau.Build().RunAsync();
        return 0;

    default:
        Console.Error.WriteLine("Aufruf: HwBridge.exe mcp | hintergrund <Benutzer-SID>");
        return 2;
}
