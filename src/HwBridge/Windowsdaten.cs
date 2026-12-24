using System.Globalization;
using System.Management;
using Microsoft.Win32;

namespace HwBridge;

internal sealed record Treiber(
    string Device, string? Class, string? Provider, string? Version, string? Date, int Devices = 1);

/// <summary>
/// Komponenten, BIOS und Treiber aus der Windows-Verwaltung (WMI). Braucht keine Adminrechte.
/// Seriennummern werden nicht abgefragt.
/// </summary>
internal static class Windowsdaten
{
    public static Dictionary<string, object?> Komponenten()
    {
        var ergebnis = new Dictionary<string, object?>();
        var fehler = new Dictionary<string, string>();

        // Jeder Teil für sich: Klemmt eine Abfrage, kommen die übrigen trotzdem.
        void Teil(string name, Func<object?> lesen)
        {
            try { ergebnis[name] = lesen(); }
            catch (Exception e) { fehler[name] = $"{e.GetType().Name}: {Fremdtext.Saeubern(e.Message, Fremdtext.Meldung)}"; }
        }

        Teil("system", () => Abfragen("Win32_OperatingSystem", ["Caption", "Version", "BuildNumber", "OSArchitecture", "LastBootUpTime"])
            .Select(o => new
            {
                os = Text(o, "Caption"),
                version = Text(o, "Version"),
                architecture = Text(o, "OSArchitecture"),
                last_boot = Zeitpunkt(Text(o, "LastBootUpTime")),
            }).FirstOrDefault());

        Teil("cpu", () => Abfragen("Win32_Processor", ["Name", "NumberOfCores", "NumberOfLogicalProcessors", "MaxClockSpeed", "L3CacheSize", "SocketDesignation"])
            .Select(o => new
            {
                name = Text(o, "Name"),
                cores = Zahl(o, "NumberOfCores"),
                threads = Zahl(o, "NumberOfLogicalProcessors"),
                base_clock_mhz = Zahl(o, "MaxClockSpeed"),
                l3_cache_mb = Zahl(o, "L3CacheSize") / 1024,
                socket = Text(o, "SocketDesignation"),
            }).ToList());

        Teil("mainboard", () => Abfragen("Win32_BaseBoard", ["Manufacturer", "Product", "Version"])
            .Select(o => new { manufacturer = Text(o, "Manufacturer"), model = Text(o, "Product"), version = Text(o, "Version") })
            .FirstOrDefault());

        Teil("bios", () => Abfragen("Win32_BIOS", ["Manufacturer", "SMBIOSBIOSVersion", "ReleaseDate"])
            .Select(o => new
            {
                manufacturer = Text(o, "Manufacturer"),
                version = Text(o, "SMBIOSBIOSVersion"),
                release_date = Datum(Text(o, "ReleaseDate")),
            }).FirstOrDefault());

        Teil("memory", () => Abfragen("Win32_PhysicalMemory", ["Manufacturer", "PartNumber", "Capacity", "Speed", "ConfiguredClockSpeed", "DeviceLocator", "BankLabel"])
            .Select(o => new
            {
                manufacturer = Text(o, "Manufacturer"),
                part_number = Text(o, "PartNumber"),
                size_gb = Zahl(o, "Capacity") / (1L << 30),
                rated_base_mts = Zahl(o, "Speed"),
                running_mts = Zahl(o, "ConfiguredClockSpeed"),
                slot = Text(o, "DeviceLocator"),
                bank = Text(o, "BankLabel"),
            }).ToList());

        // Die Speichergröße aus dieser Quelle ist bei mehr als 4 GB falsch und fehlt deshalb;
        // der richtige Wert steht bei den Sensoren ("GPU Memory Total").
        Teil("graphics", () =>
        {
            var monitore = Monitore.Lesen();
            return Abfragen("Win32_VideoController", ["Name", "DriverVersion", "DriverDate", "PNPDeviceID"]).Select(o => new
            {
                name = Text(o, "Name"),
                driver_version = Text(o, "DriverVersion"),
                nvidia_version = NvidiaVersion(Text(o, "Name"), Text(o, "DriverVersion")),
                driver_date = Treiberdatum(o["PNPDeviceID"] as string, Text(o, "DriverDate")),
                // Leer heißt: An dieser Karte hängt kein eingeschalteter Monitor. Fehlt die Angabe, ist es unbekannt.
                displays = Registrywert($@"{Geraete}\{o["PNPDeviceID"]}\Device Parameters", "VideoID") is string karte ? monitore[karte].ToList() : null,
            }).ToList();
        });

        Teil("drives", () => Abfragen("MSFT_PhysicalDisk", ["FriendlyName", "MediaType", "BusType", "Size", "FirmwareVersion"], @"root\Microsoft\Windows\Storage")
            .Select(o => new
            {
                name = Text(o, "FriendlyName"),
                kind = Zahl(o, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => null },
                bus = Zahl(o, "BusType") switch { 7 => "USB", 8 => "RAID", 11 => "SATA", 17 => "NVMe", { } n => $"bus type {n}", _ => null },
                size_gb = Zahl(o, "Size") / 1_000_000_000,
                firmware = Text(o, "FirmwareVersion"),
            }).ToList());

        if (fehler.Count > 0) ergebnis["errors"] = fehler;
        return ergebnis;
    }

