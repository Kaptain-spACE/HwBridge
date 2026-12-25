using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace HwBridge;

/// <summary>
/// Das Symbol neben der Uhr. Läuft als normaler Benutzer ohne Adminrechte und liest nur mit.
/// Direkt über Windows statt über WinForms: Die Bibliothek käme sonst auch in den Teil mit Systemrechten.
/// </summary>
internal static unsafe partial class Symbol
{
    public const string Fensterklasse = "HwBridge.Symbol";
    public const uint StatusAnzeigen = 1, NeuStarten = 2, Ausblenden = 3, Ablegen = 4, OrdnerOeffnen = 5, Beenden = 6;

    private const uint KlickNachricht = 0x8001, NeueLageNachricht = 0x8002;
    private const uint AbfrageAlleMs = 5000;

    private static nint _fenster, _symbolLaeuft, _symbolSteht;
    private static uint _leisteNeu;
    private static bool _angemeldet;
    private static Lage _lage = Lage.Anfang;
    private static int _fragtGerade, _statusOffen, _schaltetGerade;
    private static volatile bool _beendet;

    // So viel Verlauf geht höchstens verloren, wenn der PC ausgeht. Auf die Nachricht beim Herunterfahren ist kein Verlass:
    // Am 25.12.2026 fehlten nach „shutdown.exe“ die Minuten seit dem letzten Ablegen.
    private static readonly TimeSpan AblegenAlle = TimeSpan.FromMinutes(5);
    private static readonly Lock AblageSchloss = new();
    private static long _naechsteAblage;
    private static int _legtGeradeAb;
    private static string _ablageStand = "noch nicht gespeichert";

    /// <param name="starten">Aufruf aus dem Startmenü: startet die Messung, falls sie nicht läuft.</param>
    public static int Laufen(bool starten)
    {
        using var nurEinmal = new Mutex(true, @"Local\HwBridge.Symbol", out var erster);
        if (!erster)
        {
            // Das Symbol ist schon da und merkt innerhalb von Sekunden selbst, dass wieder gemessen wird.
            if (starten) MessungStarten();
            return 0;
        }

        // Scharf auf jedem Bildschirm (Per-Monitor V2).
        SetProcessDpiAwarenessContext(-4);
        var modul = GetModuleHandle(null);
        var groesse = GetSystemMetricsForDpi(49, GetDpiForSystem());
        _symbolLaeuft = SymbolLaden("laeuft", groesse);
        _symbolSteht = SymbolLaden("steht", groesse);

        fixed (char* klasse = Fensterklasse)
        {
            var k = new WNDCLASS { Prozedur = &Fenster, Modul = modul, Name = klasse };
            if (RegisterClass(&k) == 0) throw new Win32Exception();
        }
        // Ein unsichtbares Hauptfenster, kein reines Nachrichtenfenster: Nur so kommt an, wenn die
        // Taskleiste neu startet und alle Symbole neu angemeldet werden müssen.
        _leisteNeu = RegisterWindowMessage("TaskbarCreated");
        _fenster = CreateWindowEx(0, Fensterklasse, _lage.Kurztext, 0x80000000, 0, 0, 0, 0, 0, 0, modul, 0);
        if (_fenster == 0) throw new Win32Exception();

        Zeigen();
        SetTimer(_fenster, 1, AbfrageAlleMs, 0);
        Abfragen();
        if (starten) Schalten("starten", MessungStarten);

        MSG m;
        while (GetMessage(&m, 0, 0, 0) > 0)
        {
            TranslateMessage(&m);
            DispatchMessage(&m);
        }
        return 0;
    }

    [UnmanagedCallersOnly]
    private static nint Fenster(nint fenster, uint nachricht, nint w, nint l)
    {
        try
        {
            switch (nachricht)
            {
                case 0x0113: // WM_TIMER
                    Abfragen();
                    AblegenWennFaellig();
                    return 0;
                case 0x0016: // WM_ENDSESSION: Windows wird beendet oder der Benutzer abgemeldet
                    if (w != 0) LetzteAblage();
                    return 0;
                case NeueLageNachricht:
                    Zeigen();
                    return 0;
                case KlickNachricht:
                    var ereignis = (uint)l & 0xFFFF;
                    if (ereignis is 0x400 or 0x401) Ausfuehren(StatusAnzeigen); // Klick oder Eingabetaste
                    if (ereignis == 0x007B) Menue(fenster, (short)(w & 0xFFFF), (short)((w >> 16) & 0xFFFF));
                    return 0;
                case 0x0111: // WM_COMMAND
                    Ausfuehren((uint)w & 0xFFFF);
                    return 0;
                case 0x0010: // WM_CLOSE
                    DestroyWindow(fenster);
                    return 0;
                case 0x0002: // WM_DESTROY
                    Abmelden();
                    LetzteAblage();
                    PostQuitMessage(0);
                    return 0;
            }
            if (nachricht == _leisteNeu && _leisteNeu != 0)
            {
                _angemeldet = false;
                Zeigen();
                return 0;
            }
        }
        catch (Exception e)
        {
            // Eine Ausnahme darf nicht in den Windows-Aufruf zurücklaufen, das beendete den Prozess.
            Debug.WriteLine(e);
        }
        return DefWindowProc(fenster, nachricht, w, l);
    }

