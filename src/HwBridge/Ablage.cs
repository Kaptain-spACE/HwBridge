using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace HwBridge;

/// <summary>
/// Legt den Verlauf auf Wunsch als Tabelle auf der Festplatte ab, eine Datei je Tag. Das macht das Symbol mit den
/// Rechten des Benutzers: Der Teil mit Systemrechten soll weder in dessen Profil schreiben noch Schalter annehmen.
/// </summary>
internal static partial class Ablage
{
    /// <summary>Tage mit Aufzeichnung, nicht Kalendertage: So löscht eine falsch gestellte Uhr nicht alles.</summary>
    public const int TageBehalten = 30;
    private const string Schluessel = @"Software\HwBridge", Schalter = "VerlaufSpeichern";

    public static readonly string Ordner = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HwBridge", "Verlauf");

    /// <summary>Die häufigen Fälle auf Deutsch; .NET meldet sie auf Englisch.</summary>
    public static string Fehlertext(Exception e) => (e, e.HResult & 0xFFFF) switch
    {
        (NichtBereitException n, _) => Lage.Aus(n.Grund).Kurztext,
        (IOException, 32 or 33) => "Die Datei ist in einem anderen Programm geöffnet, zum Beispiel in Excel.",
        (IOException, 39 or 112) => "Auf dem Laufwerk ist kein Platz mehr.",
        (UnauthorizedAccessException, _) => "Windows lässt das Schreiben in den Ordner nicht zu.",
        _ => e.Message,
    };

