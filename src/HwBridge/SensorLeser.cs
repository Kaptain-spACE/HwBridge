using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace HwBridge;

/// <summary>Liest die Hardware aus. Nur der Hintergrundteil benutzt diese Klasse.</summary>
internal sealed partial class SensorLeser : IDisposable
{
    /// <summary>RAM-Riegel und Laufwerke ändern sich langsam und werden seltener gefragt.</summary>
    private static readonly TimeSpan RamTakt = TimeSpan.FromSeconds(10), LaufwerkTakt = TimeSpan.FromMinutes(1);

    public const string GrafikRuht = "not read on battery power, so the graphics card can sleep";

    private readonly Computer _computer = new();

    private readonly DateTimeOffset _gestartet = DateTimeOffset.Now;
    private readonly double _taktSekunden;
    private readonly Dictionary<string, Statistik> _statistik = [];
    private readonly Dictionary<string, DateTimeOffset> _zuletzt = [];
    private readonly Dictionary<string, string> _fehler = [];
    private readonly string _board;

    /// <summary>Wie lange der PC bis zur letzten Abfrage des Laufwerks insgesamt geschlafen hatte.</summary>
    private readonly Dictionary<string, long> _schlafBeimLesen = [];
    private readonly HashSet<string> _aktivitaetFalsch = [];

    public SensorLeser(TimeSpan takt) : this(takt, oeffnen: true) { }

