using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace HwBridge;

/// <summary>Liest die Hardware aus. Nur der Hintergrundteil benutzt diese Klasse.</summary>
internal sealed class SensorLeser : IDisposable
{
    /// <summary>Laufwerke und RAM-Riegel ändern sich langsam und werden seltener gefragt.</summary>
    private static readonly TimeSpan LangsamerTakt = TimeSpan.FromSeconds(10);

    private readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true,
        IsMotherboardEnabled = true,
        IsStorageEnabled = true,
        // Aus, damit der Teil mit Systemrechten keine Daten angesteckter USB-Geräte verarbeitet.
        // Für Lüftersteuerungen oder Netzteile mit USB-Anschluss wieder einschalten.
        IsControllerEnabled = false,
        IsPsuEnabled = false,
    };

    private readonly DateTimeOffset _gestartet = DateTimeOffset.Now;
    private readonly double _taktSekunden;
    private readonly Dictionary<string, Statistik> _statistik = [];
    private readonly Dictionary<string, DateTimeOffset> _zuletzt = [];
    private readonly Dictionary<string, string> _fehler = [];
    private readonly string _board;

    public SensorLeser(TimeSpan takt)
    {
        _taktSekunden = takt.TotalSeconds;
        _computer.Open();
        _board = _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.Motherboard) is { } board
            ? Fremdtext.Saeubern(board.Name) : "";
    }

    public Schnappschuss Lesen()
    {
        var jetzt = DateTimeOffset.Now;
        var punkte = new List<Messpunkt>(300);

        foreach (var h in _computer.Hardware)
        {
            var id = h.Identifier.ToString();
            if (IstFaellig(h, id, jetzt))
            {
                try
                {
                    Aktualisieren(h);
                    _fehler.Remove(id);
                }
                catch (Exception e)
                {
                    // Ein störrisches Gerät darf die übrigen nicht mitreißen.
                    _fehler[id] = $"{Fremdtext.Saeubern(h.Name)}: {e.GetType().Name}: {Fremdtext.Saeubern(e.Message, Fremdtext.Meldung)}";
                }
                _zuletzt[id] = jetzt;
                Sammeln(h, Fremdtext.Saeubern(h.Name), punkte, neu: true);
            }
            else
            {
                Sammeln(h, Fremdtext.Saeubern(h.Name), punkte, neu: false);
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
        var langsam = h.HardwareType == HardwareType.Storage ||
                      id.StartsWith("/memory/dimm", StringComparison.Ordinal);
        if (!langsam || !_zuletzt.TryGetValue(id, out var zuletzt)) return true;
        var vergangen = jetzt - zuletzt;
        // Eine zurückgestellte Uhr darf die Abfrage nicht anhalten.
        return vergangen >= LangsamerTakt || vergangen < TimeSpan.Zero;
    }

    private static void Aktualisieren(IHardware h)
    {
        h.Update();
        foreach (var u in h.SubHardware) Aktualisieren(u);
    }

    private void Sammeln(IHardware h, string hardware, List<Messpunkt> punkte, bool neu)
    {
        foreach (var s in h.Sensors)
        {
            var name = Fremdtext.Saeubern(s.Name);
            var (typ, einheit) = Einordnung.TypUndEinheit(s.SensorType, name);
            var (wert, hinweis, weglassen) = Einordnung.Bereinigen(hardware, _board, name, typ, s.Value);
            if (weglassen) continue;

            var id = s.Identifier.ToString();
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

        foreach (var u in h.SubHardware) Sammeln(u, $"{hardware} / {Fremdtext.Saeubern(u.Name)}", punkte, neu);
    }

    public void Dispose() => _computer.Close();
}
