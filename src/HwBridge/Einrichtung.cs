using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace HwBridge;

/// <summary>
/// Was das Setup mit Adminrechten erledigen lässt: die geplanten Aufgaben anlegen und wieder entfernen.
/// </summary>
internal static partial class Einrichtung
{
    public const string Dienst = "HwBridge", SymbolAufgabe = "HwBridge Symbol", KurzAufgabe = "HwBridge Kurzauftrag";
    public const int AndererBenutzer = 3;
    private const string SystemKonto = "S-1-5-18";

    private static readonly string Programm = Path.Combine(AppContext.BaseDirectory, "HwBridge.exe");
    private static readonly string Aufgabenplaner = Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    /// <summary>0 = eingerichtet, 1 = Fehler, 3 = gehört schon einem anderen Benutzer und bleibt so.</summary>
    public static int Einrichten(bool uebernehmen)
    {
        try
        {
            var benutzer = SitzungsBenutzer();
            if (!uebernehmen && BisherigerBenutzer() is { } bisher && bisher != benutzer.Value)
            {
                Aufgabe("/run", "/tn", Dienst);
                return AndererBenutzer;
            }
            // Der Dienst läuft als Systemkonto, nicht als Benutzer mit Adminrechten: Dessen Umgebungsvariablen
            // kann jedes Programm ändern und darüber Code in .NET-Programme laden.
            Anlegen(Dienst, AufgabeXml("Liest Hardware-Sensoren für die MCP-Schnittstelle HwBridge (nur lesend).",
                Programm, $"hintergrund {benutzer}", SystemKonto, benutzer.Value));
            Anlegen(SymbolAufgabe, AufgabeXml("Zeigt neben der Uhr, ob HwBridge läuft.",
                Programm, "symbol", benutzer.Value, benutzer.Value));
            Aufgabe("/run", "/tn", Dienst);
            Aufgabe("/run", "/tn", SymbolAufgabe);
            return 0;
        }
        catch (Exception e)
        {
            Protokoll.Schreiben("Einrichten fehlgeschlagen: " + e);
            return 1;
        }
    }

    public static int Abbauen()
    {
        // Jeder Schritt für sich: Ein Fehler soll das Entfernen nicht aufhalten.
        Versuchen(() => AlsBenutzer("trennen"));
        foreach (var name in new[] { SymbolAufgabe, Dienst })
        {
            Versuchen(() => Aufgabe("/end", "/tn", name));
            Versuchen(() => Aufgabe("/delete", "/tn", name, "/f"));
        }
        Versuchen(EigeneProzesseBeenden);
        return 0;
    }

    /// <summary>
    /// Führt einen Auftrag als der angemeldete Benutzer ohne Adminrechte aus und liefert dessen Ergebnis, -1 bei Zeitablauf.
    /// Der Teil mit Adminrechten darf im Profil des Benutzers weder schreiben noch von dort etwas starten, sonst
    /// könnte ein untergeschobener Verweis oder ein falsches claude.cmd die Rechte nutzen. Über eine kurze Aufgabe
    /// stimmt das Konto auch, wenn das Setup mit „Als Administrator ausführen“ gestartet wurde.
    /// </summary>
    public static int AlsBenutzer(string auftrag)
    {
        Anlegen(KurzAufgabe, AufgabeXml("Kurzer Auftrag des HwBridge-Setups.", Programm, auftrag, SitzungsBenutzer().Value, null));
        try
        {
            Aufgabe("/run", "/tn", KurzAufgabe);
            for (var schluss = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < schluss; Thread.Sleep(300))
                if (Endergebnis(Aufgabe("/query", "/tn", KurzAufgabe, "/v", "/fo", "csv", "/nh")) is { } ergebnis) return ergebnis;
            Aufgabe("/end", "/tn", KurzAufgabe);
            return -1;
        }
        finally
        {
            Versuchen(() => Aufgabe("/delete", "/tn", KurzAufgabe, "/f"));
        }
    }

    /// <summary>Das siebte Feld ist das letzte Ergebnis, in jeder Windows-Sprache. Null, solange die Aufgabe noch läuft.</summary>
    internal static int? Endergebnis(string csvZeile)
    {
        const int laeuft = 0x41301, nieGelaufen = 0x41303, eingereiht = 0x41325;
        var felder = csvZeile.Trim().Trim('"').Split("\",\"");
        return felder.Length > 6 && int.TryParse(felder[6], out var wert) && wert is not (laeuft or nieGelaufen or eingereiht) ? wert : null;
    }

    private static string? BisherigerBenutzer()
    {
        try { return BenutzerAus(Aufgabe("/query", "/tn", Dienst, "/xml")); }
        catch (InvalidOperationException) { return null; } // Die Aufgabe gibt es noch nicht.
    }

