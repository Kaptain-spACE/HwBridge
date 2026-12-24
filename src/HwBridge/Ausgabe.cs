namespace HwBridge;

/// <summary>Formt Messpunkte zur Antwort: nach Typ und Einheit gruppiert, damit beides nicht an jedem Wert steht.</summary>
internal static class Ausgabe
{
    public const string OhneTimings = "fixed memory timings left out; ask with types [\"timing\"]";

    public static object Sensoren(
        Schnappschuss s, string? hardware, string? name, string[]? typen, bool statistik, int ab, int hoechstens, DateTimeOffset jetzt)
    {
        var treffer = Auswahl.Filtern(s.Sensors, hardware, name, typen);
        // Feste Angaben der RAM-Riegel ändern sich nie: nur, wenn jemand danach fragt.
        var ausgelassen = 0;
        if (string.IsNullOrWhiteSpace(name) && typen?.Any(t => !string.IsNullOrWhiteSpace(t)) != true)
            ausgelassen = treffer.RemoveAll(p => p.Type == "timing");

        ab = Math.Max(0, ab);
        var seite = treffer.Skip(ab).Take(hoechstens).ToList();
        var naechste = ab + seite.Count;
        return new
        {
            time = s.Time,
            stale = Werkzeuge.IstVeraltet(s, jetzt) ? true : (bool?)null,
            problems = s.Problems.Count > 0 ? s.Problems : null,
            matched = treffer.Count,
            next_offset = naechste < treffer.Count ? naechste : (int?)null,
            omitted = ausgelassen > 0 ? $"{ausgelassen} {OhneTimings}" : null,
            columns = statistik ? new[] { "value", "min", "max", "avg" } : null,
            hardware = seite.GroupBy(p => p.Hardware).Select(g => new
            {
                name = g.Key,
                sensors = g.GroupBy(p => (p.Type, p.Unit)).Select(t => new
                {
                    type = t.Key.Type,
                    unit = t.Key.Unit.Length > 0 ? t.Key.Unit : null,
                    values = NachNamen(t, p => Wert(p, statistik)),
                    notes = t.Any(p => p.Note is not null) ? NachNamen(t.Where(p => p.Note is not null), p => p.Note) : null,
                }).ToList(),
            }).ToList(),
        };
    }

    private static object? Wert(Messpunkt p, bool statistik)
    {
        // Ausdrücklich "unavailable" statt weglassen: Sonst sähe es aus wie vergessen.
        var wert = (object?)Runden(p.Value) ?? "unavailable";
        return statistik && !Einordnung.IstFest(p.Type) ? new[] { wert, Runden(p.Min), Runden(p.Max), Runden(p.Avg) } : wert;
    }

    private static Dictionary<string, object?> NachNamen(IEnumerable<Messpunkt> punkte, Func<Messpunkt, object?> wert)
    {
        var liste = punkte.ToList();
        return Eindeutig(liste.Select(p => p.Name).ToList()).Zip(liste).ToDictionary(x => x.First, x => wert(x.Second));
    }

    /// <summary>Vier Stellen genügen. Ab 1000 bleibt die ganze Zahl stehen, sonst würden Zählerstände verfälscht.</summary>
    public static double? Runden(double? wert)
    {
        if (wert is not { } w || w == 0) return wert;
        return Math.Round(w, Math.Clamp(3 - (int)Math.Floor(Math.Log10(Math.Abs(w))), 0, 3));
    }

    /// <summary>Mehrfach vergebene Namen durchnummerieren; einmalige bleiben, wie sie sind.</summary>
    public static List<string> Eindeutig(IReadOnlyList<string> namen)
    {
        var mehrfach = namen.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var vergeben = namen.Where(n => !mehrfach.Contains(n)).ToHashSet();
        return namen.Select(n =>
        {
            if (!mehrfach.Contains(n)) return n;
            var nummer = 1;
            while (!vergeben.Add($"{n} #{nummer}")) nummer++;
            return $"{n} #{nummer}";
        }).ToList();
    }
}
