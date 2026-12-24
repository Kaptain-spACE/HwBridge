using LibreHardwareMonitor.Hardware;

namespace HwBridge.Tests;

public class EinordnungTests
{
    [Theory]
    [InlineData(SensorType.Temperature, "Core (Tctl/Tdie)", "temperature", "°C")]
    [InlineData(SensorType.Temperature, "Temperature #1", "temperature", "°C")]
    [InlineData(SensorType.Temperature, "Composite Temperature", "temperature", "°C")]
    [InlineData(SensorType.Temperature, "Thermal Sensor Critical High Limit", "limit", "°C")]
    [InlineData(SensorType.Temperature, "Temperature Sensor Resolution", "limit", "°C")]
    [InlineData(SensorType.Temperature, "Warning Temperature", "limit", "°C")]
    [InlineData(SensorType.Temperature, "Critical Temperature", "limit", "°C")]
    [InlineData(SensorType.SmallData, "GPU Memory Used", "data", "MB")]
    [InlineData(SensorType.Fan, "Fan #1", "fan", "RPM")]
    public void Typ_und_Einheit(SensorType art, string name, string typ, string einheit) =>
        Assert.Equal((typ, einheit), Einordnung.TypUndEinheit(art, name));

    [Fact]
    public void Jede_Sensorart_der_Bibliothek_hat_einen_filterbaren_Typ()
    {
        foreach (var art in Enum.GetValues<SensorType>())
            Assert.Contains(Einordnung.TypUndEinheit(art, "x").Typ, Einordnung.Typen);
    }

    [Theory]
    [InlineData("AMD Ryzen 7 9800X3D", true)]
    [InlineData("AMD Ryzen 9 7950X", true)]
    [InlineData("AMD Ryzen 5 5600X", false)]
    public void Falsch_gerechnete_Kernspannung_erscheint_nicht(string cpu, bool weg) =>
        Assert.Equal(weg, Einordnung.Bereinigen(HardwareType.Cpu, cpu, "", "Core #1 VID", "voltage", 0.3875f).Weglassen);

    [Fact]
    public void Vcore_wird_nur_auf_dem_geprueften_Board_korrigiert()
    {
        var hier = Einordnung.Bereinigen(HardwareType.Motherboard, "x", "ASRock B650 PG Lightning", "Vcore", "voltage", 2.384f);
        Assert.Equal(1.192, hier.Wert);
        Assert.NotNull(hier.Hinweis);

        var anderswo = Einordnung.Bereinigen(HardwareType.Motherboard, "x", "ASRock X670E Taichi", "Vcore", "voltage", 1.2f);
        Assert.Equal(1.2, anderswo.Wert);
        Assert.Null(anderswo.Hinweis);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Unbrauchbare_Werte_werden_unbekannt_statt_null_Grad(float? roh)
    {
        var (wert, _, weg) = Einordnung.Bereinigen(HardwareType.Motherboard, "x", "", "y", "temperature", roh);
        Assert.Null(wert);
        Assert.False(weg);
    }

    [Theory]
    [InlineData(HardwareType.Cpu, "Core (Tctl/Tdie)", 0f, null)]
    [InlineData(HardwareType.Cpu, "Core (Tctl/Tdie)", 54.25f, 54.25)]
    [InlineData(HardwareType.Cpu, "CPU Core #1 Distance to TjMax", 0f, 0.0)]
    [InlineData(HardwareType.Storage, "Temperature", 0f, 0.0)]
    public void Null_Grad_an_der_CPU_ist_ein_Lesefehler(HardwareType art, string name, float roh, double? erwartet) =>
        Assert.Equal(erwartet, Einordnung.Bereinigen(art, "x", "", name, "temperature", roh).Wert);

    [Theory]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon(TM) Graphics", "GPU Core", "power", true)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon(TM) Graphics", "GPU SoC", "power", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon(TM) Graphics", "GPU Core", "load", false)]
    [InlineData(HardwareType.GpuAmd, "AMD Radeon RX 7800 XT", "GPU Core", "power", false)]
    [InlineData(HardwareType.GpuNvidia, "NVIDIA GeForce RTX 5080", "GPU Core", "power", false)]
    public void Grafik_im_Ryzen_nennt_nicht_die_CPU_Leistung_als_eigene(HardwareType art, string karte, string name, string typ, bool weg) =>
        Assert.Equal(weg, Einordnung.Bereinigen(art, karte, "", name, typ, 60f).Weglassen);

    [Theory]
    [InlineData("Power On Hours", "h")]
    [InlineData("Power On Count", "starts")]
    [InlineData("Core #8", "x bus clock")]
    [InlineData("Fullscreen FPS", "FPS")]
    [InlineData("Unbekannt", "")]
    public void Zaehler_haben_eine_Einheit(string name, string einheit) =>
        Assert.Equal(("factor", einheit), Einordnung.TypUndEinheit(SensorType.Factor, name));
}

public class StatistikTests
{
    [Fact]
    public void Luecken_zaehlen_nicht_mit()
    {
        var s = new Statistik();
        foreach (var w in new double?[] { 50, null, 70, 60 }) s.Aufnehmen(w);
        Assert.Equal((50.0, 70.0, 60.0), (s.Min!.Value, s.Max!.Value, s.Mittel!.Value));
    }

