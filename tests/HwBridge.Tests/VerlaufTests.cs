using System.Text;
using System.Text.Json;

namespace HwBridge.Tests;

public class VerlaufTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 0, 0, 0, TimeSpan.FromHours(1));

    /// <summary>Eine Messung alle 2 Sekunden; der Wert ist die Nummer der Messung.</summary>
    private static Verlauf Gefuellt(int messungen, int fein = 1800, int minuten = 1440, DateTimeOffset? ab = null, Verlauf? weiter = null)
    {
        var v = weiter ?? new Verlauf(fein, minuten);
        for (var i = 0; i < messungen; i++)
            v.Aufnehmen(Proben.Stand((ab ?? Start).AddSeconds(2 * i), Proben.Punkt("cpu", "Ryzen", "Tctl", wert: i)));
        return v;
    }

    private static JsonElement Fragen(Aufzeichnung a, DateTimeOffset jetzt, int minuten = 60, int endeVor = 0, int punkte = 60, string? name = null) =>
        JsonDocument.Parse(Json.Text(Rueckblick.Antwort(a, null, name, null, minuten, endeVor, punkte, jetzt))).RootElement;

    private static double?[] Zahlen(JsonElement antwort, string spalte, int sensor = 0) =>
        antwort.GetProperty("sensors")[sensor].GetProperty(spalte).EnumerateArray()
            .Select(x => x.ValueKind == JsonValueKind.Null ? null : (double?)x.GetDouble()).ToArray();

    [Fact]
    public void Ohne_Messung_gibt_es_keinen_Auszug() => Assert.Null(new Verlauf().Auszug());

    [Fact]
    public void Minuten_fassen_ihre_Messungen_zusammen_und_die_offene_steht_am_Ende()
    {
        var a = Gefuellt(35).Auszug()!; // 30 Messungen in der ersten Minute, 5 in der zweiten
        Assert.Equal([Start.ToUnixTimeMilliseconds(), Start.AddMinutes(1).ToUnixTimeMilliseconds()], a.Minuten);
        Assert.Equal([0f, 30f], a.Werte[0].Min);
        Assert.Equal([14.5f, 32f], a.Werte[0].Mittel);
        Assert.Equal([29f, 34f], a.Werte[0].Max);
    }

    [Fact]
    public void Volle_Speicher_behalten_das_Neueste_in_richtiger_Reihenfolge()
    {
        var a = Gefuellt(30 * 7 + 1, fein: 10, minuten: 3).Auszug()!;
        Assert.Equal(Enumerable.Range(201, 10).Select(i => (float)i), a.Werte[0].Fein);
        Assert.Equal([120f, 150f, 180f, 210f], a.Werte[0].Min);
        Assert.Equal(a.Fein.Order(), a.Fein);
        Assert.Equal(a.Minuten.Order(), a.Minuten);
    }

    [Fact]
    public void Fehlende_Werte_und_spaet_dazugekommene_Sensoren_bleiben_Luecken()
    {
        var v = new Verlauf();
        v.Aufnehmen(Proben.Stand(Start, Proben.Punkt("a", wert: 1)));
        v.Aufnehmen(Proben.Stand(Start.AddSeconds(2), Proben.Punkt("a", wert: null), Proben.Punkt("b", wert: 5)));
        v.Aufnehmen(Proben.Stand(Start.AddSeconds(4), Proben.Punkt("b", wert: 6)));
        var a = v.Auszug()!;
        Assert.Equal([1f, float.NaN, float.NaN], a.Werte[0].Fein);
        Assert.Equal([float.NaN, 5f, 6f], a.Werte[1].Fein);
    }

    [Fact]
    public void Ausgebaute_Geraete_verschwinden_wenn_kein_Wert_mehr_da_ist()
    {
        var v = new Verlauf(10, 3);
        v.Aufnehmen(Proben.Stand(Start, Proben.Punkt("weg"), Proben.Punkt("da")));
        for (var m = 1; m <= 3; m++) v.Aufnehmen(Proben.Stand(Start.AddMinutes(m), Proben.Punkt("da")));
        Assert.Equal(["weg", "da"], v.Auszug()!.Sensoren.Select(s => s.Id));
        for (var m = 4; m <= 5; m++) v.Aufnehmen(Proben.Stand(Start.AddMinutes(m), Proben.Punkt("da")));
        Assert.Equal(["da"], v.Auszug()!.Sensoren.Select(s => s.Id));
        // Wieder eingebaut, fängt es von vorn an.
        v.Aufnehmen(Proben.Stand(Start.AddMinutes(6), Proben.Punkt("weg", wert: 9), Proben.Punkt("da")));
        Assert.Equal(9f, v.Auszug()!.Werte[1].Fein[^1]);
    }

    [Fact]
    public void Feste_Angaben_haben_keinen_Verlauf()
    {
        var v = new Verlauf();
        v.Aufnehmen(Proben.Stand(Start, Proben.Punkt("a"), Proben.Punkt("l", typ: "limit")));
        Assert.Equal(["a"], v.Auszug()!.Sensoren.Select(s => s.Id));
    }

    [Fact]
    public void Der_Weg_ueber_die_Pipe_aendert_nichts()
    {
        var a = Gefuellt(100).Auszug()!;
        var b = Aufzeichnung.Aus(a.AlsBytes());
        Assert.Equal(a.Fein, b.Fein);
        Assert.Equal(a.Minuten, b.Minuten);
        Assert.Equal(a.Sensoren, b.Sensoren);
        Assert.Equal((a.Werte[0].Fein, a.Werte[0].Min, a.Werte[0].Mittel, a.Werte[0].Max), (b.Werte[0].Fein, b.Werte[0].Min, b.Werte[0].Mittel, b.Werte[0].Max),
            EqualityComparer<(float[], float[], float[], float[])>.Create((x, y) =>
                x.Item1.SequenceEqual(y.Item1) && x.Item2.SequenceEqual(y.Item2) && x.Item3.SequenceEqual(y.Item3) && x.Item4.SequenceEqual(y.Item4)));
    }

    [Fact]
    public void Abgeschnittene_Daten_werden_abgelehnt()
    {
        var daten = Gefuellt(10).Auszug()!.AlsBytes();
        foreach (var laenge in new[] { 0, 3, 50, daten.Length - 4 })
            Assert.Throws<JsonException>(() => Aufzeichnung.Aus(daten[..laenge]));
    }

    [Fact]
    public void Kurzer_Zeitraum_zeigt_jede_einzelne_Messung()
    {
        var jetzt = Start.AddMinutes(30);
        var a = Fragen(Gefuellt(900).Auszug()!, jetzt, minuten: 1);
        Assert.Equal("every reading", a.GetProperty("source").GetString());
        Assert.Equal(Enumerable.Range(870, 30).Select(i => (double?)i), Zahlen(a, "values"));
        Assert.Equal(30, a.GetProperty("times").GetArrayLength());
        Assert.False(a.TryGetProperty("gaps", out _));
    }

    [Fact]
    public void Lange_Zeitraeume_kommen_aus_den_Minuten_und_behalten_die_Spitzen()
    {
        var v = Gefuellt(30 * 60 * 3); // drei Stunden
        var jetzt = Start.AddHours(3);
        var a = Fragen(v.Auszug()!, jetzt, minuten: 180, punkte: 10);
        Assert.StartsWith("minimum", a.GetProperty("source").GetString());
        Assert.InRange(a.GetProperty("times").GetArrayLength(), 9, 10);
        Assert.Equal(0, Zahlen(a, "min")[0]);
        Assert.Equal(5399, Zahlen(a, "max")[^1]);
        Assert.Equal(5399, a.GetProperty("sensors")[0].GetProperty("highest").GetDouble());
        Assert.Equal(1080, a.GetProperty("step_seconds").GetInt32());
    }

    [Fact]
    public void Ein_Zeitraum_in_der_Vergangenheit_ist_waehlbar()
    {
        var a = Fragen(Gefuellt(30 * 60 * 3).Auszug()!, Start.AddHours(3), minuten: 10, endeVor: 120);
        Assert.Equal(Start.AddMinutes(50), a.GetProperty("from").GetDateTimeOffset());
        Assert.Equal(Start.AddMinutes(60), a.GetProperty("to").GetDateTimeOffset());
        Assert.Equal(1500, Zahlen(a, "min")[0]);
    }

    [Fact]
    public void Standby_steht_als_Luecke_da()
    {
        var v = Gefuellt(30 * 10);
        Gefuellt(30 * 10, ab: Start.AddHours(2), weiter: v);
        foreach (var minuten in new[] { 131, 1440 })
        {
            var l = Assert.Single(Fragen(v.Auszug()!, Start.AddMinutes(130), minuten).GetProperty("gaps").EnumerateArray());
            Assert.Equal(Start.AddHours(2), l.GetProperty("to").GetDateTimeOffset());
        }
    }

    [Fact]
    public void Leerer_Zeitraum_und_zu_viele_Sensoren_werden_erklaert()
    {
        var a = Gefuellt(10).Auszug()!;
        Assert.Contains("Nothing was recorded", Assert.Throws<ArgumentException>(() => Fragen(a, Start.AddDays(2))).Message);
        Assert.Contains("No recorded sensor", Assert.Throws<ArgumentException>(() => Fragen(a, Start, name: "gibt es nicht")).Message);

        var v = new Verlauf();
        v.Aufnehmen(Proben.Stand(Start, Enumerable.Range(0, 41).Select(i => Proben.Punkt($"{i}")).ToArray()));
        Assert.Contains("41 sensors", Assert.Throws<ArgumentException>(() => Fragen(v.Auszug()!, Start)).Message);
    }

    [Fact]
    public void Nie_gelesener_Sensor_bleibt_unbekannt()
    {
        var v = new Verlauf();
        v.Aufnehmen(Proben.Stand(Start, Proben.Punkt("a", wert: null)));
        var a = Fragen(v.Auszug()!, Start.AddSeconds(1));
        Assert.Equal([null], Zahlen(a, "values"));
        Assert.False(a.GetProperty("sensors")[0].TryGetProperty("average", out _));
    }

    [Fact]
    public void Die_letzte_Stunde_kommt_auch_bei_vollem_Speicher_aus_den_einzelnen_Messungen()
    {
        // 1800 Messungen reichen von jetzt aus knapp keine 60 Minuten zurück.
        var a = Fragen(Gefuellt(30 * 60 * 3).Auszug()!, Start.AddHours(3).AddSeconds(-1), minuten: 60, punkte: 1440);
        Assert.Equal("every reading", a.GetProperty("source").GetString());
        Assert.InRange(a.GetProperty("times").GetArrayLength(), 850, 1440);
    }

    [Fact]
    public void Eine_einzelne_Minute_am_Rand_der_letzten_Stunde_ist_nicht_leer()
    {
        var a = Fragen(Gefuellt(30 * 60 * 3).Auszug()!, Start.AddHours(3), minuten: 1, endeVor: 60);
        Assert.StartsWith("minimum", a.GetProperty("source").GetString());
        Assert.NotNull(Zahlen(a, "avg")[0]);
    }

    [Fact]
    public void Stehengebliebene_Messung_wird_genannt()
    {
        var a = Gefuellt(30).Auszug()!;
        Assert.False(Fragen(a, Start.AddSeconds(60)).TryGetProperty("stale", out _));
        Assert.True(Fragen(a, Start.AddMinutes(5)).GetProperty("stale").GetBoolean());
    }

    [Fact]
    public void Der_Beginn_ist_die_erste_Messung_nicht_die_angebrochene_Minute()
    {
        var a = Fragen(Gefuellt(10, ab: Start.AddSeconds(33)).Auszug()!, Start.AddSeconds(52));
        Assert.Equal(Start.AddSeconds(33), a.GetProperty("recorded_since").GetDateTimeOffset());
    }

    [Fact]
    public void Eine_leicht_zurueckgestellte_Uhr_ergibt_keine_doppelte_Minute()
    {
        var v = new Verlauf();
        foreach (var s in new[] { 58, 61, 59, 62, 121 }) v.Aufnehmen(Proben.Stand(Start.AddSeconds(s), Proben.Punkt("a", wert: s)));
        var a = v.Auszug()!;
        Assert.Equal(new[] { 0, 1, 2 }.Select(m => Start.AddMinutes(m).ToUnixTimeMilliseconds()), a.Minuten);
        Assert.Equal([58f, 59f, 121f], a.Werte[0].Min);
    }

    [Fact]
    public void Nach_weit_zurueckgestellter_Uhr_bleibt_die_Zeitachse_geordnet_und_kurz()
    {
        var v = Gefuellt(300);
        Gefuellt(300, ab: Start.AddMinutes(-20), weiter: v);
        var a = Fragen(v.Auszug()!, Start.AddMinutes(10), minuten: 60, punkte: 20);
        var zeiten = a.GetProperty("times").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.InRange(zeiten.Count, 2, 20);
        Assert.Equal(Start.AddMinutes(-20), a.GetProperty("from").GetDateTimeOffset());
    }

    [Fact]
    public void Umbenanntes_Geraet_und_Hinweise_kommen_im_Verlauf_an()
    {
        var v = new Verlauf();
        v.Aufnehmen(Proben.Stand(Start, Proben.Punkt("a", "SSD") with { Note = "Hinweis" }));
        Assert.Equal("Hinweis", Fragen(v.Auszug()!, Start.AddSeconds(1)).GetProperty("sensors")[0].GetProperty("note").GetString());
        v.Aufnehmen(Proben.Stand(Start.AddSeconds(2), Proben.Punkt("a", "SSD #1"))); // eine zweite gleiche ist dazugekommen
        Assert.Equal(["SSD #1"], v.Auszug()!.Sensoren.Select(s => s.Hardware));
    }

    [Fact]
    public void Ein_voller_Tag_bleibt_so_klein_wie_versprochen()
    {
        var v = new Verlauf();
        var punkte = Enumerable.Range(0, 270).Select(i => Proben.Punkt($"/geraet/sensor/{i}", "Gerät", $"Sensor {i}")).ToArray();
        for (var i = 0; i < 1441; i++) v.Aufnehmen(Proben.Stand(Start.AddMinutes(i), punkte));
        for (var i = 0; i < 1800; i++) v.Aufnehmen(Proben.Stand(Start.AddMinutes(1441).AddSeconds(2 * i), punkte));
        Assert.InRange(v.Auszug()!.AlsBytes().Length, 6_000_000, 7_000_000);
    }
}

