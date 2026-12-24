using System.Runtime.InteropServices;

namespace HwBridge;

/// <summary>Ein eingeschalteter Monitor.</summary>
internal sealed record Monitor(string Resolution, int? RefreshHz, bool Primary);

/// <summary>
/// Die Monitore je Grafikkarte. Windows nennt über WMI auch für eine Grafikkarte ohne Monitor eine Auflösung;
/// deshalb kommt die Zuordnung aus der Anzeigeverwaltung.
/// </summary>
internal static partial class Monitore
{
    /// <summary>Schlüssel ist die Kennung der Grafikkarte, die auch in ihrem Registry-Eintrag als "VideoID" steht.</summary>
    public static ILookup<string, Monitor> Lesen()
    {
        var gefunden = new List<(string Karte, Monitor Monitor)>();
        for (uint i = 0; Naechster(i, out var name, out var zustand, out var schluessel); i++)
        {
            const uint angeschlossen = 1, haupt = 4;
            if ((zustand & angeschlossen) == 0 || Karte(schluessel) is not { } karte) continue;
            var modus = new Modus { Groesse = (ushort)Marshal.SizeOf<Modus>() };
            const uint jetzt = 0xFFFFFFFF;
            if (!EnumDisplaySettings(name, jetzt, ref modus)) continue;
            // 0 und 1 stehen für "Standard der Hardware", nicht für eine Bildrate.
            gefunden.Add((karte, new Monitor($"{modus.Breite}x{modus.Hoehe}", modus.Bildrate > 1 ? (int)modus.Bildrate : null, (zustand & haupt) != 0)));
        }
        return gefunden.ToLookup(g => g.Karte, g => g.Monitor, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>\Registry\Machine\System\CurrentControlSet\Control\Video\{Kennung}\0000 → {Kennung}</summary>
    internal static string? Karte(string schluessel) =>
        schluessel.Split('\\') is [.., "Video", var karte, _] ? karte : null;

    private static unsafe bool Naechster(uint nummer, out string name, out uint zustand, out string schluessel)
    {
        var a = new Anzeige { Groesse = (uint)sizeof(Anzeige) };
        var da = EnumDisplayDevices(null, nummer, ref a, 0);
        name = new string(a.Name);
        zustand = a.Zustand;
        schluessel = new string(a.Schluessel);
        return da;
    }

    /// <summary>DISPLAY_DEVICEW</summary>
    [StructLayout(LayoutKind.Explicit, Size = 840)]
    private unsafe struct Anzeige
    {
        [FieldOffset(0)] public uint Groesse;
        [FieldOffset(4)] public fixed char Name[32];
        [FieldOffset(324)] public uint Zustand;
        [FieldOffset(584)] public fixed char Schluessel[128];
    }

    /// <summary>DEVMODEW, nur die gebrauchten Felder</summary>
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Modus
    {
        [FieldOffset(68)] public ushort Groesse;
        [FieldOffset(172)] public uint Breite;
        [FieldOffset(176)] public uint Hoehe;
        [FieldOffset(184)] public uint Bildrate;
    }

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplayDevices(string? geraet, uint nummer, ref Anzeige anzeige, uint schalter);

    [LibraryImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnumDisplaySettings(string geraet, uint nummer, ref Modus modus);
}
