using System.Globalization;

namespace HwBridge;

/// <summary>Was das Symbol neben der Uhr anzeigt. Reine Übersetzung in Text, ohne Fenster und ohne Hardware.</summary>
internal sealed record Lage(bool Frisch, string Kurztext, string Bericht)
{
    public bool OhneProbleme { get; private init; }

    /// <summary>So viel nimmt Windows als Hinweistext am Symbol an.</summary>
    public const int KurztextGrenze = 127;

    /// <summary>Den ersten Text merkt sich Windows als Namen des Symbols in den Einstellungen.</summary>
    public static readonly Lage Anfang = new(false, "HwBridge", "HwBridge wird noch abgefragt.");

    public static async Task<Lage> AbfragenAsync(string rohr, bool herkunftPruefen = true)
    {
        try
        {
            return Aus(await Rohr.HolenAsync(rohr, CancellationToken.None, herkunftPruefen), DateTimeOffset.Now);
        }
        catch (NichtBereitException e)
        {
            return Aus(e.Grund);
        }
    }

    public static Lage Aus(Schnappschuss s, DateTimeOffset jetzt)
    {
        var frisch = !Werkzeuge.IstVeraltet(s, jetzt);
        var alter = Dauer(jetzt - s.Time);
        var probleme = s.Problems.Select(Deutsch).ToList();

        var kurz = frisch
            ? $"HwBridge läuft · {s.Sensors.Count} Sensoren · letzte Messung vor {alter}"
            : $"HwBridge liefert keine neuen Werte · letzte Messung vor {alter}";
        if (probleme.Count > 0) kurz += probleme.Count == 1 ? " · 1 Problem" : $" · {probleme.Count} Probleme";

        var bericht = string.Join("\n",
        [
            frisch ? "HwBridge läuft." : "HwBridge liefert keine neuen Werte. „Neu starten“ hilft meistens.",
            "",
            $"Läuft seit: {s.Started.ToLocalTime().ToString("dd.MM.yyyy, HH:mm", CultureInfo.InvariantCulture)} Uhr ({Dauer(jetzt - s.Started)})",
            $"Letzte Messung: vor {alter}",
            $"Sensoren: {s.Sensors.Count} von {s.Sensors.Select(p => p.Hardware).Distinct().Count()} Geräten",
            $"Treiber PawnIO: {s.PawnIo ?? "nicht installiert"}",
            "",
            probleme.Count == 0 ? "Probleme: keine" : "Probleme:\n" + string.Join("\n", probleme.Select(p => "• " + p)),
        ]);
        return new Lage(frisch, kurz, bericht) { OhneProbleme = probleme.Count == 0 };
    }

    public static Lage Aus(Hindernis grund) => grund switch
    {
        Hindernis.NochKeineWerte => new(false, "HwBridge startet gerade",
            "HwBridge startet gerade und hat noch keine Werte."),
        Hindernis.AndereFassung => new(false, "HwBridge wurde aktualisiert · bitte neu anmelden",
            "HwBridge wurde aktualisiert, dieses Symbol ist noch die alte Fassung.\nNach einer neuen Anmeldung passt es wieder."),
        Hindernis.FremdeQuelle => new(false, "HwBridge: Daten eines fremden Programms abgewiesen",
            "Ein anderes Programm ohne Adminrechte gibt sich als HwBridge aus.\nSeine Daten wurden verworfen. Das sollte nicht vorkommen: bitte den PC prüfen."),
        _ => new(false, "HwBridge läuft nicht · Rechtsklick, dann „Neu starten“",
            "HwBridge läuft nicht.\nMit Rechtsklick auf das Symbol und „Neu starten“ startest du es."),
    };

    /// <summary>Die Problemtexte sind für die KI auf Englisch geschrieben.</summary>
    internal static string Deutsch(string problem) => problem switch
    {
        SensorLeser.OhneRechte => "Läuft ohne Adminrechte, CPU und Mainboard sind nicht lesbar.",
        SensorLeser.OhneTreiber => "Der Treiber PawnIO fehlt, CPU und Mainboard sind nicht lesbar.",
        SensorLeser.OhneCpuTemperatur => "Die CPU-Temperatur ist nicht lesbar.",
        SensorLeser.OhneVerlauf => "Der Verlauf ist nicht verfügbar. „Neu starten“ hilft meistens.",
        _ when problem.StartsWith(SensorLeser.Lesefehler, StringComparison.Ordinal) =>
            "Lesefehler: " + problem[SensorLeser.Lesefehler.Length..],
        _ => problem,
    };

    internal static string Dauer(TimeSpan t) => t switch
    {
        _ when t < TimeSpan.Zero => "0 s",
        { TotalSeconds: < 120 } => $"{(int)t.TotalSeconds} s",
        { TotalMinutes: < 120 } => $"{(int)t.TotalMinutes} min",
        { TotalHours: < 48 } => $"{(int)t.TotalHours} h {t.Minutes} min",
        _ => $"{(int)t.TotalDays} Tage",
    };
}