    internal static string? BenutzerAus(string aufgabeXml) =>
        BenutzerImAufruf().Match(aufgabeXml) is { Success: true } fund ? fund.Groups[1].Value : null;

    [GeneratedRegex(@"hintergrund (S-[\d-]+)")]
    private static partial Regex BenutzerImAufruf();

    /// <summary>Aufbau wie von der Windows-Aufgabenplanung verlangt. Ohne Auslöser startet die Aufgabe nur auf Zuruf.</summary>
    internal static XDocument AufgabeXml(string beschreibung, string programm, string argumente, string kontoSid, string? anmeldungVon)
    {
        XNamespace n = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var istSystem = kontoSid == SystemKonto;
        return new XDocument(new XElement(n + "Task", new XAttribute("version", "1.2"),
            new XElement(n + "RegistrationInfo", new XElement(n + "Description", beschreibung)),
            new XElement(n + "Triggers", anmeldungVon is null ? null :
                new XElement(n + "LogonTrigger", new XElement(n + "Enabled", true), new XElement(n + "UserId", anmeldungVon))),
            new XElement(n + "Principals", new XElement(n + "Principal", new XAttribute("id", "Konto"),
                new XElement(n + "UserId", kontoSid),
                istSystem ? null : new XElement(n + "LogonType", "InteractiveToken"),
                new XElement(n + "RunLevel", istSystem ? "HighestAvailable" : "LeastPrivilege"))),
            new XElement(n + "Settings",
                new XElement(n + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(n + "DisallowStartIfOnBatteries", false),
                new XElement(n + "StopIfGoingOnBatteries", false),
                new XElement(n + "ExecutionTimeLimit", "PT0S"),
                new XElement(n + "RestartOnFailure", new XElement(n + "Interval", "PT1M"), new XElement(n + "Count", 3))),
            new XElement(n + "Actions", new XAttribute("Context", "Konto"),
                new XElement(n + "Exec",
                    new XElement(n + "Command", programm),
                    new XElement(n + "Arguments", argumente),
                    new XElement(n + "WorkingDirectory", Path.GetDirectoryName(programm))))));
    }

    private static void Anlegen(string name, XDocument aufgabe)
    {
        // Im Programmordner, weil dort nur Admins schreiben dürfen.
        var datei = Path.Combine(AppContext.BaseDirectory, "aufgabe.xml");
        File.WriteAllText(datei, "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + aufgabe, Encoding.Unicode);
        try { Aufgabe("/create", "/tn", name, "/xml", datei, "/f"); }
        finally { File.Delete(datei); }
    }

    private static string Aufgabe(params string[] argumente)
    {
        using var p = Process.Start(new ProcessStartInfo(Aufgabenplaner, argumente)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
        })!;
        var ausgabe = p.StandardOutput.ReadToEndAsync();
        var fehler = p.StandardError.ReadToEnd();
        p.WaitForExit();
        ausgabe.Wait();
        if (p.ExitCode != 0) throw new InvalidOperationException($"schtasks {argumente[0]} {argumente[2]}: {fehler.Trim()}");
        return ausgabe.Result;
    }

    private static void Versuchen(Action schritt)
    {
        try { schritt(); }
        catch (Exception e) { Protokoll.Schreiben("Entfernen, Schritt übersprungen: " + e.Message); }
    }

    /// <summary>Beendet alles, was noch aus dem Programmordner läuft, auch MCP-Teile offener KI-Programme.</summary>
    private static void EigeneProzesseBeenden()
    {
        foreach (var p in Programme.Aufnehmen())
        {
            if (p.Pid == Environment.ProcessId || !p.Name.StartsWith("HwBridge.exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (Programme.Pfad(p.Pid)?.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) != true) continue;
            Versuchen(() =>
            {
                using var prozess = Process.GetProcessById(p.Pid);
                prozess.Kill();
                prozess.WaitForExit(5000);
            });
        }
    }

    /// <summary>
    /// Wer an diesem Bildschirm angemeldet ist. Nicht der eigene Benutzer: Bestätigt ein Admin mit seinem
    /// Kennwort die Abfrage, liefe das Setup unter dessen Konto.
    /// </summary>
    private static SecurityIdentifier SitzungsBenutzer()
    {
        const int benutzerName = 5, domaene = 7;
        return (SecurityIdentifier)new NTAccount(Sitzungsangabe(domaene), Sitzungsangabe(benutzerName)).Translate(typeof(SecurityIdentifier));
    }

    private static string Sitzungsangabe(int was)
    {
        if (WTSQuerySessionInformation(0, -1, was, out var text, out _) == 0) throw new System.ComponentModel.Win32Exception();
        try { return Marshal.PtrToStringUni(text) ?? ""; }
        finally { WTSFreeMemory(text); }
    }

    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    private static partial int WTSQuerySessionInformation(nint server, int sitzung, int was, out nint text, out uint laenge);
    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint text);
}
