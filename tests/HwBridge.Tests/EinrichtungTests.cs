using System.Text.Json.Nodes;

namespace HwBridge.Tests;

public class AufgabeTests
{
    private const string Ich = "S-1-5-21-1-2-3-1001", Exe = @"C:\Program Files\HwBridge\HwBridge.exe";

    [Fact]
    public void Dienst_laeuft_als_System_ohne_Zeitgrenze_und_auch_im_Akkubetrieb()
    {
        var x = Einrichtung.AufgabeXml("d", Exe, "hintergrund " + Ich, "S-1-5-18", Ich).ToString();
        Assert.Contains("<UserId>S-1-5-18</UserId>", x);
        Assert.Contains("HighestAvailable", x);
        Assert.Contains("<ExecutionTimeLimit>PT0S<", x);
        Assert.Contains("<DisallowStartIfOnBatteries>false<", x);
        Assert.Contains($"<UserId>{Ich}</UserId>", x);
        Assert.DoesNotContain("InteractiveToken", x);
    }

    [Fact]
    public void Symbol_laeuft_als_Benutzer_ohne_Adminrechte()
    {
        var x = Einrichtung.AufgabeXml("d", Exe, "symbol", Ich, Ich).ToString();
        Assert.Contains("LeastPrivilege", x);
        Assert.Contains("InteractiveToken", x);
        Assert.DoesNotContain("HighestAvailable", x);
    }

    [Fact]
    public void Ohne_Ausloeser_startet_nichts_von_selbst() =>
        Assert.DoesNotContain("LogonTrigger", Einrichtung.AufgabeXml("d", Exe, "trennen", Ich, null).ToString());

    [Theory]
    [InlineData("10", 10)]
    [InlineData("0", 0)]
    [InlineData("-532462766", -532462766)]
    [InlineData("267009", null)] // läuft noch
    [InlineData("267011", null)] // noch nie gelaufen
    [InlineData("", null)]
    public void Ergebnis_einer_Aufgabe_steht_im_siebten_Feld(string feld, int? erwartet) =>
        Assert.Equal(erwartet, Einrichtung.Endergebnis(
            $"\"PC\",\"\\HwBridge Kurzauftrag\",\"N/A\",\"Ready\",\"Interactive only\",\"24.12.2026 12:58:50\",\"{feld}\",\"N/A\",\"x.exe\"\r\n"));

    [Fact]
    public void Der_bisherige_Benutzer_steht_in_der_Aufgabe()
    {
        Assert.Equal(Ich, Einrichtung.BenutzerAus(Einrichtung.AufgabeXml("d", Exe, "hintergrund " + Ich, "S-1-5-18", Ich).ToString()));
        Assert.Null(Einrichtung.BenutzerAus("<Task/>"));
    }
}

public class VerbindungTests : IDisposable
{
    private const string Exe = @"C:\Program Files\HwBridge\HwBridge.exe";
    private readonly string _ordner = Directory.CreateTempSubdirectory("hwbridge-test").FullName;
    public void Dispose() => Directory.Delete(_ordner, true);
    private string Datei => Path.Combine(_ordner, "claude_desktop_config.json");

    private const string Fremd = """{"theme":"dunkel","mcpServers":{"anderer":{"command":"ü.exe","env":{"ZAHL":1.50}}},"liste":[1,2]}""";