    public static bool Eingeschaltet
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Schluessel);
            return k?.GetValue(Schalter) is 1;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Schluessel);
            k.SetValue(Schalter, value ? 1 : 0, RegistryValueKind.DWord);
        }
    }

    /// <summary>Beim Entfernen von HwBridge. Die abgelegten Tabellen gehören dem Benutzer und bleiben.</summary>
    public static void SchalterEntfernen() => Registry.CurrentUser.DeleteSubKeyTree(Schluessel, throwOnMissingSubKey: false);

    /// <summary>Hängt alle fertigen Minuten an, die noch nicht abgelegt sind, und liefert deren Anzahl.</summary>
    public static int Speichern(Aufzeichnung a, string ordner, DateTimeOffset jetzt)
    {
        Directory.CreateDirectory(ordner);
        var heute = DateOnly.FromDateTime(jetzt.LocalDateTime);
        var bisher = Dateien(ordner);
        // Dateien aus der Zukunft stammen von einer falsch gestellten Uhr und dürfen das Ablegen nicht anhalten.
        var zuletzt = bisher.Where(d => d.Tag <= heute).Select(d => LetzteMinute(d.Pfad)).Max();

        var kopf = Kopfzeile(a.Sensoren);
        // Die letzte Minute ist noch nicht zu Ende.
        var neu = Enumerable.Range(0, a.Minuten.Length - 1).Where(i => zuletzt is null || a.Minuten[i] > zuletzt).ToList();
        foreach (var tag in neu.GroupBy(i => DateOnly.FromDateTime(Rueckblick.Ortszeit(a.Minuten[i]).DateTime)))
        {
            var text = new StringBuilder();
            foreach (var i in tag) Zeile(text, a, i);
            Anhaengen(ordner, tag.Key, kopf, text.ToString());
        }

        foreach (var alt in Dateien(ordner).GroupBy(d => d.Tag).OrderByDescending(g => g.Key).Skip(TageBehalten).SelectMany(g => g))
            File.Delete(alt.Pfad);
        return neu.Count;
    }

    private static void Anhaengen(string ordner, DateOnly tag, string kopf, string text)
    {
        // Andere Sensoren als bisher (neue Hardware, neuer Treiber) passen nicht unter dieselben Spalten: neue Datei.
        var letzte = Dateien(ordner).Where(d => d.Tag == tag).OrderBy(d => d.Nummer).LastOrDefault();
        var passt = letzte.Pfad is not null && File.ReadLines(letzte.Pfad).FirstOrDefault() == kopf;
        var nummer = passt ? letzte.Nummer : letzte.Nummer + 1;
        var pfad = Path.Combine(ordner, $"HwBridge-{tag:yyyy-MM-dd}{(nummer > 1 ? $"-{nummer}" : "")}.csv");

        using var datei = new FileStream(pfad, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        // Nach einem Absturz kann die letzte Zeile halb geschrieben sein: abschneiden, sie kommt neu.
        datei.SetLength(EndeDerLetztenZeile(datei));
        datei.Position = datei.Length;
        // Mit Kennung am Anfang, sonst liest Excel "°C" falsch.
        if (datei.Length == 0) datei.Write([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(kopf + "\r\n")]);
        datei.Write(Encoding.UTF8.GetBytes(text));
        datei.Flush(flushToDisk: true); // sonst fehlte es nach einem Stromausfall
    }

    /// <summary>Strichpunkt und Dezimalkomma, damit ein deutsches Excel die Datei per Doppelklick richtig öffnet.</summary>
    internal static string Kopfzeile(IReadOnlyList<Messpunkt> sensoren)
    {
        var text = new StringBuilder("Zeit;UTC-Versatz");
        foreach (var p in sensoren)
        {
            var name = $"{p.Hardware} / {p.Name}{(p.Unit.Length > 0 ? $" [{p.Unit}]" : "")} ({p.Type})";
            // Gerätenamen stammen von Fremden: Sie dürfen weder Spalten verschieben noch als Excel-Formel gelten.
            name = name.Replace(';', ' ').Replace('"', ' ').TrimStart('=', '+', '-', '@', ' ');
            text.Append($";{name} Min;{name} Mittel;{name} Max");
        }
        return text.ToString();
    }

    private static void Zeile(StringBuilder text, Aufzeichnung a, int i)
    {
        var zeit = Rueckblick.Ortszeit(a.Minuten[i]);
        text.Append(zeit.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(';').Append(zeit.ToString("zzz", CultureInfo.InvariantCulture));
        foreach (var w in a.Werte)
            text.Append(';').Append(Zahl(w.Min[i])).Append(';').Append(Zahl(w.Mittel[i])).Append(';').Append(Zahl(w.Max[i]));
        text.Append("\r\n");
    }

    private static string Zahl(float wert) =>
        float.IsNaN(wert) ? "" : Ausgabe.Runden(wert)!.Value.ToString("0.###", CultureInfo.InvariantCulture).Replace('.', ',');

    /// <summary>Die letzte vollständig geschriebene Minute einer Datei, null bei einer leeren oder unlesbaren.</summary>
    internal static long? LetzteMinute(string pfad)
    {
        using var datei = new FileStream(pfad, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var ende = EndeDerLetztenZeile(datei);
        if (ende == 0) return null;
        var anfang = EndeDerLetztenZeile(datei, ende - 1);
        var zeile = new byte[Math.Min(ende - anfang, 64)];
        datei.Position = anfang;
        datei.ReadExactly(zeile);
        var teile = Encoding.UTF8.GetString(zeile).Split(';');
        return teile.Length > 1 && DateTimeOffset.TryParseExact(teile[0] + teile[1].Trim(), "yyyy-MM-dd HH:mmzzz",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var zeit) ? zeit.ToUnixTimeMilliseconds() : null;
    }

    /// <summary>Stelle hinter dem letzten Zeilenumbruch vor <paramref name="vor"/>, 0 ohne einen.</summary>
    private static long EndeDerLetztenZeile(FileStream datei, long? vor = null)
    {
        var puffer = new byte[16 * 1024];
        for (var bis = vor ?? datei.Length; bis > 0;)
        {
            var stueck = (int)Math.Min(puffer.Length, bis);
            datei.Position = bis - stueck;
            datei.ReadExactly(puffer, 0, stueck);
            var fund = Array.LastIndexOf(puffer, (byte)'\n', stueck - 1);
            if (fund >= 0) return bis - stueck + fund + 1;
            bis -= stueck;
        }
        return 0;
    }

    /// <summary>Nur die eigenen Dateien. Was der Benutzer sonst in den Ordner legt, bleibt unberührt.</summary>
    private static List<(string Pfad, DateOnly Tag, int Nummer)> Dateien(string ordner)
    {
        var liste = new List<(string, DateOnly, int)>();
        foreach (var pfad in Directory.EnumerateFiles(ordner, "HwBridge-*.csv"))
        {
            var m = Dateiname().Match(Path.GetFileName(pfad));
            if (m.Success && DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var tag))
                liste.Add((pfad, tag, m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 1));
        }
        return liste;
    }

    [GeneratedRegex(@"^HwBridge-(\d{4}-\d\d-\d\d)(?:-(\d{1,4}))?\.csv$")]
    private static partial Regex Dateiname();
}