    public static List<Treiber> TreiberListe() =>
        Zusammenfassen(Abfragen("Win32_PnPSignedDriver", ["DeviceName", "DeviceClass", "DriverProviderName", "DriverVersion", "DriverDate", "DeviceID"])
            // Ohne Version hat das Gerät keinen eigenen Treiber.
            .Where(o => Text(o, "DeviceName") is not null && Text(o, "DriverVersion") is not null)
            .Select(o => new Treiber(Text(o, "DeviceName")!, Text(o, "DeviceClass"), Text(o, "DriverProviderName"),
                Text(o, "DriverVersion"), Treiberdatum(o["DeviceID"] as string, Text(o, "DriverDate")))));

    /// <summary>Gleiche Geräte mit gleichem Treiber (etwa 16 CPU-Kerne) werden zu einer Zeile.</summary>
    internal static List<Treiber> Zusammenfassen(IEnumerable<Treiber> alle) =>
        alle.GroupBy(t => t with { Devices = 1 })
            .Select(g => g.Key with { Devices = g.Count() })
            .OrderBy(t => t.Provider, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Device, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Nur das Datum. Die Angabe ist als Mitternacht UTC gespeichert; umgerechnet in Ortszeit
    /// könnte sonst ein anderer Tag herauskommen.
    /// </summary>
    internal static string? Datum(string? wmi) =>
        wmi is { Length: >= 8 } && DateOnly.TryParseExact(wmi[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    private const string Steuerung = @"SYSTEM\CurrentControlSet", Geraete = Steuerung + @"\Enum";

    /// <summary>
    /// WMI vertauscht auf einem deutschen Windows Tag und Monat, wenn der Tag höchstens 12 ist.
    /// Richtig steht das Datum in der Registry beim Treiber.
    /// </summary>
    private static string? Treiberdatum(string? geraet, string? wmi) =>
        AusRegistry(Registrywert($@"{Geraete}\{geraet}", "Driver") is string treiber
            ? Registrywert($@"{Steuerung}\Control\Class\{treiber}", "DriverDateData") : null)
        ?? OhneVerwechslung(Datum(wmi));

    /// <summary>Mitternacht UTC als FILETIME.</summary>
    internal static string? AusRegistry(object? wert) =>
        wert is byte[] { Length: 8 } b && BitConverter.ToInt64(b) is > 0 and < 2650467743990000000 and var zeit
            ? DateTime.FromFileTimeUtc(zeit).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    /// <summary>Lieber kein Datum als eines, bei dem Tag und Monat vertauscht sein können.</summary>
    internal static string? OhneVerwechslung(string? datum) =>
        datum is not null && DateOnly.ParseExact(datum, "yyyy-MM-dd", CultureInfo.InvariantCulture) is var d && (d.Day > 12 || d.Day == d.Month)
            ? datum : null;

    private static object? Registrywert(string schluessel, string name)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(schluessel);
            return k?.GetValue(name);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static DateTimeOffset? Zeitpunkt(string? wmi) =>
        wmi is null ? null : new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(wmi));

    /// <summary>Windows zeigt 32.0.16.2147, NVIDIA nennt dieselbe Version 621.47.</summary>
    internal static string? NvidiaVersion(string? name, string? version)
    {
        if (name is null || version is null || !name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return null;
        var ziffern = version.Replace(".", "");
        return ziffern.Length >= 5 && ziffern.All(char.IsAsciiDigit) ? $"{ziffern[^5..^2]}.{ziffern[^2..]}" : null;
    }

    private static List<ManagementBaseObject> Abfragen(string klasse, string[] felder, string bereich = @"root\cimv2")
    {
        using var suche = new ManagementObjectSearcher(
            new ManagementScope(bereich), new ObjectQuery($"SELECT {string.Join(",", felder)} FROM {klasse}"),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(20) });
        using var treffer = suche.Get();
        return treffer.Cast<ManagementBaseObject>().ToList();
    }

    private static string? Text(ManagementBaseObject o, string feld) =>
        o[feld]?.ToString() is { } roh && Fremdtext.Saeubern(roh) is { Length: > 0 } t ? t : null;

    private static long? Zahl(ManagementBaseObject o, string feld) =>
        o[feld] is { } w ? Convert.ToInt64(w, CultureInfo.InvariantCulture) : null;
}
