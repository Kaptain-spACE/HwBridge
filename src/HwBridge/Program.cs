using HwBridge;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

switch (args)
{
    // Die SID nennt den einen Benutzer, der die Werte lesen darf.
    case ["hintergrund", var sid]:
        return await Hintergrund.LaufenAsync(sid);

    // Diese vier ruft das Setup auf: die ersten beiden mit Adminrechten, die anderen als normaler Benutzer.
    case ["einrichten"]:
        return Hintergrund.NurEigeneBibliotheken() ? Einrichtung.Einrichten() : 5;
    case ["abbauen"]:
        return Hintergrund.NurEigeneBibliotheken() ? Einrichtung.Abbauen() : 5;
    case ["verbinden"]:
        return Verbindung.Verbinden();
    case ["trennen"]:
        return Verbindung.Trennen();

    // Wartet, bis Werte kommen. 0 = läuft, 10 = läuft mit Problemen, 11 = läuft nicht.
    case ["pruefen"]:
        for (var versuch = 0; versuch < 8; versuch++)
        {
            var lage = await Lage.AbfragenAsync(Rohr.Name);
            if (lage.Frisch) return lage.OhneProbleme ? 0 : 10;
            await Task.Delay(1500);
        }
        return 11;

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
        Console.Error.WriteLine("Aufruf: HwBridge.exe mcp. Eingerichtet wird HwBridge mit HwBridge-Setup.exe.");
        return 2;
}
