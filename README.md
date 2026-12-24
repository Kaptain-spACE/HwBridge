# HwBridge

Über diese Schnittstelle (MCP) lesen KI-Programme die Hardware eines Windows-PCs aus:
Sensoren, Komponenten, BIOS, Treiber und laufende Programme. Nur lesend, nur lokal.

**Grundsatz:** Wir stellen nur die Schnittstelle, alles andere macht die KI. Nicht im Programm sind
Bewertungen, Warnungen, gespeicherter Verlauf, Messwertanzeige und Lüftersteuerung. Die einzige Oberfläche ist das
Symbol neben der Uhr, das nur sagt, ob HwBridge läuft.

## Abfragen

| Name | Liefert |
|---|---|
| `status` | Läuft der Hintergrundteil, wie frisch sind die Werte, was ist nicht lesbar |
| `list_sensors` | Alle Geräte und Sensornamen |
| `read_sensors` | Aktuelle Werte, auf Wunsch mit Minimum, Maximum und Mittel seit Start |
| `sample_sensors` | Beobachtet ausgewählte Sensoren 2 bis 30 Sekunden |
| `components` | CPU, Mainboard, BIOS, RAM, Grafikkarte, Laufwerke, Windows |
| `drivers` | Treiber mit Hersteller, Version und Datum |
| `processes` | Laufende Programme mit CPU-Anteil, Arbeitsspeicher und Pfad |

Seriennummern und Startbefehle werden nicht ausgegeben. Programmpfade können den Windows-Benutzernamen enthalten.

## Aufbau

Eine .exe mit drei Aufgaben:

- `HwBridge.exe hintergrund <Benutzer-SID>` läuft als Systemkonto in der geplanten Aufgabe „HwBridge“ ab der Anmeldung.
  Liest alle 2 Sekunden (Laufwerke und RAM-Riegel alle 10) und schreibt den letzten Stand in eine Named Pipe.
  Nimmt selbst keine Eingaben an.
- `HwBridge.exe mcp` wird vom KI-Programm gestartet, läuft ohne Adminrechte und holt den Stand aus der Pipe.
  Komponenten, Treiber und Programme liest dieser Teil direkt aus Windows.
- `HwBridge.exe symbol` zeigt neben der Uhr einen Chip: grün mit frischen Werten, sonst grau. Läuft ohne Adminrechte in der
  geplanten Aufgabe „HwBridge Symbol“ ab der Anmeldung. Menü: Status anzeigen, Neu starten (mit Admin-Abfrage), Symbol
  ausblenden. Wieder einblenden: `& "C:\Program Files\HwBridge\HwBridge.exe" symbol`. Gezeichnet mit
  `werkzeug/symbol-zeichnen.py`. Windows 11 versteckt neue Symbole: einblenden unter Einstellungen → Personalisierung →
  Taskleiste → Weitere Taskleistensymbole.

Voraussetzungen: Windows 10/11 (64 Bit), .NET-10-Laufzeit, Treiber [PawnIO](https://pawnio.eu).
Die Sensoren liest [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).

## Sicherheit

- Kein Netzwerk: keine offenen Ports, keine Verbindungen nach außen. Die Pipe lehnt Fernzugriffe ab.
- Die Pipe darf nur der bei der Einrichtung angegebene Benutzer lesen, schreiben darf niemand. Der MCP-Teil prüft, dass
  die Gegenseite den Administratoren gehört.
- Der Hintergrundteil läuft als Systemkonto, damit Programme des Benutzers ihm nicht über Umgebungsvariablen
  (`DOTNET_STARTUP_HOOKS`, `CORECLR_PROFILER`, `DOTNET_ROOT`) Code unterschieben können. Der Programmordner ist nur für
  Admins beschreibbar, und Bibliotheken lädt der Hintergrundteil nur von dort und aus Windows, nie über den Suchpfad.
- Lüftersteuerungen und Netzteile mit USB-Anschluss werden nicht abgefragt, damit der Teil mit Systemrechten keine Daten
  angesteckter Geräte verarbeitet. Einschalten: `IsControllerEnabled` und `IsPsuEnabled` in `SensorLeser.cs`.
- Programm-, Geräte- und Treibernamen stammen von Fremden. Unsichtbare Zeichen, Zeilenumbrüche und Überlänge werden
  entfernt, und die Anleitung sagt der KI, dass darin keine Anweisungen stehen. Das erschwert Missbrauch, verhindert ihn
  aber nicht sicher.
- Die Paketstände sind samt Prüfsummen in `packages.lock.json` festgeschrieben; weicht etwas ab, bricht der Bau ab.
  Aktualisieren: Version in der Projektdatei ändern, dann `dotnet restore <Projekt> -p:RestoreLockedMode=false`.
- Was die KI abfragt, geht an deren Anbieter. Dazu gehören Programmnamen und Pfade.

## Bauen, testen, einrichten

```powershell
dotnet test tests\HwBridge.Tests -c Release
dotnet publish src\HwBridge -c Release -o dist
# in einer PowerShell mit Adminrechten:
powershell -ExecutionPolicy Bypass -File einrichten.ps1 -Benutzer "$env:COMPUTERNAME\$env:USERNAME"
# einmalig, ohne Adminrechte:
claude mcp add --scope user hwbridge -- "C:\Program Files\HwBridge\HwBridge.exe" mcp
```

Nach einer Aktualisierung offene Claude-Sitzungen neu starten. Entfernen: `entfernen.ps1`.
Störungen stehen in `C:\Program Files\HwBridge\hintergrund.log`.

## Bekannte Eigenheiten (Stand Bibliothek 0.9.6)

- **Kernspannung „VID“ bei Ryzen 7000 bis 9000** rechnet die Bibliothek mit einer alten Formel. Der Wert wird weggelassen.
- **Vcore auf dem ASRock B650 PG Lightning** kommt doppelt so hoch an und wird mit 0,5 korrigiert (gegen HWMonitor
  geprüft, am Wert vermerkt). Auf anderen unbekannten Boards ist derselbe Fehler möglich.
- **Board-Kanäle ohne Namen** („Voltage #2“, „Fan #1“) werden unverändert durchgereicht.

Alle Sonderfälle stehen in `src/HwBridge/Einordnung.cs`.
