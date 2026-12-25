using System.Runtime.InteropServices;
using System.Text.Json;

namespace HwBridge;

/// <summary>
/// Der Verlauf im Arbeitsspeicher des Hintergrundteils: die letzte Stunde mit jeder Messung, dazu 24 Stunden
/// Laufzeit je Minute mit Minimum, Mittel und Maximum. Die Größe steht fest, Älteres wird überschrieben.
/// </summary>
internal sealed class Verlauf(int feinPlaetze = 1800, int minutenPlaetze = 1440)
{
    private sealed class Reihe(Messpunkt sensor, int fein, int minuten)
    {
        public Messpunkt Sensor = sensor;
        public readonly float[] Fein = Leer(fein), Min = Leer(minuten), Mittel = Leer(minuten), Max = Leer(minuten);
        public Statistik Offen = new();
        public long ZuletztInMinute;

        private static float[] Leer(int anzahl)
        {
            var werte = new float[anzahl];
            Array.Fill(werte, float.NaN);
            return werte;
        }
    }

    private readonly Lock _schloss = new();
    private readonly List<Reihe> _reihen = [];
    private readonly Dictionary<string, Reihe> _nachId = [];
    private readonly long[] _feinZeit = new long[feinPlaetze], _minutenZeit = new long[minutenPlaetze];
    private long _feinAnzahl, _minutenAnzahl;
    private long? _offeneMinute;

    public void Aufnehmen(Schnappschuss s)
    {
        lock (_schloss)
        {
            var zeit = s.Time.ToUnixTimeMilliseconds();
            var minute = zeit - zeit % Aufzeichnung.Minute;
            // Der Zeitabgleich stellt die Uhr manchmal kurz zurück: Dann gehört die Messung noch zur offenen Minute.
            if (_offeneMinute is { } offen && offen != minute)
            {
                if (offen - minute == Aufzeichnung.Minute) minute = offen;
                else MinuteAbschliessen(offen);
            }
            _offeneMinute = minute;

            var platz = (int)(_feinAnzahl++ % feinPlaetze);
            _feinZeit[platz] = zeit;
            foreach (var r in _reihen) r.Fein[platz] = float.NaN;

            foreach (var p in s.Sensors)
            {
                if (Einordnung.IstFest(p.Type)) continue;
                if (!_nachId.TryGetValue(p.Id, out var r))
                {
                    r = new Reihe(Angaben(p), feinPlaetze, minutenPlaetze);
                    _nachId[p.Id] = r;
                    _reihen.Add(r);
                }
                // Kommt ein zweites gleiches Gerät dazu, heißt das erste ab dann „… #1“.
                else if ((r.Sensor.Hardware, r.Sensor.Name, r.Sensor.Note) != (p.Hardware, p.Name, p.Note)) r.Sensor = Angaben(p);
                r.ZuletztInMinute = _minutenAnzahl;
                r.Fein[platz] = AlsFloat(p.Value);
                r.Offen.Aufnehmen(p.Value);
            }
        }
    }

    private static Messpunkt Angaben(Messpunkt p) => p with { Value = null, Min = null, Max = null, Avg = null };

    private void MinuteAbschliessen(long minute)
    {
        var platz = (int)(_minutenAnzahl++ % minutenPlaetze);
        _minutenZeit[platz] = minute;
        foreach (var r in _reihen)
        {
            (r.Min[platz], r.Mittel[platz], r.Max[platz]) = (AlsFloat(r.Offen.Min), AlsFloat(r.Offen.Mittel), AlsFloat(r.Offen.Max));
            r.Offen = new Statistik();
        }
        // Ein ausgebautes Gerät verschwindet, sobald kein Wert von ihm mehr übrig ist.
        _reihen.RemoveAll(r => r.ZuletztInMinute < _minutenAnzahl - minutenPlaetze && _nachId.Remove(r.Sensor.Id));
    }

    private static float AlsFloat(double? wert) => wert is { } w ? (float)w : float.NaN;