    [Fact]
    public void Eintragen_und_Austragen_laesst_alles_andere_unveraendert()
    {
        var mit = Verbindung.Aendern(Fremd, Exe, true)!;
        Assert.Equal(Exe, (string?)JsonNode.Parse(mit)!["mcpServers"]!["hwbridge"]!["command"]);
        Assert.Contains("1.50", mit);
        Assert.Contains("ü.exe", mit);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Fremd), JsonNode.Parse(Verbindung.Aendern(mit, Exe, false)!)));
    }

    [Fact]
    public void Zweimal_eintragen_aendert_nichts_mehr()
    {
        var mit = Verbindung.Aendern(Fremd, Exe, true)!;
        Assert.Equal(mit, Verbindung.Aendern(mit, Exe, true));
        Assert.Equal(Fremd, Verbindung.Aendern(Fremd, Exe, false));
    }

    [Theory]
    [InlineData("{ kaputt")]
    [InlineData("[1]")]
    [InlineData("""{"mcpServers":"text"}""")]
    [InlineData("""{"a":1,"a":2}""")]
    public void Unklare_Dateien_bleiben_unangetastet(string inhalt)
    {
        File.WriteAllText(Datei, inhalt);
        Assert.False(Verbindung.AppEintrag(_ordner, Exe, true));
        Assert.Equal(inhalt, File.ReadAllText(Datei));
        Assert.Single(Directory.GetFiles(_ordner));
    }

    [Fact]
    public void Vor_dem_Aendern_entsteht_eine_Sicherung()
    {
        File.WriteAllText(Datei, Fremd);
        Assert.True(Verbindung.AppEintrag(_ordner, Exe, true));
        Assert.Contains("hwbridge", File.ReadAllText(Datei));
        Assert.Equal(Fremd, File.ReadAllText(Datei + ".vor-hwbridge"));

        // Spätere Änderungen lassen die erste Sicherung stehen.
        Assert.True(Verbindung.AppEintrag(_ordner, Exe, false));
        Assert.True(Verbindung.AppEintrag(_ordner, Exe, true));
        Assert.Equal(Fremd, File.ReadAllText(Datei + ".vor-hwbridge"));
    }

    [Fact]
    public void Ohne_Datei_wird_eine_angelegt_aber_nie_ein_Ordner()
    {
        Assert.True(Verbindung.AppEintrag(_ordner, Exe, false));
        Assert.Empty(Directory.GetFiles(_ordner));
        Assert.True(Verbindung.AppEintrag(_ordner, Exe, true));
        Assert.True(File.Exists(Datei));

        var fehlt = Path.Combine(_ordner, "fehlt");
        Assert.False(Verbindung.AppEintrag(fehlt, Exe, true));
        Assert.False(Directory.Exists(fehlt));
    }

    [Theory]
    [InlineData("Claude_pzs8sxrjxfjjc")]
    [InlineData("AnthropicPBC.Claude_fnn82j28hfe8t")]
    public void Ort_der_App_vor_und_nach_ihrem_Umzug(string paket)
    {
        string appData = Path.Combine(_ordner, "r"), lokal = Path.Combine(_ordner, "l");
        (List<string> Orte, bool NieGestartet) Suchen(bool auchVerlassene = false) => Verbindung.AppOrdner(appData, lokal, auchVerlassene);
        Assert.Equal((0, false), (Suchen().Orte.Count, Suchen().NieGestartet));

        Directory.CreateDirectory(Path.Combine(lokal, "Packages", paket));
        Directory.CreateDirectory(Path.Combine(lokal, "Packages", "Andere_abc"));
        Assert.Equal((0, true), (Suchen().Orte.Count, Suchen().NieGestartet));

        var alt = Directory.CreateDirectory(Path.Combine(lokal, "Packages", paket, "LocalCache", "Roaming", "Claude")).FullName;
        Assert.Equal([alt], Suchen().Orte);
        Assert.False(Suchen().NieGestartet);

        var neu = Directory.CreateDirectory(Path.Combine(lokal, "Claude-Data", paket.ToLowerInvariant())).FullName;
        Assert.Equal([neu], Suchen().Orte);
        Assert.Equal([neu, alt], Suchen(auchVerlassene: true).Orte);

        var klassisch = Directory.CreateDirectory(Path.Combine(appData, "Claude")).FullName;
        Assert.Equal([klassisch, neu], Suchen().Orte);
    }

    [Fact]
    public void Aufruf_einer_cmd_Datei_reicht_Pfade_mit_Leerzeichen_richtig_durch()
    {
        var ort = Directory.CreateDirectory(Path.Combine(_ordner, "mit Leerzeichen")).FullName;
        var cmd = Path.Combine(ort, "claude.cmd");
        File.WriteAllText(cmd, "@echo off\r\necho [%1][%2][%~7]\r\n");
        using var p = System.Diagnostics.Process.Start(Verbindung.AufrufVon(cmd, $"mcp add --scope user hwbridge -- \"{Exe}\" mcp"))!;
        Assert.Equal($"[mcp][add][{Exe}]", p.StandardOutput.ReadToEnd().Trim());
    }
}
