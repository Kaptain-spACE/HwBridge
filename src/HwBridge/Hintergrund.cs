using System.Runtime.InteropServices;
using System.Security.Principal;

namespace HwBridge;

/// <summary>
/// Der Teil mit Systemrechten: liest im Takt und gibt den letzten Stand über die Pipe heraus.
/// Er läuft als Systemkonto statt als Benutzer mit Adminrechten: .NET lädt Code über Umgebungsvariablen nach,
/// und die des Benutzers kann jedes Programm ohne Rückfrage ändern.
/// </summary>
internal static partial class Hintergrund
{
    private static readonly TimeSpan Takt = TimeSpan.FromSeconds(2);

    public static async Task<int> LaufenAsync(string benutzerSid)
    {
        SecurityIdentifier darfLesen;
        try
        {
            darfLesen = new SecurityIdentifier(benutzerSid);
        }
        catch (ArgumentException)
        {
            Protokoll.Schreiben("Beendet: Die Aufgabe nennt keine gültige Benutzer-SID. HwBridge-Setup.exe erneut ausführen.");
            return 6;
        }

        if (!NurEigeneBibliotheken())
        {
            Protokoll.Schreiben("Beendet: Suchpfad für Bibliotheken ließ sich nicht einschränken.");
            return 5;
        }

        using var ende = new CancellationTokenSource();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { ende.Cancel(); } catch (ObjectDisposedException) { } };

        Schnappschuss? stand = null;
        // Zuerst die Pipe: Läuft schon ein Hintergrundteil, endet dieser hier, bevor er die Hardware anfasst.
        var rohr = Rohr.BedienenAsync(Rohr.Name, darfLesen, () => Volatile.Read(ref stand), ende.Token);
        if (rohr.IsFaulted)
        {
            Protokoll.Schreiben("Beendet, Pipe nicht verfügbar: " + rohr.Exception!.GetBaseException().Message);
            return 3;
        }

        var verlauf = new Verlauf();
        var verlaufRohr = Rohr.BytesBedienenAsync(Rohr.VerlaufName, darfLesen, () => verlauf.Auszug()?.AlsBytes(), ende.Token);

        try
        {
            using var leser = new SensorLeser(Takt);
            Protokoll.Schreiben("Gestartet.");
            using var uhr = new PeriodicTimer(Takt);
            var letzte = "";
            var verlaufFehlt = false;
            do
            {
                var neu = leser.Lesen();
                verlauf.Aufnehmen(neu);
                // Ohne Verlauf sind die aktuellen Werte immer noch brauchbar, also weiterlaufen und es sagen.
                if (verlaufRohr.IsCompleted)
                {
                    if (!verlaufFehlt) Protokoll.Schreiben("Pipe für den Verlauf ausgefallen: " + verlaufRohr.Exception?.GetBaseException().Message);
                    verlaufFehlt = true;
                    neu = neu with { Problems = [.. neu.Problems, SensorLeser.OhneVerlauf] };
                }
                Volatile.Write(ref stand, neu);

                var probleme = string.Join(" | ", neu.Problems);
                if (probleme != letzte) Protokoll.Schreiben(probleme.Length == 0 ? "Keine Probleme." : probleme);
                letzte = probleme;

                if (rohr.IsCompleted)
                {
                    Protokoll.Schreiben("Pipe ausgefallen: " + rohr.Exception?.GetBaseException().Message);
                    return 4;
                }
            } while (await uhr.WaitForNextTickAsync(ende.Token));
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Protokoll.Schreiben("Abgebrochen: " + e);
            return 1;
        }
        return 0;
    }

    /// <summary>
    /// Bibliotheken nur aus dem Programmordner und aus Windows laden, nie über den Suchpfad:
    /// Darin stehen oft Ordner, in die jedes Programm schreiben darf.
    /// </summary>
    public static bool NurEigeneBibliotheken()
    {
        const uint programmUndWindows = 0x200 | 0x800;
        return SetDefaultDllDirectories(programmUndWindows);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetDefaultDllDirectories(uint orte);
}

/// <summary>
/// Kleines Protokoll neben der .exe. Der Programmordner ist nur für Admins beschreibbar; ein
/// Protokoll an einem frei beschreibbaren Ort könnte einem Prozess mit Adminrechten untergeschoben werden.
/// </summary>
internal static class Protokoll
{
    private const long Obergrenze = 256 * 1024;

    public static void Schreiben(string text)
    {
        try
        {
            var datei = Path.Combine(AppContext.BaseDirectory, "hintergrund.log");
            if (File.Exists(datei) && new FileInfo(datei).Length > Obergrenze) File.Delete(datei);
            File.AppendAllText(datei, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {text}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Ohne Protokoll weiterlaufen ist besser als gar nicht.
        }
    }
}
