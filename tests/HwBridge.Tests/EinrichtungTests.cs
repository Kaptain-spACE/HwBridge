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
    }

    [Fact]
    public void Ohne_Datei_wird_eine_angelegt_und_beim_Austragen_keine()
    {
        Assert.True(Verbindung.AppEintrag(_ordner, Exe, false));
        Assert.Empty(Directory.GetFiles(_ordner));
        var tiefer = Path.Combine(_ordner, "neu");
        Assert.True(Verbindung.AppEintrag(tiefer, Exe, true));
        Assert.True(File.Exists(Path.Combine(tiefer, "claude_desktop_config.json")));
    }

    [Fact]
    public void Beide_Arten_der_App_werden_gefunden_und_sonst_keine()
    {
        string appData = Path.Combine(_ordner, "r"), lokal = Path.Combine(_ordner, "l");
        Directory.CreateDirectory(appData);
        Assert.Empty(Verbindung.AppOrdner(appData, lokal));
        Directory.CreateDirectory(Path.Combine(appData, "Claude"));
        Directory.CreateDirectory(Path.Combine(lokal, "Packages", "Claude_abc"));
        Directory.CreateDirectory(Path.Combine(lokal, "Packages", "Andere_abc"));
        Assert.Equal([Path.Combine(appData, "Claude"), Path.Combine(lokal, "Packages", "Claude_abc", "LocalCache", "Roaming", "Claude")],
            Verbindung.AppOrdner(appData, lokal));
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
