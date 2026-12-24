using HardwareBruecke;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

switch (args)
{
    case ["hintergrund"]:
        return await Hintergrund.LaufenAsync();

    case ["mcp"]:
        var bau = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        // stdout gehört allein dem MCP-Protokoll.
        bau.Logging.ClearProviders();
        bau.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        bau.Logging.SetMinimumLevel(LogLevel.Warning);
        bau.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "hardware-bruecke", Title = "Hardware-Brücke", Version = "0.1.0" };
                o.ServerInstructions = Werkzeuge.Anleitung;
            })
            .WithStdioServerTransport()
            .WithTools<Werkzeuge>();
        await bau.Build().RunAsync();
        return 0;

    default:
        Console.Error.WriteLine("Aufruf: HardwareBruecke.exe mcp | hintergrund");
        return 2;
}
