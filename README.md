# Hardware-Brücke

Arbeitsname. Über diese Schnittstelle (MCP) lesen KI-Programme die Hardware eines Windows-PCs aus:
Sensoren, Komponenten, BIOS, Treiber und laufende Programme. Nur lesend, nur lokal.

**Grundsatz:** Wir stellen nur die Schnittstelle, alles andere macht die KI. Nicht im Programm sind
Bewertungen, Warnungen, gespeicherter Verlauf, eigene Oberfläche und Lüftersteuerung.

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

Eine .exe mit zwei Aufgaben:

- `HardwareBruecke.exe hintergrund` läuft mit Adminrechten als geplante Aufgabe „HardwareBruecke“ ab der Anmeldung.
  Liest alle 2 Sekunden (Laufwerke und RAM-Riegel alle 10) und schreibt den letzten Stand in eine Named Pipe.
  Nimmt selbst keine Eingaben an.
- `HardwareBruecke.exe mcp` wird vom KI-Programm gestartet, läuft ohne Adminrechte und holt den Stand aus der Pipe.
  Komponenten, Treiber und Programme liest dieser Teil direkt aus Windows.

Voraussetzungen: Windows 10/11 (64 Bit), .NET-10-Laufzeit, Treiber [PawnIO](https://pawnio.eu).
Die Sensoren liest [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).

## Bauen, testen, einrichten

```powershell
dotnet test tests\HardwareBruecke.Tests -c Release
dotnet publish src\HardwareBruecke -c Release -o dist
# in einer PowerShell mit Adminrechten:
powershell -ExecutionPolicy Bypass -File einrichten.ps1 -Benutzer "$env:COMPUTERNAME\$env:USERNAME"
# einmalig, ohne Adminrechte:
claude mcp add --scope user hardware -- "C:\Program Files\HardwareBruecke\HardwareBruecke.exe" mcp
```

Nach einer Aktualisierung offene Claude-Sitzungen neu starten. Entfernen: `entfernen.ps1`.
Störungen stehen in `C:\Program Files\HardwareBruecke\hintergrund.log`.

## Bekannte Eigenheiten (Stand Bibliothek 0.9.6)

- **Kernspannung „VID“ bei Ryzen 7000 bis 9000** rechnet die Bibliothek mit einer alten Formel. Der Wert wird weggelassen.
- **Vcore auf dem ASRock B650 PG Lightning** kommt doppelt so hoch an und wird mit 0,5 korrigiert (gegen HWMonitor
  geprüft, am Wert vermerkt). Auf anderen unbekannten Boards ist derselbe Fehler möglich.
- **Board-Kanäle ohne Namen** („Voltage #2“, „Fan #1“) werden unverändert durchgereicht.

Alle Sonderfälle stehen in `src/HardwareBruecke/Einordnung.cs`.