    /// <summary>Ohne Öffnen nur für Tests mit nachgestellten Geräten.</summary>
    internal SensorLeser(TimeSpan takt, bool oeffnen)
    {
        _taktSekunden = takt.TotalSeconds;
        _board = "";
        if (!oeffnen) return;
        _computer.Open();
        // Lüftersteuerungen und Netzteile mit USB-Anschluss (IsControllerEnabled, IsPsuEnabled) bleiben aus,
        // damit der Teil mit Systemrechten keine Daten angesteckter Geräte verarbeitet.
        // Die CPU vor der Grafik: Intel-Grafik findet die Bibliothek nur über die CPU.
        GruppenOeffnen(
        [
            ("Mainboard", () => _computer.IsMotherboardEnabled = true),
            ("CPU", () => _computer.IsCpuEnabled = true),
            ("Memory", () => _computer.IsMemoryEnabled = true),
            ("Graphics", () => _computer.IsGpuEnabled = true),
            ("Drives", () => _computer.IsStorageEnabled = true),
        ], _fehler);
        _board = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard) is { } board
            ? Fremdtext.Saeubern(board.Name) : "";
    }

    /// <summary>Jede Gruppe für sich: Scheitert eine an unbekannter Hardware, liefern die übrigen trotzdem.</summary>
    internal static void GruppenOeffnen(IEnumerable<(string Name, Action Oeffnen)> gruppen, Dictionary<string, string> fehler)
    {
        foreach (var (name, oeffnen) in gruppen)
        {
            try { oeffnen(); }
            catch (Exception e) { fehler["gruppe/" + name] = Fehlertext(name, e); }
        }
    }

    private static string Fehlertext(string geraet, Exception e) =>
        $"{geraet}: {e.GetType().Name}: {Fremdtext.Saeubern(e.Message, Fremdtext.Meldung)}";

    /// <summary>
    /// USB-Laufwerke auslassen: Die Bibliothek weckt sie bei jeder Abfrage auf und stellt manche Gehäuse um.
    /// </summary>
    private static bool IstUsbLaufwerk(IHardware h) =>
        h is LibreHardwareMonitor.Hardware.Storage.StorageDevice { Storage.BusType: DiskInfoToolkit.Enums.Interop.StorageBusType.BusTypeUsb };

    /// <summary>Im Akkubetrieb hielte die Abfrage eine zusätzliche Grafikkarte wach.</summary>
    internal static bool Ruht(HardwareType typ, bool akkubetrieb) =>
        akkubetrieb && (typ is HardwareType.GpuNvidia or HardwareType.GpuAmd);

    private static bool ImAkkubetrieb() => GetSystemPowerStatus(out var strom) != 0 && strom.Netz == 0;

    public Schnappschuss Lesen()
    {
        var akkubetrieb = ImAkkubetrieb();
        var jetzt = DateTimeOffset.Now;
        var punkte = new List<Messpunkt>(300);

        var geraete = _computer.Hardware.Where(h => !IstUsbLaufwerk(h)).ToList();
        var namen = Ausgabe.Eindeutig(geraete.Select(h => Fremdtext.Saeubern(h.Name)).ToList());
        foreach (var (h, name) in geraete.Zip(namen))
        {
            var id = h.Identifier.ToString();
            if (Ruht(h.HardwareType, akkubetrieb))
            {
                Sammeln(h, name, punkte, neu: false, ruht: true);
            }
            else if (IstFaellig(h, id, jetzt))
            {
                try
                {
                    Aktualisieren(h);
                    _fehler.Remove(id);
                }
                catch (Exception e)
                {
                    // Ein störrisches Gerät darf die übrigen nicht mitreißen.
                    _fehler[id] = Fehlertext(name, e);
                }
                _zuletzt[id] = jetzt;
                if (h.HardwareType == HardwareType.Storage) AktivitaetPruefen(id);
                Sammeln(h, name, punkte, neu: true);
            }
            else
            {
                Sammeln(h, name, punkte, neu: false);
            }
        }

        var pawnIo = PawnIo.IsInstalled ? PawnIo.Version?.ToString() : null;
        return new Schnappschuss(
            Schnappschuss.AktuellesSchema, jetzt, _gestartet, _taktSekunden,
            Environment.IsPrivilegedProcess, pawnIo,
            Probleme(Environment.IsPrivilegedProcess, pawnIo, punkte, _fehler.Values), punkte);
    }

    public const string OhneRechte = "The background reader runs without administrator rights; CPU and mainboard sensors are unavailable.";
    public const string OhneTreiber = "The PawnIO driver is not installed; CPU and mainboard sensors are unavailable.";
    public const string OhneCpuTemperatur = "No CPU temperature could be read.";
    public const string OhneVerlauf = "The history of sensor values is unavailable; current values are not affected.";
    public const string Lesefehler = "Read error: ";

    /// <summary>Sagt offen, was fehlt, damit eine leere Antwort nicht wie „alles gut" aussieht.</summary>
    internal static List<string> Probleme(
        bool erhoeht, string? pawnIo, IEnumerable<Messpunkt> punkte, IEnumerable<string> geraetefehler)
    {
        var liste = new List<string>();
        if (!erhoeht)
            liste.Add(OhneRechte);
        if (pawnIo is null)
            liste.Add(OhneTreiber);
        if (erhoeht && pawnIo is not null &&
            !punkte.Any(p => p.Type == "temperature" && p.Value > 0 && p.Id.Contains("cpu/", StringComparison.Ordinal)))
            liste.Add(OhneCpuTemperatur);
        liste.AddRange(geraetefehler.Select(f => Lesefehler + f));
        return liste;
    }

    private bool IstFaellig(IHardware h, string id, DateTimeOffset jetzt)
    {
        var takt = h.HardwareType == HardwareType.Storage ? LaufwerkTakt
            : id.StartsWith("/memory/dimm", StringComparison.Ordinal) ? RamTakt : TimeSpan.Zero;
        if (takt == TimeSpan.Zero || !_zuletzt.TryGetValue(id, out var zuletzt)) return true;
        var vergangen = jetzt - zuletzt;
        // Eine zurückgestellte Uhr darf die Abfrage nicht anhalten.
        return vergangen >= takt || vergangen < TimeSpan.Zero;
    }

    /// <summary>
    /// Die Bibliothek rechnet Aktivität und Datenrate aus dem Abstand zur vorigen Abfrage. Bei der ersten fehlt die
    /// vorige, und Standby zählt sie mit: Die Aktivität kommt dann fälschlich auf bis zu 100 %, die Rate fast auf null.
    /// </summary>
    internal void AktivitaetPruefen(string id)
    {
        var schlaf = Schlafzeit();
        long? vorher = _schlafBeimLesen.TryGetValue(id, out var v) ? v : null;
        if (AktivitaetIstFalsch(vorher, schlaf)) _aktivitaetFalsch.Add(id);
        else _aktivitaetFalsch.Remove(id);
        _schlafBeimLesen[id] = schlaf;
    }

    internal static bool AktivitaetIstFalsch(long? schlafVorher, long schlafJetzt) =>
        schlafVorher is not { } vorher || schlafJetzt - vorher > 1000;

    /// <summary>Millisekunden im Standby seit dem Start von Windows.</summary>
    internal static long Schlafzeit()
    {
        QueryUnbiasedInterruptTime(out var wach);
        return (long)GetTickCount64() - (long)(wach / 10_000);
    }

    private static void Aktualisieren(IHardware h)
    {
        h.Update();
        foreach (var u in h.SubHardware) Aktualisieren(u);
    }

    internal void Sammeln(IHardware h, string hardware, List<Messpunkt> punkte, bool neu, bool ruht = false)
    {
        var aktivitaetFalsch = _aktivitaetFalsch.Contains(h.Identifier.ToString());
        var sensoren = h.Sensors.Select(s =>
        {
            var name = Fremdtext.Saeubern(s.Name);
            var (typ, einheit) = Einordnung.TypUndEinheit(s.SensorType, name);
            return (Sensor: s, Name: name, Typ: typ, Einheit: einheit,
                Bereinigt: Einordnung.Bereinigen(h.HardwareType, hardware, _board, name, typ, s.Value));
        }).Where(x => !x.Bereinigt.Weglassen).ToList();

        // Die NVIDIA-Karte hat sechs "D3D Copy". Nummeriert wird nach dem festen Platz des Sensors.
        var namen = sensoren.GroupBy(x => x.Typ).SelectMany(g =>
        {
            var reihe = g.OrderBy(x => x.Sensor.Index).ToList();
            return reihe.Zip(Ausgabe.Eindeutig(reihe.Select(x => x.Name).ToList()), (x, n) => (x.Sensor, Name: n));
        }).ToDictionary(x => x.Sensor, x => x.Name);

        foreach (var (s, rohname, typ, einheit, (wert0, hinweis0, _)) in sensoren)
        {
            var (wert, hinweis) = ruht ? (null, GrafikRuht) : (wert0, hinweis0);
            if (aktivitaetFalsch && (typ == "throughput" || (typ == "load" && rohname.EndsWith(" Activity", StringComparison.Ordinal)))) wert = null;

            var name = namen[s];
            // Die Bibliothek vergibt Kennungen doppelt ("GPU Bus" und "GPU Memory"); erst mit dem Namen sind sie eindeutig.
            var id = $"{s.Identifier} {rohname}";
            if (Einordnung.IstFest(typ))
            {
                punkte.Add(new Messpunkt(id, hardware, name, typ, einheit, wert, Note: hinweis));
                continue;
            }

            if (!_statistik.TryGetValue(id, out var statistik)) _statistik[id] = statistik = new Statistik();
            if (neu) statistik.Aufnehmen(wert);
            punkte.Add(new Messpunkt(id, hardware, name, typ, einheit, wert,
                statistik.Min, statistik.Max, statistik.Mittel, hinweis));
        }

        var teile = Ausgabe.Eindeutig(h.SubHardware.Select(u => Fremdtext.Saeubern(u.Name)).ToList());
        foreach (var (u, teil) in h.SubHardware.Zip(teile)) Sammeln(u, $"{hardware} / {teil}", punkte, neu, ruht);
    }

    public void Dispose() => _computer.Close();

    [StructLayout(LayoutKind.Sequential)]
    private struct Stromversorgung
    {
        public byte Netz, Akku, Ladung, Sparmodus;
        public uint Restzeit, Vollzeit;
    }

    [LibraryImport("kernel32.dll")]
    private static partial int GetSystemPowerStatus(out Stromversorgung strom);

    [LibraryImport("kernel32.dll")]
    private static partial ulong GetTickCount64();

    [LibraryImport("kernel32.dll")]
    private static partial int QueryUnbiasedInterruptTime(out ulong hundertNanosekunden);
}
