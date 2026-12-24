using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace HwBridge;

internal sealed record ProzessStand(int Pid, string Name, long Rechenzeit, long Arbeitsspeicher, long Startzeit);

internal sealed record ProgrammZeile(
    string Name, int Processes, int[] Pids, double CpuPercent, double MemoryMb, string? Path);

/// <summary>
/// Laufende Programme. Die Zahlen kommen aus einem einzigen Systemaufruf, der ohne Adminrechte auch
/// Dienste erfasst. Startbefehle werden bewusst nicht gelesen, darin stehen manchmal Passwörter.
/// </summary>
internal static partial class Programme
{
    public static async Task<(List<ProzessStand> Vorher, List<ProzessStand> Nachher, TimeSpan Dauer)> MessenAsync(
        TimeSpan dauer, CancellationToken ende)
    {
        var uhr = Stopwatch.StartNew();
        var vorher = Aufnehmen();
        await Task.Delay(dauer, ende);
        var vergangen = uhr.Elapsed;
        return (vorher, Aufnehmen(), vergangen);
    }

    /// <summary>CPU-Anteil am ganzen Prozessor, wie im Task-Manager: 100 % heißt alle Kerne voll.</summary>
    public static List<ProgrammZeile> Auswerten(
        IEnumerable<ProzessStand> vorher, IEnumerable<ProzessStand> nachher, TimeSpan dauer, int kerne, bool gruppieren)
    {
        // Prozessnummern werden wiederverwendet; erst Nummer und Startzeit zusammen sind eindeutig.
        var alt = vorher.ToDictionary(p => (p.Pid, p.Startzeit), p => p.Rechenzeit);
        var zeilen = nachher.Select(p =>
        {
            var genutzt = p.Rechenzeit - alt.GetValueOrDefault((p.Pid, p.Startzeit), 0L);
            return (Stand: p, Cpu: 100.0 * genutzt / (dauer.Ticks * (double)kerne));
        });

        return zeilen
            .GroupBy(z => gruppieren ? z.Stand.Name.ToLowerInvariant() : z.Stand.Pid.ToString())
            .Select(g => new ProgrammZeile(
                Fremdtext.Saeubern(g.First().Stand.Name), g.Count(), g.Select(z => z.Stand.Pid).ToArray(),
                Math.Round(Math.Clamp(g.Sum(z => z.Cpu), 0, 100), 1),
                Math.Round(g.Sum(z => z.Stand.Arbeitsspeicher) / 1048576.0, 1), null))
            .ToList();
    }

    public static string? Pfad(int pid)
    {
        const uint nurGrunddaten = 0x1000;
        var griff = OpenProcess(nurGrunddaten, false, pid);
        if (griff == 0) return null;
        try
        {
            var puffer = new char[1024];
            var laenge = puffer.Length;
            return QueryFullProcessImageName(griff, 0, puffer, ref laenge) ? Fremdtext.Saeubern(new string(puffer, 0, laenge), Fremdtext.Pfad) : null;
        }
        finally
        {
            CloseHandle(griff);
        }
    }

    public static unsafe List<ProzessStand> Aufnehmen()
    {
        const int prozessListe = 5;
        const int pufferZuKlein = unchecked((int)0xC0000004);

        var groesse = 1 << 20;
        while (true)
        {
            var puffer = Marshal.AllocHGlobal(groesse);
            try
            {
                var status = NtQuerySystemInformation(prozessListe, puffer, groesse, out var gebraucht);
                if (status == pufferZuKlein)
                {
                    groesse = Math.Max(groesse * 2, gebraucht + (1 << 16));
                    continue;
                }
                if (status < 0) throw new InvalidOperationException($"NtQuerySystemInformation: 0x{status:X8}");

                // Aufbau SYSTEM_PROCESS_INFORMATION, 64 Bit.
                var liste = new List<ProzessStand>(400);
                var p = (byte*)puffer;
                while (true)
                {
                    var pid = (int)*(long*)(p + 80);
                    if (pid != 0) // 0 ist der Leerlauf, kein Programm
                    {
                        var laenge = *(ushort*)(p + 56) / 2;
                        var text = *(char**)(p + 64);
                        var name = laenge > 0 && text != null ? new string(text, 0, laenge) : "System";
                        liste.Add(new ProzessStand(pid, name, *(long*)(p + 40) + *(long*)(p + 48), *(long*)(p + 8), *(long*)(p + 32)));
                    }
                    var weiter = *(uint*)p;
                    if (weiter == 0) return liste;
                    p += weiter;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(puffer);
            }
        }
    }

    [LibraryImport("ntdll.dll")]
    private static partial int NtQuerySystemInformation(int klasse, nint puffer, int groesse, out int gebraucht);

    [LibraryImport("kernel32.dll")]
    private static partial nint OpenProcess(uint rechte, [MarshalAs(UnmanagedType.Bool)] bool vererben, int pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint griff);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint griff, uint art, [Out] char[] text, ref int laenge);
}