    /// <summary>Alles, älteste Werte zuerst; die angefangene Minute steht am Ende. Null, solange nichts gemessen ist.</summary>
    public Aufzeichnung? Auszug()
    {
        lock (_schloss)
        {
            if (_offeneMinute is not { } offen) return null;
            return new Aufzeichnung(
                Geordnet(_feinZeit, _feinAnzahl),
                [.. Geordnet(_minutenZeit, _minutenAnzahl), offen],
                _reihen.Select(r => r.Sensor).ToList(),
                _reihen.Select(r => new Werte(
                    Geordnet(r.Fein, _feinAnzahl),
                    [.. Geordnet(r.Min, _minutenAnzahl), AlsFloat(r.Offen.Min)],
                    [.. Geordnet(r.Mittel, _minutenAnzahl), AlsFloat(r.Offen.Mittel)],
                    [.. Geordnet(r.Max, _minutenAnzahl), AlsFloat(r.Offen.Max)])).ToList());
        }
    }

    private static T[] Geordnet<T>(T[] ring, long anzahl)
    {
        if (anzahl <= ring.Length) return ring[..(int)anzahl];
        var anfang = (int)(anzahl % ring.Length);
        return [.. ring.AsSpan(anfang), .. ring.AsSpan(0, anfang)];
    }
}

/// <summary>Werte eines Sensors; NaN heißt: nicht gelesen.</summary>
internal sealed record Werte(float[] Fein, float[] Min, float[] Mittel, float[] Max);

/// <summary>Der Verlauf, wie er über die Pipe geht. Zeiten sind Millisekunden seit 1970 (UTC).</summary>
internal sealed record Aufzeichnung(long[] Fein, long[] Minuten, IReadOnlyList<Messpunkt> Sensoren, IReadOnlyList<Werte> Werte)
{
    public const long Minute = 60_000;
    private const int Schema = 1;

    private sealed record Kopf(int Schema, long[] Fein, long[] Minuten, IReadOnlyList<Messpunkt> Sensoren);

    /// <summary>Länge des Kopfs, Kopf als JSON, dann die blanken Zahlen: als JSON wären sie ein Mehrfaches an Arbeit.</summary>
    public byte[] AlsBytes()
    {
        var kopf = JsonSerializer.SerializeToUtf8Bytes(new Kopf(Schema, Fein, Minuten, Sensoren), Json.Optionen);
        var daten = new byte[4 + kopf.Length + Sensoren.Count * (Fein.Length + 3 * Minuten.Length) * sizeof(float)];
        BitConverter.TryWriteBytes(daten, kopf.Length);
        kopf.CopyTo(daten, 4);
        var rest = daten.AsSpan(4 + kopf.Length);
        foreach (var w in Werte)
            foreach (var teil in new[] { w.Fein, w.Min, w.Mittel, w.Max })
            {
                var bytes = MemoryMarshal.AsBytes<float>(teil);
                bytes.CopyTo(rest);
                rest = rest[bytes.Length..];
            }
        return daten;
    }

    public static Aufzeichnung Aus(byte[] daten)
    {
        var laenge = daten.Length >= 4 ? BitConverter.ToInt32(daten) : -1;
        if (laenge < 0 || laenge > daten.Length - 4) throw new JsonException("history header");
        var kopf = JsonSerializer.Deserialize<Kopf>(daten.AsSpan(4, laenge), Json.Optionen)!;
        if (kopf.Schema != Schema) throw Rohr.AndereFassung();

        var zahlen = MemoryMarshal.Cast<byte, float>(daten.AsSpan(4 + laenge));
        if (zahlen.Length != (long)kopf.Sensoren.Count * (kopf.Fein.Length + 3L * kopf.Minuten.Length)) throw new JsonException("history length");
        var werte = new List<Werte>(kopf.Sensoren.Count);
        foreach (var _ in kopf.Sensoren)
            werte.Add(new Werte(Nimm(ref zahlen, kopf.Fein.Length), Nimm(ref zahlen, kopf.Minuten.Length),
                Nimm(ref zahlen, kopf.Minuten.Length), Nimm(ref zahlen, kopf.Minuten.Length)));
        return new Aufzeichnung(kopf.Fein, kopf.Minuten, kopf.Sensoren, werte);

        static float[] Nimm(ref Span<float> rest, int anzahl)
        {
            var teil = rest[..anzahl].ToArray();
            rest = rest[anzahl..];
            return teil;
        }
    }
}

