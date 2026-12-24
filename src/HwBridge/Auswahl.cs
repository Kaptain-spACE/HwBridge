namespace HwBridge;

/// <summary>Filtern und Zusammenfassen von Messpunkten; reine Funktionen ohne Zugriff auf Hardware.</summary>
internal static class Auswahl
{
    public static List<Messpunkt> Filtern(
        IEnumerable<Messpunkt> punkte, string? hardware, string? name, string[]? typen)
    {
        var gesucht = typen?.Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length > 0).ToHashSet();
        var unbekannt = gesucht?.Except(Einordnung.Typen).ToList();
        if (unbekannt is { Count: > 0 })
            throw new ArgumentException(
                $"Unknown sensor type: {string.Join(", ", unbekannt)}. Valid types: {string.Join(", ", Einordnung.Typen)}.");

        return punkte.Where(p =>
            Enthaelt(p.Hardware, hardware) &&
            Enthaelt(p.Name, name) &&
            (gesucht is not { Count: > 0 } || gesucht.Contains(p.Type))).ToList();
    }

    public static bool Enthaelt(string text, string? teil) =>
        string.IsNullOrWhiteSpace(teil) || text.Contains(teil.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Fasst mehrere Schnappschüsse je Sensor zusammen.</summary>
    public static List<Beobachtung> Beobachten(
        IReadOnlyList<Schnappschuss> staende, IReadOnlyCollection<string> ids, bool mitWerten)
    {
        var ergebnis = new List<Beobachtung>();
        foreach (var id in ids)
        {
            var reihe = staende
                .Select(s => (s.Time, Punkt: s.Sensors.FirstOrDefault(p => p.Id == id)))
                .Where(x => x.Punkt is not null)
                .ToList();
            if (reihe.Count == 0) continue;

            var werte = reihe.Where(x => x.Punkt!.Value is not null).Select(x => (x.Time, Wert: x.Punkt!.Value!.Value)).ToList();
            var p = reihe[0].Punkt!;
            if (werte.Count == 0)
            {
                ergebnis.Add(new Beobachtung(p.Hardware, p.Name, p.Type, p.Unit));
                continue;
            }

            var tief = werte.MinBy(w => w.Wert);
            var hoch = werte.MaxBy(w => w.Wert);
            ergebnis.Add(new Beobachtung(p.Hardware, p.Name, p.Type, p.Unit,
                Ausgabe.Runden(werte[0].Wert), Ausgabe.Runden(werte[^1].Wert),
                Ausgabe.Runden(tief.Wert), tief.Time, Ausgabe.Runden(hoch.Wert), hoch.Time,
                Ausgabe.Runden(werte.Average(w => w.Wert)),
                mitWerten ? werte.Select(w => Ausgabe.Runden(w.Wert)!.Value).ToList() : null));
        }
        return ergebnis;
    }
}

internal sealed record Beobachtung(
    string Hardware, string Name, string Type, string Unit,
    double? First = null, double? Last = null,
    double? Min = null, DateTimeOffset? MinAt = null,
    double? Max = null, DateTimeOffset? MaxAt = null,
    double? Avg = null, IReadOnlyList<double>? Values = null);