public class VerlaufRohrTests : RohrTestBasis
{
    [Fact]
    public async Task Ein_voller_Verlauf_kommt_vollstaendig_an()
    {
        var v = new Verlauf();
        var punkte = Enumerable.Range(0, 270).Select(i => Proben.Punkt($"/x/{i}", "Gerät", $"Sensor {i}", wert: i)).ToArray();
        for (var i = 0; i < 1800; i++) v.Aufnehmen(Proben.Stand(DateTimeOffset.Now.AddSeconds(2 * i), punkte));
        using var ende = new CancellationTokenSource();
        var server = Rohr.BytesBedienenAsync(_name, Ich, () => v.Auszug()?.AlsBytes(), ende.Token);

        var a = await Rohr.VerlaufHolenAsync(_name, CancellationToken.None, herkunftPruefen: false);
        Assert.Equal((270, 1800), (a.Sensoren.Count, a.Fein.Length));
        Assert.All(a.Werte[269].Fein, w => Assert.Equal(269f, w));
        ende.Cancel();
        await server;
    }

    [Fact]
    public async Task Ein_leerer_Verlauf_heisst_startet_gerade()
    {
        using var ende = new CancellationTokenSource();
        var server = Rohr.BytesBedienenAsync(_name, Ich, () => new Verlauf().Auszug()?.AlsBytes(), ende.Token);
        var e = await Assert.ThrowsAsync<NichtBereitException>(() => Rohr.VerlaufHolenAsync(_name, CancellationToken.None, herkunftPruefen: false));
        Assert.Equal(Hindernis.NochKeineWerte, e.Grund);
        ende.Cancel();
        await server;
    }
}