    [Fact]
    public void Ohne_Werte_bleibt_alles_unbekannt()
    {
        var s = new Statistik();
        s.Aufnehmen(null);
        Assert.Null(s.Min);
        Assert.Null(s.Mittel);
    }
}

public class ProblemeTests
{
    private static readonly Messpunkt Cpu = Proben.Punkt("/amdcpu/0/temperature/2", wert: 50);

    [Fact]
    public void Alles_in_Ordnung() => Assert.Empty(SensorLeser.Probleme(true, "2.0.1", [Cpu], []));

    [Fact]
    public void Fehlende_Rechte_und_fehlender_Treiber_werden_genannt()
    {
        var p = SensorLeser.Probleme(false, null, [], []);
        Assert.Contains(p, t => t.Contains("administrator"));
        Assert.Contains(p, t => t.Contains("PawnIO"));
    }

    [Fact]
    public void Null_Grad_gilt_nicht_als_gelesene_CPU_Temperatur() =>
        Assert.Contains(SensorLeser.Probleme(true, "2", [Cpu with { Value = 0 }], []), t => t.Contains("CPU temperature"));

    [Fact]
    public void Eine_gescheiterte_Geraetegruppe_haelt_die_uebrigen_nicht_auf()
    {
        var offen = new List<string>();
        var fehler = new Dictionary<string, string>();
        SensorLeser.GruppenOeffnen(
            [("CPU", () => offen.Add("CPU")), ("Graphics", () => throw new InvalidOperationException("kaputt")), ("Drives", () => offen.Add("Drives"))], fehler);
        Assert.Equal(["CPU", "Drives"], offen);
        Assert.Equal("Graphics: InvalidOperationException: kaputt", Assert.Single(fehler).Value);
    }

    [Theory]
    [InlineData(HardwareType.GpuNvidia, true, true)]
    [InlineData(HardwareType.GpuAmd, true, true)]
    [InlineData(HardwareType.GpuNvidia, false, false)]
    [InlineData(HardwareType.GpuAmd, false, false)]
    [InlineData(HardwareType.GpuIntel, true, false)]
    [InlineData(HardwareType.Cpu, true, false)]
    public void Nur_zusaetzliche_Grafikkarten_ruhen_und_nur_im_Akkubetrieb(HardwareType typ, bool akku, bool ruht) =>
        Assert.Equal(ruht, SensorLeser.Ruht(typ, akku));

    [Fact]
    public void Geraetefehler_kommen_durch() =>
        Assert.Contains(SensorLeser.Probleme(true, "2", [Cpu], ["SSD: kaputt"]), t => t.Contains("SSD: kaputt"));
}

public class AuswahlTests
{
    private static readonly Messpunkt[] Punkte =
    [
        Proben.Punkt("a", "AMD Ryzen 7 9800X3D", "Package", "power", 53),
        Proben.Punkt("b", "NVIDIA GeForce RTX 5080", "GPU Core", "temperature", 29),
        Proben.Punkt("c", "NVIDIA GeForce RTX 5080", "GPU Package", "power", 41),
    ];