/// <summary>Formt den Verlauf zur Antwort: gemeinsame Zeitachse, je Sensor eine Zahlenreihe.</summary>
internal static class Rueckblick
{
    public const int HoechstensMinuten = 1440, HoechstensPunkte = 1440, HoechstensSensoren = 40;

    /// <summary>So viele Zeitpunkte über alle Sensoren zusammen, damit die Antwort lesbar bleibt.</summary>
    private const int PunkteGesamt = 1500;

    /// <summary>Kommt so lange nichts Neues, steht der Hintergrundteil, und der Verlauf endet in der Vergangenheit.</summary>
    private const long VeraltetNach = 15_000;

    public static object Antwort(
        Aufzeichnung a, string? hardware, string? name, string[]? typen, int minuten, int endeVorMinuten, int punkte, DateTimeOffset jetzt)
    {
        var gesucht = Auswahl.Filtern(a.Sensoren, hardware, name, typen).Select(p => p.Id).ToHashSet();
        var treffer = Enumerable.Range(0, a.Sensoren.Count).Where(i => gesucht.Contains(a.Sensoren[i].Id)).ToList();
        if (treffer.Count == 0)
            throw new ArgumentException("No recorded sensor matches these filters. Fixed values such as limits and timings have no history. Use list_sensors to see the names.");
        if (treffer.Count > HoechstensSensoren)
            throw new ArgumentException($"{treffer.Count} sensors match, at most {HoechstensSensoren} fit into one answer. Narrow the filters.");

        minuten = Math.Clamp(minuten, 1, HoechstensMinuten);
        punkte = Math.Min(Math.Clamp(punkte, 2, HoechstensPunkte), PunkteGesamt / treffer.Count);
        var ende = jetzt.ToUnixTimeMilliseconds() - Math.Max(0, endeVorMinuten) * Aufzeichnung.Minute;
        var anfang = ende - minuten * Aufzeichnung.Minute;

        // Jede einzelne Messung, wenn sie den Zeitraum abdecken oder es ohnehin nichts Älteres gibt. Ein Sechzigstel Spielraum,
        // weil „die letzten 60 Minuten“ sonst immer um Sekunden an der ältesten Messung vorbeigingen.
        var nichtsAelteres = a.Minuten[0] > a.Fein[0] - Aufzeichnung.Minute;
        var fein = nichtsAelteres || a.Fein[0] <= anfang + minuten * Aufzeichnung.Minute / 60;
        var beginn = nichtsAelteres ? a.Fein[0] : a.Minuten[0];
        var zeiten = fein ? a.Fein : a.Minuten;
        if (!fein) anfang -= anfang % Aufzeichnung.Minute;
        var stellen = Enumerable.Range(0, zeiten.Length).Where(i => zeiten[i] >= anfang && zeiten[i] <= ende)
            .OrderBy(i => zeiten[i]).ToList(); // nach einer zurückgestellten Uhr liegen sie nicht der Reihe nach
        if (stellen.Count == 0)
            throw new ArgumentException($"Nothing was recorded in this period. The history starts at {Ortszeit(beginn):yyyy-MM-dd HH:mm zzz} and ends now.");

        // Reichen die Punkte, bleibt jede Messung für sich; sonst fasst ein Schritt mehrere zusammen.
        var einzeln = stellen.Count <= punkte;
        var erste = zeiten[stellen[0]];
        var takt = fein ? 2000 : Aufzeichnung.Minute; // so oft kommt ein Wert; krumme Schritte fassten mal mehr, mal weniger zusammen
        var schritt = Math.Max(takt, (long)Math.Ceiling((zeiten[stellen[^1]] - erste + 1) / (double)punkte / takt) * takt);
        var gruppen = einzeln ? stellen.Select(i => new List<int> { i }).ToList()
            : stellen.GroupBy(i => (zeiten[i] - erste) / schritt).OrderBy(g => g.Key).Select(g => g.ToList()).ToList();
        var nurWerte = fein && einzeln;

        return new
        {
            from = Ortszeit(erste),
            to = Ortszeit(zeiten[stellen[^1]]),
            recorded_since = Ortszeit(beginn),
            stale = jetzt.ToUnixTimeMilliseconds() - a.Fein[^1] > VeraltetNach ? true : (bool?)null,
            source = fein ? "every reading" : "minimum, average and maximum per minute",
            step_seconds = einzeln ? (fein ? null : 60) : (long?)schritt / 1000,
            gaps = Luecken(stellen.Select(i => zeiten[i]).ToList(), fein ? 15_000 : Aufzeichnung.Minute),
            times = gruppen.Select(g => Ortszeit(einzeln ? zeiten[g[0]] : erste + (zeiten[g[0]] - erste) / schritt * schritt).ToString(fein ? "HH:mm:ss" : "HH:mm")).ToList(),
            sensors = treffer.Select(i =>
            {
                var (p, w) = (a.Sensoren[i], a.Werte[i]);
                var (min, mittel, max) = fein ? (w.Fein, w.Fein, w.Fein) : (w.Min, w.Mittel, w.Max);
                var gelesen = stellen.Where(s => !float.IsNaN(mittel[s])).ToList();
                var tief = gelesen.Count > 0 ? gelesen.MinBy(s => min[s]) : (int?)null;
                var hoch = gelesen.Count > 0 ? gelesen.MaxBy(s => max[s]) : (int?)null;
                return new
                {
                    hardware = p.Hardware,
                    name = p.Name,
                    type = p.Type,
                    unit = p.Unit.Length > 0 ? p.Unit : null,
                    note = p.Note,
                    lowest = tief is { } t ? Zahl(min[t]) : null,
                    lowest_at = tief is { } t2 ? Ortszeit(zeiten[t2]) : (DateTimeOffset?)null,
                    highest = hoch is { } h ? Zahl(max[h]) : null,
                    highest_at = hoch is { } h2 ? Ortszeit(zeiten[h2]) : (DateTimeOffset?)null,
                    average = gelesen.Count > 0 ? Zahl(gelesen.Average(s => mittel[s])) : null,
                    values = nurWerte ? Spalte(gruppen, mittel, x => x.Average()) : null,
                    min = nurWerte ? null : Spalte(gruppen, min, x => x.Min()),
                    avg = nurWerte ? null : Spalte(gruppen, mittel, x => x.Average()),
                    max = nurWerte ? null : Spalte(gruppen, max, x => x.Max()),
                };
            }).ToList(),
        };
    }

    private static List<double?> Spalte(List<List<int>> gruppen, float[] werte, Func<IEnumerable<float>, float> fassen) =>
        gruppen.Select(g =>
        {
            var da = g.Select(i => werte[i]).Where(w => !float.IsNaN(w)).ToList();
            return da.Count == 0 ? null : Zahl(fassen(da));
        }).ToList();

    /// <summary>Zeiten ohne Messung (PC aus, Standby): Ohne den Hinweis sähe der Verlauf lückenlos aus.</summary>
    private static List<object>? Luecken(List<long> zeiten, long erlaubt)
    {
        var liste = zeiten.Zip(zeiten.Skip(1)).Where(x => x.Second - x.First > erlaubt)
            .Select(x => (object)new { from = Ortszeit(x.First), to = Ortszeit(x.Second) }).Take(20).ToList();
        return liste.Count > 0 ? liste : null;
    }

    private static double? Zahl(double wert) => Ausgabe.Runden(wert);

    internal static DateTimeOffset Ortszeit(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime();
}
