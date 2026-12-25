using System.Buffers.Binary;

namespace HwBridge.Tests;

public class LageTests
{
    private static readonly DateTimeOffset Jetzt = new(2026, 12, 24, 14, 0, 0, TimeSpan.FromHours(1));
    private static Schnappschuss Stand(int alter, params string[] probleme) =>
        Proben.Stand(Jetzt.AddSeconds(-alter), Proben.Punkt("a"), Proben.Punkt("b", "Zweites")) with
        {
            Started = Jetzt.AddMinutes(-185),
            Problems = probleme,
        };

    [Fact]
    public void Frische_Werte_sind_gruen()
    {
        var l = Lage.Aus(Stand(1), Jetzt);
        Assert.True(l.Frisch);
        Assert.Equal("HwBridge läuft · 2 Sensoren · letzte Messung vor 1 s", l.Kurztext);
        Assert.Contains("(3 h 5 min)", l.Bericht);
        Assert.Contains("2 von 2 Geräten", l.Bericht);
        Assert.Contains("Probleme: keine", l.Bericht);
    }

    [Fact]
    public void Veraltete_Werte_sind_grau_und_sagen_wie_alt()
    {
        var l = Lage.Aus(Stand(200), Jetzt);
        Assert.False(l.Frisch);
        Assert.Contains("vor 3 min", l.Kurztext);
        Assert.DoesNotContain("läuft", l.Kurztext);
        Assert.StartsWith("HwBridge liefert keine neuen Werte", l.Bericht);
    }

    [Fact]
    public void Probleme_stehen_auf_Deutsch_im_Status()
    {
        // Genau die Texte, die der Hintergrundteil wirklich erzeugt.
        var echte = SensorLeser.Probleme(false, null, [], ["SSD: kaputt"])
            .Concat(SensorLeser.Probleme(true, "2", [], [])).ToArray();
        Assert.Equal(4, echte.Length);
        var l = Lage.Aus(Stand(1, echte), Jetzt);
        Assert.Contains("4 Probleme", l.Kurztext);
        Assert.Contains("• Lesefehler: SSD: kaputt", l.Bericht);
        foreach (var e in echte) Assert.DoesNotContain(e, l.Bericht);
    }

    [Fact]
    public void Jedes_Hindernis_ist_grau_und_hat_einen_eigenen_Text()
    {
        var alle = Enum.GetValues<Hindernis>().Select(Lage.Aus).ToList();
        Assert.All(alle, l => Assert.False(l.Frisch));
        Assert.Equal(alle.Count, alle.Select(l => l.Kurztext).Distinct().Count());
        Assert.All(alle, l => Assert.InRange(l.Kurztext.Length, 1, Lage.KurztextGrenze));
    }

    [Theory]
    [InlineData(-5, "0 s")]
    [InlineData(119, "119 s")]
    [InlineData(120, "2 min")]
    [InlineData(7200, "2 h 0 min")]
    [InlineData(172800, "2 Tage")]
    public void Dauer(int sekunden, string text) => Assert.Equal(text, Lage.Dauer(TimeSpan.FromSeconds(sekunden)));
}

public class LageAbfrageTests : RohrTestBasis
{
    [Fact]
    public async Task Vom_Start_bis_zum_Stillstand()
    {
        using var ende = new CancellationTokenSource();
        Schnappschuss? stand = null;
        var server = Rohr.BedienenAsync(_name, Ich, () => stand, ende.Token);
        Assert.Contains("startet gerade", (await Lage.AbfragenAsync(_name, false)).Kurztext);

        stand = Proben.Stand(DateTimeOffset.Now, Proben.Punkt("a"));
        Assert.True((await Lage.AbfragenAsync(_name, false)).Frisch);

        stand = stand with { Schema = 99 };
        Assert.Contains("aktualisiert", (await Lage.AbfragenAsync(_name, false)).Kurztext);

        ende.Cancel();
        await server;
        Assert.Contains("läuft nicht", (await Lage.AbfragenAsync(_name, false)).Kurztext);
    }
}

public class SymbolTests
{
    [Theory]
    [InlineData("laeuft")]
    [InlineData("steht")]
    public void Beide_Symbole_sind_eingebaut_und_vollstaendig(string name)
    {
        var ico = Symbol.SymbolDatei(name);
        foreach (var (gebraucht, erwartet) in new[] { (16, 16), (18, 20), (24, 24), (33, 40), (500, 64) })
        {
            var (ort, laenge, groesse) = Symbol.BildWaehlen(ico, gebraucht);
            Assert.Equal(erwartet, groesse);
            Assert.True(ort + laenge <= ico.Length);
            Assert.Equal(0x89504E47u, BinaryPrimitives.ReadUInt32BigEndian(ico.AsSpan(ort)));
        }
    }

    [Fact]
    public unsafe void Aufbau_passt_zu_Windows() => Assert.Equal(976, sizeof(Symbol.NOTIFYICONDATA));

    [Fact]
    public void Der_Befehl_mit_Adminrechten_nutzt_nur_feste_Windows_Pfade()
    {
        var b = Symbol.NeustartBefehl();
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        Assert.Equal(Path.Combine(system, "cmd.exe"), b.FileName);
        Assert.Equal("runas", b.Verb);
        Assert.StartsWith("/d /c ", b.Arguments);
        foreach (var teil in b.Arguments["/d /c ".Length..].Split(" & "))
        {
            var programm = teil.Split(' ')[0];
            Assert.StartsWith(system + "\\", programm);
            Assert.True(File.Exists(programm));
        }
    }

    [Fact]
    public void Als_laufende_Messung_zaehlt_nur_ein_Prozess_ohne_Bildschirm()
    {
        Assert.True(Symbol.MessungLaeuft("svchost"));   // Windows-Dienste, ohne Adminrechte sichtbar
        Assert.False(Symbol.MessungLaeuft("explorer")); // läuft beim Benutzer
        Assert.False(Symbol.MessungLaeuft("gibt-es-nicht"));
    }

    [Theory]
    [InlineData("/run")]
    [InlineData("/end")]
    public void Starten_und_Beenden_rufen_nur_die_Aufgabenplanung_von_Windows_auf(string was)
    {
        var b = Symbol.AufgabenBefehl(was);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"), b.FileName);
        Assert.True(File.Exists(b.FileName));
        Assert.Equal("runas", b.Verb);
        Assert.Equal(was + " /tn HwBridge", b.Arguments);
    }
}