    private static void Abfragen()
    {
        if (Interlocked.Exchange(ref _fragtGerade, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                Volatile.Write(ref _lage, Lage.AbfragenAsync(Rohr.Name).GetAwaiter().GetResult());
                PostMessage(_fenster, NeueLageNachricht, 0, 0);
            }
            finally
            {
                Volatile.Write(ref _fragtGerade, 0);
            }
        });
    }

    private static void Zeigen()
    {
        var lage = Volatile.Read(ref _lage);
        SetWindowText(_fenster, lage.Kurztext);

        var d = Angaben();
        d.Merkmale = 0x1 | 0x2 | 0x4 | 0x80; // Nachricht, Symbol, Hinweistext, Hinweistext anzeigen
        d.Nachricht = KlickNachricht;
        d.Symbol = lage.Frisch ? _symbolLaeuft : _symbolSteht;
        var text = lage.Kurztext.AsSpan(0, Math.Min(lage.Kurztext.Length, Lage.KurztextGrenze));
        text.CopyTo(new Span<char>(d.Hinweistext, 128));

        const uint anmelden = 0, aendern = 1, fassungSetzen = 4;
        if (_angemeldet && ShellNotifyIcon(aendern, &d) != 0) return;
        // Beim Anmelden an Windows ist die Taskleiste manchmal noch nicht so weit; die nächste Abfrage versucht es erneut.
        _angemeldet = ShellNotifyIcon(anmelden, &d) != 0;
        if (!_angemeldet) return;
        d.Fassung = 4;
        ShellNotifyIcon(fassungSetzen, &d);
    }

    private static void Abmelden()
    {
        var d = Angaben();
        ShellNotifyIcon(2, &d);
        _angemeldet = false;
    }

    private static NOTIFYICONDATA Angaben() => new() { Groesse = (uint)sizeof(NOTIFYICONDATA), Fenster = _fenster, Nummer = 1 };

    private static void Menue(nint fenster, int x, int y)
    {
        var menue = CreatePopupMenu();
        AppendMenu(menue, 0, StatusAnzeigen, "Status anzeigen");
        AppendMenu(menue, 0, NeuStarten, "Neu starten");
        AppendMenu(menue, 0x800, 0, null);
        AppendMenu(menue, Ablage.Eingeschaltet ? 0x8u : 0, Ablegen, "Verlauf auf SSD speichern"); // mit Häkchen
        AppendMenu(menue, Directory.Exists(Ablage.Ordner) ? 0 : 0x1u, OrdnerOeffnen, "Gespeicherte Verläufe öffnen"); // sonst grau
        AppendMenu(menue, 0x800, 0, null);
        AppendMenu(menue, 0, Ausblenden, "Symbol ausblenden");
        AppendMenu(menue, 0, Beenden, "Beenden");
        SetMenuDefaultItem(menue, StatusAnzeigen, 0);
        // Ohne Vordergrund bliebe das Menü offen, wenn man daneben klickt.
        SetForegroundWindow(fenster);
        TrackPopupMenu(menue, 0x2 | 0x20, x, y, 0, fenster, 0); // rechte Maustaste zählt auch, nach oben öffnen
        PostMessage(fenster, 0, 0, 0);
        DestroyMenu(menue);
    }

    private static void Ausfuehren(uint befehl)
    {
        switch (befehl)
        {
            case StatusAnzeigen: Status(); break;
            case NeuStarten: Schalten("neu starten", Neustart); break;
            case Beenden: Schalten("beenden", AllesBeenden); break;
            case Ausblenden:
                // Das Symbol legt den Verlauf ab; ohne den Hinweis hörte das unbemerkt auf.
                const int ja = 6;
                if (!Ablage.Eingeschaltet || MessageBox(_fenster, "Ohne das Symbol wird der Verlauf bis zur nächsten Anmeldung nicht mehr gespeichert.\n\nTrotzdem ausblenden?",
                    "HwBridge", 0x4 | 0x30 | 0x100 | 0x10000) == ja) DestroyWindow(_fenster);
                break;
            case Ablegen: AblageUmschalten(); break;
            case OrdnerOeffnen:
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), Ablage.Ordner)?.Dispose();
                break;
        }
    }

    private static void AblageUmschalten()
    {
        var an = !Ablage.Eingeschaltet;
        Ablage.Eingeschaltet = an;
        if (!an) return;
        // Sofort zeigen, dass es klappt, statt erst in einigen Minuten.
        Volatile.Write(ref _naechsteAblage, Environment.TickCount64 + (long)AblegenAlle.TotalMilliseconds);
        new Thread(() =>
        {
            var fehler = JetztAblegen();
            Meldung(fehler is null
                ? $"Der Verlauf wird ab jetzt alle {AblegenAlle.TotalMinutes:0} Minuten gespeichert, eine Datei je Tag:\n{Ablage.Ordner}\n\nBehalten werden die letzten {Ablage.TageBehalten} Tage mit Aufzeichnung, Älteres wird gelöscht."
                : $"Das Speichern ist eingeschaltet, hat aber gerade nicht geklappt:\n{fehler}\n\nHwBridge versucht es alle {AblegenAlle.TotalMinutes:0} Minuten erneut.",
                fehler is null ? 0x40u : 0x30u);
        }) { IsBackground = true }.Start();
    }

    private static void AblegenWennFaellig()
    {
        if (Environment.TickCount64 < Volatile.Read(ref _naechsteAblage) || !Ablage.Eingeschaltet) return;
        if (Interlocked.Exchange(ref _legtGeradeAb, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try { JetztAblegen(); }
            finally { Volatile.Write(ref _legtGeradeAb, 0); }
        });
    }

    /// <summary>Beim Beenden: sonst fehlten die Minuten seit dem letzten Ablegen.</summary>
    private static void LetzteAblage()
    {
        // Windows wartet beim Herunterfahren nur etwa fünf Sekunden.
        if (Ablage.Eingeschaltet && !_beendet) Task.Run(JetztAblegen).Wait(TimeSpan.FromSeconds(4));
    }

    /// <summary>Liefert den Fehlertext, null bei Erfolg.</summary>
    private static string? JetztAblegen()
    {
        lock (AblageSchloss)
        {
            string? fehler = null;
            var minuten = 0;
            try
            {
                var verlauf = Rohr.VerlaufHolenAsync(Rohr.VerlaufName, CancellationToken.None).GetAwaiter().GetResult();
                minuten = Ablage.Speichern(verlauf, Ablage.Ordner, DateTimeOffset.Now);
            }
            catch (Exception e) { fehler = Ablage.Fehlertext(e); }

            // Kurz nach dem Start ist noch keine Minute voll. Dann nicht „gespeichert“ melden und bald wiederkommen.
            if (fehler is not null) _ablageStand = $"{DateTime.Now:HH:mm} Uhr fehlgeschlagen: {fehler}";
            else if (minuten > 0) _ablageStand = $"zuletzt {DateTime.Now:HH:mm} Uhr";
            Volatile.Write(ref _naechsteAblage, Environment.TickCount64 + (long)AblegenAlle.TotalMilliseconds);
            return fehler;
        }
    }

    private static void Status()
    {
        if (Interlocked.Exchange(ref _statusOffen, 1) == 1) return;
        // Eigener Thread, damit das Symbol weiterläuft, solange das Fenster offen ist.
        new Thread(() =>
        {
            var ablage = Ablage.Eingeschaltet ? $"an, {Volatile.Read(ref _ablageStand)}" : "aus";
            Meldung($"{Volatile.Read(ref _lage).Bericht}\n\nVerlauf auf SSD speichern: {ablage}", 0x40);
            Volatile.Write(ref _statusOffen, 0);
        }) { IsBackground = true }.Start();
    }

    /// <summary>Starten, Neustarten oder Beenden im Hintergrund, damit das Symbol bedienbar bleibt. Immer nur eines davon.</summary>
    private static void Schalten(string was, Action schritt)
    {
        if (Interlocked.Exchange(ref _schaltetGerade, 1) == 1) return;
        new Thread(() =>
        {
            try { schritt(); }
            catch (Exception e) { Meldung($"HwBridge ließ sich nicht {was}.\n{e.Message}", 0x30); }
            finally { Volatile.Write(ref _schaltetGerade, 0); }
        }) { IsBackground = true }.Start();
    }

    private static void Neustart()
    {
        // Der Neustart leert den Verlauf im Arbeitsspeicher.
        if (Ablage.Eingeschaltet) JetztAblegen();
        if (MitAdminrechten(NeustartBefehl()) is not (null or 0))
            Meldung("HwBridge ließ sich nicht neu starten. Bitte HwBridge-Setup.exe erneut ausführen.", 0x30);
        Abfragen();
    }

    private static void MessungStarten()
    {
        if (MessungLaeuft()) return; // ohne unnötige Admin-Abfrage
        if (MitAdminrechten(AufgabenBefehl("/run")) is not (null or 0))
            Meldung("HwBridge ließ sich nicht starten. Bitte HwBridge-Setup.exe erneut ausführen.", 0x30);
        if (_fenster != 0) Abfragen();
    }

    private static void AllesBeenden()
    {
        if (MessungLaeuft())
        {
            // Vorher, denn mit der Messung verschwindet der Verlauf im Arbeitsspeicher.
            if (Ablage.Eingeschaltet) JetztAblegen();
            var ergebnis = MitAdminrechten(AufgabenBefehl("/end"));
            if (ergebnis is null) return; // Admin-Abfrage abgelehnt: Alles läuft weiter.
            if (ergebnis != 0)
            {
                Meldung("HwBridge ließ sich nicht beenden.", 0x30);
                return;
            }
        }
        _beendet = true;
        PostMessage(_fenster, 0x0010, 0, 0); // WM_CLOSE
    }

    /// <summary>
    /// Am Prozess erkannt, nicht an der Pipe: Auch eine Messung, die hängt und nicht mehr antwortet, muss sich beenden lassen.
    /// In Sitzung 0 laufen nur Dienste und Aufgaben ohne Bildschirm, bei HwBridge also nur der Hintergrundteil.
    /// </summary>
    internal static bool MessungLaeuft(string programm = "HwBridge")
    {
        var alle = Process.GetProcessesByName(programm);
        try { return alle.Any(p => p.SessionId == 0); }
        finally { foreach (var p in alle) p.Dispose(); }
    }

    /// <summary>Liefert das Ergebnis des Befehls, null bei abgelehnter Admin-Abfrage.</summary>
    private static int? MitAdminrechten(ProcessStartInfo befehl)
    {
        try
        {
            using var p = Process.Start(befehl)!;
            p.WaitForExit();
            return p.ExitCode;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return null;
        }
    }

    /// <summary>
    /// Dieser und <see cref="AufgabenBefehl"/> sind die einzigen Befehle mit Adminrechten. Deshalb nur volle Pfade aus dem
    /// Windows-Ordner und "/d": Ohne das führte cmd.exe einen Autostart-Befehl aus, den jedes Programm des Benutzers eintragen kann.
    /// </summary>
    internal static ProcessStartInfo NeustartBefehl()
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var aufgaben = Path.Combine(system, "schtasks.exe");
        var warten = Path.Combine(system, "ping.exe");
        // Die kurze Pause lässt den alten Teil enden, sonst ignoriert Windows den neuen Start.
        return AlsAdmin("cmd.exe", $"/d /c {aufgaben} /end /tn {Einrichtung.Dienst} & {warten} -n 3 127.0.0.1 >nul & {aufgaben} /run /tn {Einrichtung.Dienst}");
    }

    /// <param name="was">/run oder /end</param>
    internal static ProcessStartInfo AufgabenBefehl(string was) => AlsAdmin("schtasks.exe", $"{was} /tn {Einrichtung.Dienst}");

    private static ProcessStartInfo AlsAdmin(string programm, string argumente)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return new ProcessStartInfo(Path.Combine(system, programm), argumente)
        {
            WorkingDirectory = system,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
    }

    private static void Meldung(string text, uint art) => MessageBox(0, text, "HwBridge", art | 0x10000 | 0x40000); // nach vorn

    /// <summary>Nimmt aus der .ico-Datei das kleinste Bild, das mindestens so groß ist wie gebraucht.</summary>
    internal static (int Ort, int Laenge, int Groesse) BildWaehlen(ReadOnlySpan<byte> ico, int gebraucht)
    {
        var anzahl = BinaryPrimitives.ReadUInt16LittleEndian(ico[4..]);
        (int Ort, int Laenge, int Groesse) wahl = default;
        for (var i = 0; i < anzahl; i++)
        {
            var eintrag = ico.Slice(6 + 16 * i, 16);
            var g = eintrag[0] == 0 ? 256 : eintrag[0];
            var besser = wahl.Groesse == 0 || (wahl.Groesse < gebraucht ? g > wahl.Groesse : g >= gebraucht && g < wahl.Groesse);
            if (besser)
                wahl = ((int)BinaryPrimitives.ReadUInt32LittleEndian(eintrag[12..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(eintrag[8..]), g);
        }
        return wahl;
    }

    internal static byte[] SymbolDatei(string name)
    {
        using var quelle = typeof(Symbol).Assembly.GetManifestResourceStream($"{name}.ico")!;
        var daten = new byte[quelle.Length];
        quelle.ReadExactly(daten);
        return daten;
    }

    private static nint SymbolLaden(string name, int groesse)
    {
        var daten = SymbolDatei(name);
        var (ort, laenge, _) = BildWaehlen(daten, groesse);
        fixed (byte* p = daten)
        {
            var griff = CreateIconFromResourceEx(p + ort, (uint)laenge, 1, 0x00030000, groesse, groesse, 0);
            return griff != 0 ? griff : throw new Win32Exception();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASS
    {
        public uint Stil;
        public delegate* unmanaged<nint, uint, nint, nint, nint> Prozedur;
        public int KlasseExtra, FensterExtra;
        public nint Modul, Symbol, Zeiger, Hintergrund;
        public char* Menue;
        public char* Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint Fenster;
        public uint Nachricht;
        public nint W, L;
        public uint Zeit;
        public int X, Y;
        public uint Privat;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NOTIFYICONDATA
    {
        public uint Groesse;
        public nint Fenster;
        public uint Nummer, Merkmale, Nachricht;
        public nint Symbol;
        public fixed char Hinweistext[128];
        public uint Zustand, ZustandMaske;
        public fixed char Info[256];
        public uint Fassung;
        public fixed char InfoTitel[64];
        public uint InfoMerkmale;
        public Guid Kennung;
        public nint InfoSymbol;
    }

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    private static partial int ShellNotifyIcon(uint art, NOTIFYICONDATA* angaben);
    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleHandleW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandle(string? name);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClassW", SetLastError = true)]
    private static partial ushort RegisterClass(WNDCLASS* klasse);
    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowEx(uint exStil, string klasse, string titel, uint stil, int x, int y, int b, int h, nint eltern, nint menue, nint modul, nint daten);
    [LibraryImport("user32.dll")]
    private static partial int DestroyWindow(nint fenster);
    [LibraryImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static partial nint DefWindowProc(nint fenster, uint nachricht, nint w, nint l);
    [LibraryImport("user32.dll", EntryPoint = "GetMessageW")]
    private static partial int GetMessage(MSG* m, nint fenster, uint von, uint bis);
    [LibraryImport("user32.dll")]
    private static partial int TranslateMessage(MSG* m);
    [LibraryImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static partial nint DispatchMessage(MSG* m);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    private static partial int PostMessage(nint fenster, uint nachricht, nint w, nint l);
    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int code);
    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);
    [LibraryImport("user32.dll")]
    private static partial nint SetTimer(nint fenster, nint nummer, uint ms, nint prozedur);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowTextW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetWindowText(nint fenster, string text);
    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();
    [LibraryImport("user32.dll")]
    private static partial int DestroyMenu(nint menue);
    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int AppendMenu(nint menue, uint art, nuint nummer, string? text);
    [LibraryImport("user32.dll")]
    private static partial int SetMenuDefaultItem(nint menue, uint nummer, uint nachOrt);
    [LibraryImport("user32.dll")]
    private static partial int TrackPopupMenu(nint menue, uint art, int x, int y, int frei, nint fenster, nint rechteck);
    [LibraryImport("user32.dll")]
    private static partial int SetForegroundWindow(nint fenster);
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint eltern, string text, string titel, uint art);
    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateIconFromResourceEx(byte* daten, uint laenge, int symbol, uint fassung, int b, int h, uint art);
    [LibraryImport("user32.dll")]
    private static partial int SetProcessDpiAwarenessContext(nint art);
    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForSystem();
    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int was, uint dpi);
}
