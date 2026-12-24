using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace HwBridge;

/// <summary>
/// Was das Setup mit Adminrechten erledigen lässt: die geplanten Aufgaben anlegen und wieder entfernen.
/// </summary>
internal static partial class Einrichtung
{
    public const string Dienst = "HwBridge", SymbolAufgabe = "HwBridge Symbol", TrennenAufgabe = "HwBridge Trennen";
    private const string FertigSignal = @"Local\HwBridge.Getrennt";
    private const string SystemKonto = "S-1-5-18";

    private static readonly string Programm = Path.Combine(AppContext.BaseDirectory, "HwBridge.exe");
    private static readonly string Aufgabenplaner = Path.Combine(Environment.SystemDirectory, "schtasks.exe");

    public static int Einrichten()
    {
        try
        {
            var benutzer = SitzungsBenutzer();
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
        Versuchen(KiProgrammeTrennen);
        foreach (var name in new[] { SymbolAufgabe, Dienst, TrennenAufgabe })
        {
            Versuchen(() => Aufgabe("/end", "/tn", name));
            Versuchen(() => Aufgabe("/delete", "/tn", name, "/f"));
        }
        Versuchen(EigeneProzesseBeenden);
        return 0;
    }

    /// <summary>
    /// Die Einträge liegen im Profil des Benutzers. Dort schreibt nie der Teil mit Adminrechten, sonst könnte
    /// ein untergeschobener Verweis ihn auf fremde Dateien lenken. Also kurz eine Aufgabe als Benutzer.
    /// </summary>
    private static void KiProgrammeTrennen()
    {
        var benutzer = SitzungsBenutzer();
        var rechte = new EventWaitHandleSecurity();
        rechte.AddAccessRule(new EventWaitHandleAccessRule(benutzer, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
        using var fertig = EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, FertigSignal, out _, rechte);
        Anlegen(TrennenAufgabe, AufgabeXml("Entfernt HwBridge aus den KI-Programmen.", Programm, "trennen", benutzer.Value, null));
        Aufgabe("/run", "/tn", TrennenAufgabe);
        fertig.WaitOne(TimeSpan.FromSeconds(45));
    }

    public static void TrennenMelden()
    {
        if (EventWaitHandleAcl.TryOpenExisting(FertigSignal, EventWaitHandleRights.Modify, out var fertig))
            using (fertig) fertig.Set();
    }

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

    private static void Aufgabe(params string[] argumente)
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
