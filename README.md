# HwBridge

Über diese Schnittstelle (MCP) lesen KI-Programme die Hardware eines Windows-PCs aus:
Sensoren, Komponenten, BIOS, Treiber und laufende Programme. Nur lesend, nur lokal.

**Setup und Einrichtung: [hilpoltsteiner.eu/hwbridge](https://hilpoltsteiner.eu/hwbridge/)**

**Grundsatz:** Wir stellen nur die Schnittstelle, alles andere macht die KI. Nicht im Programm sind
Bewertungen, Warnungen, Messwertanzeige und Lüftersteuerung. Die einzige Oberfläche ist das
Symbol neben der Uhr: Es sagt, ob HwBridge läuft, und schaltet das Speichern des Verlaufs ein und aus.

## Abfragen

| Name | Liefert |
|---|---|
| `status` | Läuft der Hintergrundteil, wie frisch sind die Werte, was ist nicht lesbar |
| `list_sensors` | Alle Geräte und Sensornamen |
| `read_sensors` | Aktuelle Werte nach Typ und Einheit gruppiert, auf Wunsch mit Minimum, Maximum und Mittel seit Start |
| `sample_sensors` | Beobachtet ausgewählte Sensoren 2 bis 30 Sekunden |
| `sensor_history` | Verlauf ausgewählter Sensoren mit Uhrzeiten, bis 24 Stunden zurück |
| `components` | CPU, Mainboard, BIOS, RAM, Grafikkarten mit ihren Monitoren, Laufwerke, Windows |
| `drivers` | Treiber mit Hersteller, Version und Datum |
| `processes` | Laufende Programme mit CPU-Anteil, Arbeitsspeicher und Pfad |

Seriennummern und Startbefehle werden nicht ausgegeben. Programmpfade können den Windows-Benutzernamen enthalten.

## Aufbau

Eine .exe mit drei Aufgaben (sechs weitere Aufrufe nutzt nur das Setup, siehe `Program.cs`):

- `HwBridge.exe hintergrund <Benutzer-SID>` läuft als Systemkonto in der geplanten Aufgabe „HwBridge“ ab der Anmeldung.
  Liest alle 2 Sekunden (RAM-Riegel alle 10, Laufwerke jede Minute) und schreibt den letzten Stand in eine Named Pipe.
  Nimmt selbst keine Eingaben an. Den Verlauf hält er im Arbeitsspeicher und gibt ihn über eine zweite Pipe heraus.
- `HwBridge.exe mcp` wird vom KI-Programm gestartet, läuft ohne Adminrechte und holt den Stand aus der Pipe.
  Komponenten, Treiber und Programme liest dieser Teil direkt aus Windows.
- `HwBridge.exe symbol` zeigt neben der Uhr einen Chip: grün mit frischen Werten, sonst grau. Läuft ohne Adminrechte in der
  geplanten Aufgabe „HwBridge Symbol“ ab der Anmeldung. Menü: Status anzeigen, Neu starten (mit Admin-Abfrage), Verlauf
  auf SSD speichern, Gespeicherte Verläufe öffnen, Symbol ausblenden (gemessen wird weiter), Beenden (stoppt auch die Messung, mit Admin-Abfrage). Beides gilt
  bis zur nächsten Anmeldung; früher geht es über das Startmenü, „HwBridge starten“ (`HwBridge.exe starten`). Gezeichnet mit
  `werkzeug/symbol-zeichnen.py`. Windows 11 versteckt neue Symbole: einblenden unter Einstellungen → Personalisierung →
  Taskleiste → Weitere Taskleistensymbole.

Voraussetzungen: Windows 10 ab Fassung 1809 oder Windows 11 mit x64-Prozessor. Den Treiber [PawnIO](https://pawnio.eu) holt
das Setup, wenn er fehlt.
Die Sensoren liest [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0).

## Verlauf

- **Im Arbeitsspeicher, immer an:** die letzte Stunde mit jeder Messung, dazu 24 Stunden Laufzeit je Minute mit Minimum, Mittel
  und Maximum. Bei 270 Sensoren sind das rund 7 MB. Nach einem Neustart von Windows oder HwBridge beginnt er neu.
  Nach dem Herunterfahren mit Schnellstart (bei Windows üblich) läuft er weiter, ebenso Minimum, Maximum und Mittel „seit Start“.
- **Auf der Festplatte, nur auf Wunsch:** Rechtsklick auf das Symbol → „Verlauf auf SSD speichern“. Das Symbol hängt dann alle
  5 Minuten die neuen Minuten an eine CSV-Datei je Tag unter `%LOCALAPPDATA%\HwBridge\Verlauf` an, außerdem beim Neustarten und
  Beenden über das Menü und, wenn Windows ihm Bescheid gibt, beim Abmelden und Herunterfahren. Geht der PC ohne Vorwarnung aus,
  fehlen höchstens rund 5 Minuten. Bei 270 Sensoren sind es rund 5 MB am Tag.
  Die Dateien haben Strichpunkt und Dezimalkomma, für ein deutsches Excel. Ändern sich die Sensoren, beginnt eine weitere Datei
  (`…-2.csv`). Behalten werden die letzten 30 Tage mit Aufzeichnung.
  In Excel nur ansehen: Speichert Excel die Datei von heute, ändert es das Datumsformat, und Minuten können danach doppelt vorkommen. Ohne das Symbol wird nicht gespeichert.
- Das Symbol schreibt die Dateien mit den Rechten des Benutzers; der Teil mit Systemrechten schreibt nicht ins Benutzerprofil.
- Beim Entfernen von HwBridge bleiben die Dateien liegen.

## Sicherheit

- Kein Netzwerk: keine offenen Ports, keine Verbindungen nach außen. Die Pipe lehnt Fernzugriffe ab.
- Die Pipe darf nur der Benutzer lesen, der bei der Einrichtung angemeldet war; schreiben darf niemand. Der MCP-Teil prüft, dass
  die Gegenseite den Administratoren gehört.
- Der Hintergrundteil läuft als Systemkonto, damit Programme des Benutzers ihm nicht über Umgebungsvariablen
  (`DOTNET_STARTUP_HOOKS`, `CORECLR_PROFILER`, `DOTNET_ROOT`) Code unterschieben können. Der Programmordner ist nur für
  Admins beschreibbar, und Bibliotheken lädt der Hintergrundteil nur von dort und aus Windows, nie über den Suchpfad.
- Lüftersteuerungen und Netzteile mit USB-Anschluss werden nicht abgefragt, damit der Teil mit Systemrechten möglichst
  wenig mit angesteckten Geräten zu tun hat. Einschalten: `IsControllerEnabled` und `IsPsuEnabled` in `SensorLeser.cs`.
- USB-Laufwerke werden nicht ausgelesen, weil die Bibliothek sie sonst bei jeder Abfrage weckt. Beim Start und beim Anstecken
  stellt sie einmal fest, was es für ein Laufwerk ist; das lässt sich nicht abschalten.
- Programm-, Geräte- und Treibernamen stammen von Fremden. Unsichtbare Zeichen, Zeilenumbrüche und Überlänge werden
  entfernt, und die Anleitung sagt der KI, dass darin keine Anweisungen stehen. Das erschwert Missbrauch, verhindert ihn
  aber nicht sicher.
- Die Paketstände sind samt Prüfsummen in `packages.lock.json` festgeschrieben; weicht etwas ab, bricht der Bau ab.
  Aktualisieren: Version in der Projektdatei ändern, dann `dotnet restore <Projekt> -p:RestoreLockedMode=false`.
- Was die KI abfragt, geht an deren Anbieter. Dazu gehören Programmnamen und Pfade.
- Das Setup ist nicht signiert. Windows zeigt deshalb bei heruntergeladenen Dateien eine SmartScreen-Warnung.
- Die .NET-Laufzeit steckt im Programm. Ihre Sicherheitsupdates kommen nicht über Windows, sondern nur mit einem neu gebauten
  Setup.

## Einrichten

`HwBridge-Setup.exe` starten. Es

1. installiert das Programm nach `C:\Program Files\HwBridge`,
2. lädt nach Rückfrage den Treiber PawnIO vom Hersteller, geprüft gegen eine feste Prüfsumme, falls er fehlt,
3. richtet Autostart und Symbol ein und startet beides,
4. trägt HwBridge als normaler Benutzer in Claude Code und die Claude-App ein, wenn sie installiert sind. Andere Einträge bleiben erhalten, von der
   Datei der Claude-App bleibt eine Sicherung (`claude_desktop_config.json.vor-hwbridge`),
5. zeigt, was geklappt hat, und den Eintrag für andere KI-Programme.

HwBridge arbeitet je PC für einen Benutzer. Richtet es ein zweiter ein, fragt das Setup nach.

Aktualisieren: neueres Setup starten, danach offene KI-Programme neu starten. Entfernen: Windows → Installierte Apps. Das
nimmt auch die Einträge in den KI-Programmen zurück; PawnIO bleibt, weil andere Programme ihn nutzen können.
Störungen stehen in `C:\Program Files\HwBridge\hintergrund.log`.

Noch nicht ausprobiert: ein PC ohne PawnIO (Laden und Prüfen sind getestet, die Installation nicht), eine echte Claude-App
und ein frisches Windows.

## Bauen und testen

Braucht das .NET-10-SDK und Inno Setup 6 (`winget install JRSoftware.InnoSetup`).

```powershell
powershell -ExecutionPolicy Bypass -File setup\bauen.ps1   # Tests, Programm, Lizenzhinweise, dist\HwBridge-Setup.exe
```

Die Versionsnummer steht nur in `src/HwBridge/HwBridge.csproj`, Adresse und Prüfsumme von PawnIO in `setup/HwBridge.iss`.

## Bekannte Eigenheiten (Stand Bibliothek 0.9.6)

- **Kernspannung „VID“ bei Ryzen 7000 bis 9000** rechnet die Bibliothek mit einer alten Formel. Der Wert wird weggelassen.
- **Vcore auf dem ASRock B650 PG Lightning** kommt doppelt so hoch an und wird mit 0,5 korrigiert (gegen HWMonitor
  geprüft, am Wert vermerkt). Auf anderen unbekannten Boards ist derselbe Fehler möglich.
- **NVIDIA- und AMD-Grafik im Akkubetrieb** wird nicht gelesen, damit die Karte schlafen kann. Die Werte sind dann
  „unavailable“ mit Hinweis.
- **Board-Kanäle ohne Namen** („Voltage #2“, „Fan #1“) werden unverändert durchgereicht.
- **CPU-Temperatur 0 °C** ist ein gescheiterter Leseversuch und gilt als fehlend.
- **„GPU Core“ in Watt bei der Grafik im Ryzen** („AMD Radeon(TM) Graphics“) ist die Leistung der CPU-Kerne und wird
  weggelassen.
- **Doppelte Kennungen:** Die Bibliothek gibt „GPU Bus“ und „GPU Memory“ dieselbe. HwBridge nimmt den Namen dazu.
- **Mehrfache Namen** („D3D Copy“, zwei gleiche Laufwerke) werden durchnummeriert.
- **Laufwerksaktivität und Datenrate** sind nach dem Start und nach Standby eine Abfrage lang „unavailable“: Die Bibliothek
  rechnet die Standbyzeit mit und meldet dann bis zu 100 % Aktivität und eine viel zu niedrige Rate.
- **RAM-Timings** kommen nur auf Nachfrage; `read_sensors` nennt, dass sie fehlen.
- **Treiberdatum:** Windows (WMI) vertauscht Tag und Monat, wenn der Tag höchstens 12 ist (gesehen auf deutschem Windows).
  HwBridge liest es aus der Registry.
- **Auflösung:** Windows (WMI) nennt sie auch für Grafikkarten ohne Monitor. HwBridge fragt die Anzeigeverwaltung.

Die Sonderfälle der Sensoren stehen in `Einordnung.cs` und `SensorLeser.cs`, die von Windows in `Windowsdaten.cs`.

## Lizenz

[MIT](LICENSE). Die verwendeten Bibliotheken behalten ihre eigenen Lizenzen; das Setup legt sie als `LIZENZEN.txt` bei.
Die Homepage liegt in `homepage/`, ihre Schrift Barlow steht unter der [OFL](homepage/schrift/OFL.txt).