    [Fact]
    public void Ohne_Filter_kommt_alles() => Assert.Equal(3, Auswahl.Filtern(Punkte, null, " ", []).Count);

    [Fact]
    public void Filter_wirken_zusammen_und_ohne_Gross_Klein() =>
        Assert.Equal("c", Assert.Single(Auswahl.Filtern(Punkte, "rtx", "package", ["Power"])).Id);

    [Fact]
    public void Unbekannter_Typ_wird_gemeldet_statt_leer_beantwortet()
    {
        var e = Assert.Throws<ArgumentException>(() => Auswahl.Filtern(Punkte, null, null, ["temp"]));
        Assert.Contains("temperature", e.Message);
    }

    [Fact]
    public void Beobachten_nennt_Zeitpunkt_der_Extreme()
    {
        var t = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.FromHours(1));
        var staende = new double?[] { 50, 70, null, 40 }
            .Select((w, i) => Proben.Stand(t.AddSeconds(2 * i), Proben.Punkt("x", wert: w))).ToList();

        var b = Assert.Single(Auswahl.Beobachten(staende, ["x"], mitWerten: true));
        Assert.Equal((50.0, 40.0, 40.0, 70.0), (b.First!.Value, b.Last!.Value, b.Min!.Value, b.Max!.Value));
        Assert.Equal(t.AddSeconds(2), b.MaxAt);
        Assert.Equal(t.AddSeconds(6), b.MinAt);
        Assert.Equal([50.0, 70.0, 40.0], b.Values!);
    }

    [Fact]
    public void Beobachten_ohne_jeden_Wert_bleibt_unbekannt()
    {
        var b = Assert.Single(Auswahl.Beobachten([Proben.Stand(DateTimeOffset.Now, Proben.Punkt("x", wert: null))], ["x"], true));
        Assert.Null(b.Avg);
    }
}

public class WindowsdatenTests
{
    [Theory]
    [InlineData("20260624000000.000000+000", "2026-06-24")]
    [InlineData("20251112000000.******+***", "2025-11-12")]
    [InlineData("kaputt", null)]
    [InlineData(null, null)]
    public void Datum_verschiebt_sich_nicht_durch_die_Zeitzone(string? wmi, string? erwartet) =>
        Assert.Equal(erwartet, Windowsdaten.Datum(wmi));

    [Theory]
    [InlineData("2021-01-04", null)]
    [InlineData("2026-11-28", "2026-11-28")]
    [InlineData("2025-09-09", "2025-09-09")]
    [InlineData(null, null)]
    public void Ohne_Registry_kein_womoeglich_vertauschtes_Datum(string? wmi, string? erwartet) =>
        Assert.Equal(erwartet, Windowsdaten.OhneVerwechslung(wmi));

    [Fact]
    public void Datum_aus_der_Registry()
    {
        var zeit = new DateTime(2021, 4, 1, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();
        Assert.Equal("2021-04-01", Windowsdaten.AusRegistry(BitConverter.GetBytes(zeit)));
        Assert.Null(Windowsdaten.AusRegistry(new byte[] { 1, 2 }));
        Assert.Null(Windowsdaten.AusRegistry(BitConverter.GetBytes(long.MaxValue)));
        Assert.Null(Windowsdaten.AusRegistry(null));
    }

    [Theory]
    [InlineData(@"\Registry\Machine\System\CurrentControlSet\Control\Video\{98DE7263}\0001", "{98DE7263}")]
    [InlineData("", null)]
    public void Monitor_gehoert_zur_Karte(string schluessel, string? karte) => Assert.Equal(karte, Monitore.Karte(schluessel));

    [Fact]
    public void Echte_Monitore_haben_plausible_Werte() =>
        Assert.All(Monitore.Lesen().SelectMany(m => m), m =>
        {
            Assert.Matches(@"^\d{3,5}x\d{3,5}$", m.Resolution);
            Assert.True(m.RefreshHz is null or (> 20 and < 1000));
        });

    [Theory]
    [InlineData("NVIDIA GeForce RTX 5080", "32.0.16.2147", "621.47")]
    [InlineData("AMD Radeon(TM) Graphics", "32.0.21042.62", null)]
    [InlineData("NVIDIA GeForce RTX 5080", null, null)]
    public void Nvidia_Version(string name, string? version, string? erwartet) =>
        Assert.Equal(erwartet, Windowsdaten.NvidiaVersion(name, version));

    [Fact]
    public void Gleiche_Treiber_werden_eine_Zeile()
    {
        var t = new Treiber("AMD Processor", "PROCESSOR", "Microsoft", "10.0", "2009-04-21");
        var z = Windowsdaten.Zusammenfassen([t, t, t with { Version = "11.0" }]);
        Assert.Equal([1, 2], z.Select(x => x.Devices).Order());
    }
}

public class ProgrammeTests
{
    private static readonly TimeSpan EineSekunde = TimeSpan.FromSeconds(1);

