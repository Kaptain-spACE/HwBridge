using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HwBridge;

/// <summary>
/// Trägt HwBridge in Claude Code und in die Claude-App ein oder aus. Läuft immer als normaler Benutzer.
/// </summary>
internal static class Verbindung
{
    [Flags]
    public enum Ergebnis { Nichts = 0, ClaudeCode = 1, ClaudeApp = 2, FehlerCode = 4, FehlerApp = 8 }

    private const string Eintrag = "hwbridge";
    private static readonly string Programm = Path.Combine(AppContext.BaseDirectory, "HwBridge.exe");

    public static int Verbinden() => (int)Alle(eintragen: true);

    public static int Trennen()
    {
        var ergebnis = Alle(eintragen: false);
        Ablage.SchalterEntfernen();
        return (int)ergebnis;
    }

    private static Ergebnis Alle(bool eintragen)
    {
        var ergebnis = Ergebnis.Nichts;
        if (ClaudeFinden() is { } claude)
            ergebnis |= ClaudeCode(claude, eintragen) ? Ergebnis.ClaudeCode : Ergebnis.FehlerCode;
        var (orte, nieGestartet) = AppOrdner(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), auchVerlassene: !eintragen);
        foreach (var ordner in orte)
            ergebnis |= AppEintrag(ordner, Programm, eintragen) ? Ergebnis.ClaudeApp : Ergebnis.FehlerApp;
        if (eintragen && nieGestartet) ergebnis |= Ergebnis.FehlerApp;
        return ergebnis;
    }

    // ---- Claude Code: über dessen eigenen Befehl, weil laufende Sitzungen die Datei ständig neu schreiben.

    private static string? ClaudeFinden()
    {
        var profil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var orte = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(profil, ".local", "bin"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"))
            .Where(Path.IsPathFullyQualified);
        foreach (var ort in orte)
            foreach (var name in new[] { "claude.exe", "claude.cmd" })
                if (Path.Combine(ort, name) is var datei && File.Exists(datei)) return datei;

        // Wer nur die Erweiterung für VS Code hat, findet das Programm dort. Neueste Fassung zuerst.
        var erweiterungen = new DirectoryInfo(Path.Combine(profil, ".vscode", "extensions"));
        return !erweiterungen.Exists ? null : erweiterungen.EnumerateDirectories("anthropic.claude-code-*")
            .OrderByDescending(d => d.LastWriteTimeUtc)
            .Select(d => Path.Combine(d.FullName, "resources", "native-binary", "claude.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static bool ClaudeCode(string claude, bool eintragen)
    {
        // Entfernen meldet einen Fehler, wenn es den Eintrag nicht gab; das ist in Ordnung.
        var entfernt = Aufrufen(claude, $"mcp remove --scope user {Eintrag}");
        return eintragen ? Aufrufen(claude, $"mcp add --scope user {Eintrag} -- \"{Programm}\" mcp") : entfernt;
    }

    private static bool Aufrufen(string claude, string argumente)
    {
        try
        {
            using var p = Process.Start(AufrufVon(claude, argumente))!;
            _ = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (p.WaitForExit(20_000)) return p.ExitCode == 0;
            p.Kill(entireProcessTree: true);
            return false;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Eine .cmd-Datei braucht cmd.exe; mit /s bleiben die Anführungszeichen im Inneren erhalten.</summary>
    internal static ProcessStartInfo AufrufVon(string claude, string argumente)
    {
        var istSkript = claude.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        return new ProcessStartInfo(
            istSkript ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : claude,
            istSkript ? $"/d /s /c \"\"{claude}\" {argumente}\"" : argumente)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
    }

    // ---- Claude-App: eine JSON-Datei, je nach Installationsart und Alter der App an verschiedenen Orten.

    /// <summary>
    /// Nur Ordner, die es schon gibt. Anlegen darf HwBridge keinen: Ist der neue Ordner unter "Claude-Data" da, hält die
    /// App ihren Umzug dorthin für erledigt und startete ohne die bisherigen Einstellungen.
    /// Nach dem Umzug bleibt der alte Ordner als leere Hülle stehen; dort einzutragen bliebe ohne Wirkung.
    /// </summary>
    internal static (List<string> Orte, bool NieGestartet) AppOrdner(string appData, string localAppData, bool auchVerlassene)
    {
        var orte = new List<string>();
        var nieGestartet = false;
        if (Path.Combine(appData, "Claude") is var klassisch && Directory.Exists(klassisch)) orte.Add(klassisch);
        foreach (var paket in new[] { "Claude_pzs8sxrjxfjjc", "AnthropicPBC.Claude_fnn82j28hfe8t" })
        {
            var neu = Path.Combine(localAppData, "Claude-Data", paket.ToLowerInvariant());
            var imPaket = Path.Combine(localAppData, "Packages", paket);
            var alt = Path.Combine(imPaket, "LocalCache", "Roaming", "Claude");
            var gibtNeu = Directory.Exists(neu);
            if (gibtNeu) orte.Add(neu);
            if (Directory.Exists(alt) && (!gibtNeu || auchVerlassene)) orte.Add(alt);
            else if (!gibtNeu && Directory.Exists(imPaket)) nieGestartet = true;
        }
        // Hat die App ihre Daten im gewöhnlichen Ordner, braucht es den im Paket nicht.
        return (orte, nieGestartet && orte.Count == 0);
    }

    internal static bool AppEintrag(string ordner, string programm, bool eintragen)
    {
        var datei = Path.Combine(ordner, "claude_desktop_config.json");
        try
        {
            var vorhanden = File.Exists(datei);
            if (!vorhanden && !eintragen) return true;
            var alt = vorhanden ? File.ReadAllText(datei) : "";
            if (Aendern(alt, programm, eintragen) is not { } neu) return false;
            if (neu == alt) return true;

            var vorlaeufig = datei + ".neu";
            // Nur die erste Sicherung zeigt den Stand vor HwBridge.
            var sicherung = datei + ".vor-hwbridge";
            File.WriteAllText(vorlaeufig, neu, new UTF8Encoding(false));
            if (vorhanden) File.Replace(vorlaeufig, datei, File.Exists(sicherung) ? null : sicherung);
            else File.Move(vorlaeufig, datei);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Ändert nur den eigenen Eintrag. Liefert null, wenn die Datei nicht lesbar ist; dann bleibt sie unangetastet.</summary>
    internal static string? Aendern(string alt, string programm, bool eintragen)
    {
        try
        {
            var wurzel = string.IsNullOrWhiteSpace(alt) ? new JsonObject()
                : JsonNode.Parse(alt, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
            if (wurzel is null) return null;
            if (wurzel["mcpServers"] is not JsonObject server)
            {
                if (wurzel["mcpServers"] is not null) return null;
                if (!eintragen) return alt;
                wurzel["mcpServers"] = server = [];
            }

            var soll = new JsonObject { ["command"] = programm, ["args"] = new JsonArray("mcp") };
            if (eintragen ? JsonNode.DeepEquals(server[Eintrag], soll) : !server.ContainsKey(Eintrag)) return alt;
            if (eintragen) server[Eintrag] = soll;
            else server.Remove(Eintrag);
            return wurzel.ToJsonString(new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