public sealed class AblageTests : IDisposable
{
    private readonly string _ordner = Path.Combine(Path.GetTempPath(), "HwBridge.Test." + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_ordner)) Directory.Delete(_ordner, recursive: true); }

    /// <summary>Mittags in Ortszeit, damit kein Test zufällig über Mitternacht läuft.</summary>
    private static readonly DateTimeOffset Mittag = new(new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Local));

    private static Verlauf Minuten(Verlauf v, DateTimeOffset ab, int anzahl, params Messpunkt[] punkte)
    {
        for (var i = 0; i < anzahl; i++) v.Aufnehmen(Proben.Stand(ab.AddMinutes(i), punkte.Length > 0 ? punkte : [Proben.Punkt("a", "CPU", "Tctl", wert: 50.5)]));
        return v;
    }

    private string[] Zeilen(string datei) => File.ReadAllLines(Path.Combine(_ordner, datei));
    private string[] Dateien() => Directory.GetFiles(_ordner).Select(p => Path.GetFileName(p)!).Order().ToArray();

    [Fact]
    public void Jede_fertige_Minute_steht_genau_einmal_da()
    {
        var v = Minuten(new Verlauf(), Mittag, 4);
        Assert.Equal(3, Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(3)));
        Assert.Equal(0, Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(3)));
        Minuten(v, Mittag.AddMinutes(4), 2);
        Assert.Equal(2, Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(5)));

        var z = Zeilen("HwBridge-2026-12-25.csv");
        Assert.Equal("Zeit;UTC-Versatz;CPU / Tctl [°C] (temperature) Min;CPU / Tctl [°C] (temperature) Mittel;CPU / Tctl [°C] (temperature) Max", z[0]);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => $"2026-12-25 12:0{i}"), z.Skip(1).Select(x => x.Split(';')[0]));
        Assert.EndsWith(";50,5;50,5;50,5", z[1]);
        Assert.Equal(Encoding.UTF8.Preamble.ToArray(), File.ReadAllBytes(Path.Combine(_ordner, "HwBridge-2026-12-25.csv"))[..3]);
    }

    [Fact]
    public void Nach_Neustart_von_HwBridge_geht_es_in_derselben_Datei_weiter()
    {
        Ablage.Speichern(Minuten(new Verlauf(), Mittag, 3).Auszug()!, _ordner, Mittag.AddMinutes(2));
        Ablage.Speichern(Minuten(new Verlauf(), Mittag.AddMinutes(10), 3).Auszug()!, _ordner, Mittag.AddMinutes(12));
        Assert.Equal(["HwBridge-2026-12-25.csv"], Dateien());
        Assert.Equal(5, Zeilen("HwBridge-2026-12-25.csv").Length);
    }

    [Fact]
    public void Eine_halb_geschriebene_Zeile_wird_ersetzt()
    {
        var v = Minuten(new Verlauf(), Mittag, 4);
        Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(3));
        var pfad = Path.Combine(_ordner, "HwBridge-2026-12-25.csv");
        var ganz = File.ReadAllBytes(pfad);
        File.WriteAllBytes(pfad, ganz[..^6]);
        Assert.Equal(1, Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(3)));
        Assert.Equal(ganz, File.ReadAllBytes(pfad));
    }

    [Fact]
    public void Ueber_Mitternacht_beginnt_eine_neue_Datei()
    {
        Ablage.Speichern(Minuten(new Verlauf(), Mittag.AddHours(12).AddMinutes(-2), 5).Auszug()!, _ordner, Mittag.AddHours(12).AddMinutes(3));
        Assert.Equal(["HwBridge-2026-12-25.csv", "HwBridge-2026-12-26.csv"], Dateien());
        Assert.Equal((3, 3), (Zeilen("HwBridge-2026-12-25.csv").Length, Zeilen("HwBridge-2026-12-26.csv").Length));
    }

    [Fact]
    public void Andere_Sensoren_kommen_in_eine_eigene_Datei_statt_unter_falsche_Spalten()
    {
        Ablage.Speichern(Minuten(new Verlauf(), Mittag, 2).Auszug()!, _ordner, Mittag.AddMinutes(1));
        Ablage.Speichern(Minuten(new Verlauf(), Mittag.AddMinutes(5), 2, Proben.Punkt("neu", "GPU")).Auszug()!, _ordner, Mittag.AddMinutes(6));
        Assert.Equal(["HwBridge-2026-12-25-2.csv", "HwBridge-2026-12-25.csv"], Dateien());
    }

    [Fact]
    public void Behalten_werden_30_Tage_mit_Aufzeichnung_und_alles_Fremde()
    {
        Directory.CreateDirectory(_ordner);
        for (var i = 1; i <= 31; i++) File.WriteAllText(Path.Combine(_ordner, $"HwBridge-{Mittag.AddDays(-i):yyyy-MM-dd}.csv"), "x\n");
        foreach (var n in new[] { "HwBridge-2026-12-24-2.csv", "HwBridge-2020-01-01-Notizen.csv", "Steuer.csv" })
            File.WriteAllText(Path.Combine(_ordner, n), "x\n");
        Ablage.Speichern(Minuten(new Verlauf(), Mittag, 2).Auszug()!, _ordner, Mittag.AddMinutes(1));
        var da = Dateien();
        Assert.Equal(30 + 1 + 2, da.Length); // 30 Tage, die zweite Datei vom 24., zwei fremde
        Assert.Contains("HwBridge-2026-11-26.csv", da);
        Assert.DoesNotContain("HwBridge-2026-11-25.csv", da);
    }

    [Fact]
    public void Eine_falsch_gestellte_Uhr_loescht_nicht_alles()
    {
        for (var tag = 0; tag < 3; tag++)
            Ablage.Speichern(Minuten(new Verlauf(), Mittag.AddDays(tag), 2).Auszug()!, _ordner, Mittag.AddDays(tag).AddMinutes(1));
        Ablage.Speichern(Minuten(new Verlauf(), Mittag.AddYears(10), 2).Auszug()!, _ordner, Mittag.AddYears(10).AddMinutes(1));
        Assert.Equal(4, Dateien().Length);
    }

    [Fact]
    public void Eine_gesperrte_Datei_meldet_sich_auf_Deutsch_und_verliert_nichts()
    {
        var v = Minuten(new Verlauf(), Mittag, 3);
        Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(2));
        Minuten(v, Mittag.AddMinutes(3), 2);
        using (new FileStream(Path.Combine(_ordner, "HwBridge-2026-12-25.csv"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var e = Assert.ThrowsAny<IOException>(() => Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(4)));
            Assert.Contains("anderen Programm geöffnet", Ablage.Fehlertext(e));
        }
        Assert.Equal(2, Ablage.Speichern(v.Auszug()!, _ordner, Mittag.AddMinutes(4)));
    }

    [Fact]
    public void Eine_Datei_aus_der_Zukunft_haelt_nichts_auf()
    {
        Ablage.Speichern(Minuten(new Verlauf(), Mittag.AddYears(4), 2).Auszug()!, _ordner, Mittag.AddYears(4).AddMinutes(1));
        Assert.Equal(1, Ablage.Speichern(Minuten(new Verlauf(), Mittag, 2).Auszug()!, _ordner, Mittag.AddMinutes(1)));
    }

    [Fact]
    public void Die_doppelte_Stunde_der_Zeitumstellung_geht_nicht_verloren()
    {
        // 25.10.2026: Um 3 Uhr Sommerzeit springt die Uhr auf 2 Uhr. Auf einem Rechner ohne diese Umstellung ist der Test trivial wahr.
        var vorher = new DateTimeOffset(2026, 10, 25, 2, 58, 0, TimeSpan.FromHours(2));
        var v = Minuten(new Verlauf(), vorher, 2);
        Ablage.Speichern(v.Auszug()!, _ordner, vorher.AddMinutes(1));
        Minuten(v, vorher.AddMinutes(2), 3);
        Assert.Equal(3, Ablage.Speichern(v.Auszug()!, _ordner, vorher.AddMinutes(4)));
        Assert.Equal(0, Ablage.Speichern(v.Auszug()!, _ordner, vorher.AddMinutes(4)));
    }

    [Fact]
    public void Fremde_Geraetenamen_verschieben_keine_Spalten_und_sind_keine_Formel()
    {
        var kopf = Ablage.Kopfzeile([Proben.Punkt("a", "=cmd;\"x\"", "S")]);
        Assert.Equal(5, kopf.Split(';').Length);
        Assert.DoesNotContain("\"", kopf);
        Assert.DoesNotContain(";=", kopf);
    }
}
