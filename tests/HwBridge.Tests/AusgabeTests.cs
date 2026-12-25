using System.Reflection;
using System.Text.Json;
using LibreHardwareMonitor.Hardware;

namespace HwBridge.Tests;

public class AusgabeTests
{
    private static JsonElement Lesen(IEnumerable<Messpunkt> punkte, string? name = null, string[]? typen = null, bool statistik = false, int hoechstens = 300)
    {
        var jetzt = DateTimeOffset.Now;
        return JsonDocument.Parse(Json.Text(Ausgabe.Sensoren(
            Proben.Stand(jetzt, punkte.ToArray()), null, name, typen, statistik, 0, hoechstens, jetzt))).RootElement;
    }

    private static JsonElement Gruppe(JsonElement antwort, string typ) =>
        antwort.GetProperty("hardware")[0].GetProperty("sensors").EnumerateArray().Single(g => g.GetProperty("type").GetString() == typ);

    [Theory]
    [InlineData(13086, 13086)]
    [InlineData(1018.868, 1019)]
    [InlineData(52.349, 52.35)]
    [InlineData(-52.349, -52.35)]
    [InlineData(0.155, 0.155)]
    [InlineData(0, 0)]
    public void Runden_verfaelscht_keine_Zaehler(double roh, double erwartet) => Assert.Equal(erwartet, Ausgabe.Runden(roh));

    [Fact]
    public void Nur_mehrfache_Namen_werden_nummeriert() =>
        Assert.Equal(["Copy #1", "3D", "Copy #3", "Copy #2"], Ausgabe.Eindeutig(["Copy", "3D", "Copy", "Copy #2"]));

    [Fact]
    public void Typ_und_Einheit_stehen_einmal_je_Gruppe()
    {
        var g = Gruppe(Lesen([Proben.Punkt("a", name: "A", wert: 50), Proben.Punkt("b", name: "B", wert: null) with { Note = "Grund" }]), "temperature");
        Assert.Equal("°C", g.GetProperty("unit").GetString());
        Assert.Equal(50, g.GetProperty("values").GetProperty("A").GetDouble());
        Assert.Equal("unavailable", g.GetProperty("values").GetProperty("B").GetString());
        Assert.Equal("Grund", g.GetProperty("notes").GetProperty("B").GetString());
    }

