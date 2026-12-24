using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace HwBridge;

/// <summary>
/// Übersetzt die Sensoren der Bibliothek in Typ, Einheit und Wert.
/// Hier stehen auch die bekannten Fehlwerte: Ein falscher Wert ist schlimmer als keiner.
/// </summary>
internal static partial class Einordnung
{
    /// <summary>Alle Typen, nach denen gefiltert werden kann.</summary>
    public static readonly string[] Typen =
    [
        "temperature", "power", "clock", "fan", "control", "voltage", "current", "load",
        "data", "throughput", "level", "factor", "timing", "energy", "limit", "other",
    ];

    public static (string Typ, string Einheit) TypUndEinheit(SensorType art, string name)
    {
        // Feste Grenzwerte und Auflösungen sind keine Messwerte. Als Temperatur geführt
        // würden sie jede Frage nach dem heißesten Bauteil verfälschen.
        if (art == SensorType.Temperature && Grenzwert().IsMatch(name)) return ("limit", "°C");

        return art switch
        {
            SensorType.Temperature => ("temperature", "°C"),
            SensorType.Power => ("power", "W"),
            SensorType.Clock => ("clock", "MHz"),
            SensorType.Fan => ("fan", "RPM"),
            SensorType.Control => ("control", "%"),
            SensorType.Voltage => ("voltage", "V"),
            SensorType.Current => ("current", "A"),
            SensorType.Load => ("load", "%"),
            SensorType.Data => ("data", "GB"),
            SensorType.SmallData => ("data", "MB"),
            SensorType.Throughput => ("throughput", "B/s"),
            SensorType.Level => ("level", "%"),
            SensorType.Factor => ("factor", Faktoreinheit(name)),
            SensorType.Timing => ("timing", "ns"),
            SensorType.Energy => ("energy", "mWh"),
            _ => ("other", ""),
        };
    }

    /// <summary>Unter "Factor" führt die Bibliothek auch Zählerstände.</summary>
    private static string Faktoreinheit(string name) => name switch
    {
        "Power On Hours" => "h",
        "Power On Count" => "starts",
        "Fullscreen FPS" => "FPS",
        _ when Kern().IsMatch(name) => "x bus clock",
        _ => "",
    };

    /// <summary>Feste Angaben, bei denen Minimum, Maximum und Mittel nichts aussagen.</summary>
    public static bool IstFest(string typ) => typ is "limit" or "timing";

    /// <summary>
    /// Bereinigt einen Rohwert. Liefert null als Wert, wenn es keinen brauchbaren gibt,
    /// und <c>Weglassen</c>, wenn der Sensor gar nicht erscheinen soll.
    /// </summary>
    public static (double? Wert, string? Hinweis, bool Weglassen) Bereinigen(
        HardwareType art, string hardware, string board, string name, string typ, float? roh)
    {
        // Ohne eigenen Messwert meldet die Grafik im Ryzen die Leistung der CPU-Kerne: 60 W bei 0 % Grafiklast,
        // sobald die CPU rechnet (gemessen am 24.12.2026, 9800X3D).
        if (art == HardwareType.GpuAmd && typ == "power" && name == "GPU Core" && hardware.StartsWith("AMD Radeon(TM) Graphics", StringComparison.Ordinal))
            return (null, null, true);

        // AM5-Prozessoren melden die Kernspannung in einem neuen Format; die Bibliothek (0.9.6)
        // rechnet noch mit der alten Formel und zeigt z. B. 0,39 V statt gut 1 V.
        if (typ == "voltage" && KernVid().IsMatch(name) && Am5Prozessor().IsMatch(hardware))
            return (null, null, true);

        if (roh is not { } r || !float.IsFinite(r)) return (null, null, false);
        var wert = (double)r;

        // Scheitert das Auslesen, kommt 0 °C heraus. Beim Abstand zur Höchsttemperatur (Intel) ist 0 dagegen echt.
        if (art == HardwareType.Cpu && typ == "temperature" && wert == 0 && !name.Contains("Distance", StringComparison.Ordinal))
            return (null, null, false);

        // Die Bibliothek meldet "kein Bild" als -1.
        if (typ == "factor" && wert < 0) return (null, null, false);

        // Dieses Board kennt die Bibliothek nicht und verdoppelt den Vcore.
        // Faktor am 24.12.2026 gegen HWMonitor 1.68 bestimmt (2,384 V gegen 1,208 V).
        if (typ == "voltage" && name == "Vcore" && board == "ASRock B650 PG Lightning")
            return (Math.Round(wert * 0.5, 3), "corrected by factor 0.5 for this mainboard", false);

        return (Math.Round(wert, 3), null, false);
    }

    [GeneratedRegex(@"\b(Limit|Resolution)\b|^(Warning|Critical) Temperature$")]
    private static partial Regex Grenzwert();

    [GeneratedRegex(@"^Core #\d+$")]
    private static partial Regex Kern();

    [GeneratedRegex(@"^Core #\d+ VID$")]
    private static partial Regex KernVid();

    [GeneratedRegex(@"Ryzen \d (PRO )?[789]\d{3}")]
    private static partial Regex Am5Prozessor();
}
