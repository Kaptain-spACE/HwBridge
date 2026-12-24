using HwBridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

switch (args)
{
    // Die SID nennt den einen Benutzer, der die Werte lesen darf.
    case ["hintergrund", var sid]:
        return await Hintergrund.LaufenAsync(sid);

    case ["symbol"]:
        // Fenster und Admin-Abfrage brauchen einen STA-Thread.
        var ergebnis = 0;
        var faden = new Thread(() => ergebnis = Symbol.Laufen());
        faden.SetApartmentState(ApartmentState.STA);
        faden.Start();
        faden.Join();
        return ergebnis;

    case ["mcp"]:
        var bau = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
        // stdout gehört allein dem MCP-Protokoll.
        bau.Logging.ClearProviders();
        bau.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        bau.Logging.SetMinimumLevel(LogLevel.Warning);
        bau.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new() { Name = "hwbridge", Title = "HwBridge", Version = typeof(Werkzeuge).Assembly.GetName().Version!.ToString(3) };
                o.ServerInstructions = Werkzeuge.Anleitung;
            })
            .WithStdioServerTransport()
            .WithTools<Werkzeuge>();
        await bau.Build().RunAsync();
        return 0;

    default:
        Console.Error.WriteLine("Aufruf: HwBridge.exe mcp | symbol | hintergrund <Benutzer-SID>");
        return 2;
}