    [Fact]
    public void Statistik_steht_in_der_genannten_Reihenfolge()
    {
        var a = Lesen([Proben.Punkt("a", name: "A", wert: 50) with { Min = 40, Max = 70, Avg = 55 }, Proben.Punkt("l", name: "L", typ: "limit", wert: 85)], statistik: true);
        Assert.Equal(["value", "min", "max", "avg"], a.GetProperty("columns").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal([50, 40, 70, 55], Gruppe(a, "temperature").GetProperty("values").GetProperty("A").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(85, Gruppe(a, "limit").GetProperty("values").GetProperty("L").GetInt32());
    }

    [Fact]
    public void Timings_nur_auf_Nachfrage_aber_nie_stillschweigend()
    {
        Messpunkt[] p = [Proben.Punkt("a"), Proben.Punkt("t", name: "tAA", typ: "timing")];
        Assert.Equal((1, true), (Lesen(p).GetProperty("matched").GetInt32(), Lesen(p).TryGetProperty("omitted", out _)));
        foreach (var a in new[] { Lesen(p, typen: ["timing"]), Lesen(p, name: "tAA") })
        {
            Assert.Equal(1, Gruppe(a, "timing").GetProperty("values").GetProperty("tAA").GetInt32());
            Assert.False(a.TryGetProperty("omitted", out _));
        }
    }

    [Fact]
    public void Lange_Antworten_nennen_die_Fortsetzung() =>
        Assert.Equal(2, Lesen(Enumerable.Range(0, 5).Select(i => Proben.Punkt($"{i}", name: $"S{i}")), hoechstens: 2).GetProperty("next_offset").GetInt32());

    [Fact]
    public void Gleiche_Namen_in_einer_Gruppe_gehen_nicht_verloren() =>
        Assert.Equal(2, Gruppe(Lesen([Proben.Punkt("a"), Proben.Punkt("b")]), "temperature").GetProperty("values").EnumerateObject().Count());
}

/// <summary>Der Leser mit nachgestellten Geräten.</summary>
public class SammelnTests
{
    public class Nachgestellt : DispatchProxy
    {
        public Dictionary<string, object?> Werte = [];
        protected override object? Invoke(MethodInfo? m, object?[]? a) => Werte.GetValueOrDefault(m!.Name.Replace("get_", ""));

        public static T Als<T>(Dictionary<string, object?> werte) where T : class
        {
            var t = Create<T, Nachgestellt>();
            ((Nachgestellt)(object)t).Werte = werte;
            return t;
        }
    }

    private static Dictionary<string, object?> Sensor(string name, SensorType art, int index, float wert, string geraet = "gpu") => new()
    {
        ["Name"] = name, ["SensorType"] = art, ["Index"] = index, ["Value"] = (float?)wert,
        ["Identifier"] = new Identifier(geraet, art.ToString().ToLowerInvariant(), index.ToString()),
    };

    private static IHardware Geraet(HardwareType art, params Dictionary<string, object?>[] sensoren) => Nachgestellt.Als<IHardware>(new()
    {
        ["Identifier"] = new Identifier("gpu"), ["HardwareType"] = art, ["SubHardware"] = Array.Empty<IHardware>(),
        ["Sensors"] = sensoren.Select(Nachgestellt.Als<ISensor>).ToArray(),
    });

    private static List<Messpunkt> Sammeln(SensorLeser leser, IHardware h)
    {
        var punkte = new List<Messpunkt>();
        leser.Sammeln(h, "Karte", punkte, neu: true);
        return punkte;
    }

    [Fact]
    public void Doppelte_Kennung_der_Bibliothek_vermischt_keine_Werte()
    {
        using var leser = new SensorLeser(TimeSpan.FromSeconds(2), oeffnen: false);
        var p = Sammeln(leser, Geraet(HardwareType.GpuNvidia, Sensor("GPU Bus", SensorType.Load, 3, 100), Sensor("GPU Memory", SensorType.Load, 3, 10)));
        Assert.Equal([100, 10], p.Select(x => x.Max!.Value));
        Assert.Equal([100, 10], p.Select(x => x.Avg!.Value));

        var stand = Proben.Stand(DateTimeOffset.Now, p.ToArray());
        Assert.Equal([100, 10], Auswahl.Beobachten([stand], p.Select(x => x.Id).ToList(), false).Select(b => b.First!.Value));
    }

    [Fact]
    public void Gleiche_Namen_werden_nach_ihrem_Platz_nummeriert()
    {
        using var leser = new SensorLeser(TimeSpan.FromSeconds(2), oeffnen: false);
        var p = Sammeln(leser, Geraet(HardwareType.GpuNvidia, Sensor("D3D Copy", SensorType.Load, 9, 9), Sensor("D3D Copy", SensorType.Load, 8, 8),
            Sensor("GPU Core", SensorType.Load, 0, 1), Sensor("GPU Core", SensorType.Clock, 0, 2)));
        Assert.Equal(["D3D Copy #2", "D3D Copy #1", "GPU Core", "GPU Core"], p.Select(x => x.Name));
    }

    [Fact]
    public void Erste_Laufwerksaktivitaet_und_Rate_zaehlen_nicht()
    {
        using var leser = new SensorLeser(TimeSpan.FromSeconds(2), oeffnen: false);
        var h = Geraet(HardwareType.Storage, Sensor("Total Activity", SensorType.Load, 53, 100), Sensor("Used Space", SensorType.Load, 0, 57),
            Sensor("Read Rate", SensorType.Throughput, 54, 5000), Sensor("Data Read", SensorType.Data, 20, 60133));
        leser.AktivitaetPruefen(h.Identifier.ToString());
        Assert.Equal([null, 57, null, 60133], Sammeln(leser, h).Select(x => x.Value));
        leser.AktivitaetPruefen(h.Identifier.ToString());
        Assert.Equal([100, 57, 5000, 60133], Sammeln(leser, h).Select(x => x.Value));
    }

    [Theory]
    [InlineData(null, 0, true)]
    [InlineData(5000L, 5010, false)]
    [InlineData(5000L, 65_000, true)]
    public void Nach_Standby_ist_die_Aktivitaet_falsch(long? vorher, long jetzt, bool falsch) =>
        Assert.Equal(falsch, SensorLeser.AktivitaetIstFalsch(vorher, jetzt));

    [Fact]
    public void Schlafzeit_steht_still_solange_der_PC_wach_ist()
    {
        var a = SensorLeser.Schlafzeit();
        Thread.Sleep(300);
        Assert.InRange(SensorLeser.Schlafzeit() - a, -100, 100);
    }
}