    [Fact]
    public void Cpu_Anteil_bezieht_sich_auf_alle_Kerne()
    {
        // Ein voll belegter von vier Kernen sind 25 %.
        var z = Assert.Single(Programme.Auswerten(
            [new(1, "a.exe", 0, 0, 5)], [new(1, "a.exe", EineSekunde.Ticks, 2 * 1048576, 5)], EineSekunde, 4, true));
        Assert.Equal((25.0, 2.0), (z.CpuPercent, z.MemoryMb));
    }

    [Fact]
    public void Wiederverwendete_Prozessnummer_ergibt_keinen_negativen_Anteil()
    {
        var z = Assert.Single(Programme.Auswerten(
            [new(1, "alt.exe", 900_000_000, 0, 5)], [new(1, "neu.exe", 1_000_000, 0, 99)], EineSekunde, 1, true));
        Assert.Equal(10.0, z.CpuPercent);
    }

    [Fact]
    public void Gruppieren_zaehlt_zusammen()
    {
        ProzessStand[] jetzt = [new(1, "Chrome.exe", 0, 1048576, 1), new(2, "chrome.exe", 0, 1048576, 1)];
        Assert.Equal((2, 2.0), Assert.Single(Programme.Auswerten([], jetzt, EineSekunde, 1, true)) is var z ? (z.Processes, z.MemoryMb) : default);
        Assert.Equal(2, Programme.Auswerten([], jetzt, EineSekunde, 1, false).Count);
    }

    [Fact]
    public void Der_echte_Systemaufruf_findet_diesen_Prozess_mit_plausiblen_Werten()
    {
        var ich = Assert.Single(Programme.Aufnehmen(), p => p.Pid == Environment.ProcessId);
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        Assert.Equal(p.ProcessName, Path.GetFileNameWithoutExtension(ich.Name), ignoreCase: true);
        Assert.Equal(p.StartTime.ToFileTime(), ich.Startzeit);
        Assert.InRange(ich.Arbeitsspeicher, 1 << 20, p.WorkingSet64 * 2);
        Assert.InRange(ich.Rechenzeit, 1, p.TotalProcessorTime.Ticks + TimeSpan.TicksPerSecond);
        Assert.Equal(Environment.ProcessPath, Programme.Pfad(ich.Pid), ignoreCase: true);
    }
}

public class WerkzeugeTests
{
    [Theory]
    [InlineData(3, false)]
    [InlineData(11, true)]
    public void Alte_Werte_gelten_als_veraltet(int alter, bool veraltet)
    {
        var jetzt = DateTimeOffset.Now;
        Assert.Equal(veraltet, Werkzeuge.IstVeraltet(Proben.Stand(jetzt.AddSeconds(-alter)), jetzt));
    }
}

internal static class Proben
{
    public static Messpunkt Punkt(string id, string hardware = "H", string name = "N", string typ = "temperature", double? wert = 1) =>
        new(id, hardware, name, typ, "°C", wert);

    public static Schnappschuss Stand(DateTimeOffset zeit, params Messpunkt[] punkte) =>
        new(Schnappschuss.AktuellesSchema, zeit, zeit, 2, true, "2.0", [], punkte);
}
