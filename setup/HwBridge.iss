; Das Setup von HwBridge. Gebaut wird es mit setup\bauen.ps1.
#ifndef Fassung
  #error Bitte setup\bauen.ps1 aufrufen.
#endif

[Setup]
AppId={{BEF001CA-A707-43F6-9801-41AC344592D1}
AppName=HwBridge
AppPublisher=Florian Hilpoltsteiner
AppPublisherURL=https://hilpoltsteiner.eu/hwbridge/
AppVersion={#Fassung}
AppVerName=HwBridge {#Fassung}
UninstallDisplayName=HwBridge
VersionInfoVersion={#Fassung}
DefaultDirName={autopf}\HwBridge
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.17763
; Gesperrte Dateien benennt AltesWegraeumen um. Windows soll dafür keine KI-Programme schließen.
CloseApplications=no
; Mittendrin wären die alten Dateien schon weg und die neuen noch nicht vollständig.
AllowCancelDuringInstall=no
SetupLogging=yes
SetupMutex=HwBridge-Setup
WizardStyle=modern
SetupIconFile=..\src\HwBridge\Symbole\laeuft.ico
UninstallDisplayIcon={app}\HwBridge.exe
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=HwBridge-Setup

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Files]
Source: "..\dist\programm\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\HwBridge starten"; Filename: "{app}\HwBridge.exe"; Parameters: "starten"

[InstallDelete]
; So hieß der Eintrag bis 0.6.1.
Type: files; Name: "{autoprograms}\HwBridge-Symbol einblenden.lnk"

[Run]
Filename: "ms-settings:taskbar"; Description: "Taskleisten-Einstellungen öffnen, um das Symbol einzublenden"; Flags: shellexec nowait postinstall skipifsilent unchecked

[UninstallDelete]
Type: files; Name: "{app}\*.alt"
Type: files; Name: "{app}\hintergrund.log"
Type: dirifempty; Name: "{app}"

[Code]
const
  TreiberAdresse = 'https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe';
  TreiberSumme = '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032';
  NeustartNoetig = 3010;
  AndererBenutzer = 3;

var
  Laden: TDownloadWizardPage;
  Ergebnisseite: TWizardPage;
  Ergebnisfeld: TNewMemo;
  TreiberGeladen, WindowsNeustart: Boolean;
  Endcode: Integer;

function GetEnvironmentStrings: Cardinal; external 'GetEnvironmentStringsW@kernel32.dll stdcall';
function TextLaenge(Text: Cardinal): Integer; external 'lstrlenW@kernel32.dll stdcall';
function TextKopieren(Ziel: String; Text: Cardinal; Platz: Integer): Cardinal; external 'lstrcpynW@kernel32.dll stdcall';
function VariableLoeschen(Name: String; Null: Cardinal): Boolean; external 'SetEnvironmentVariableW@kernel32.dll stdcall';

{ Das Setup erbt die Umgebungsvariablen des Benutzers. Über diese lädt .NET fremden Code, und der liefe
  dann mit Adminrechten. Also entfernen, bevor HwBridge.exe startet. }
procedure UmgebungSaeubern;
var
  Text: Cardinal;
  Laenge: Integer;
  Eintrag, Name: String;
begin
  Text := GetEnvironmentStrings;
  Laenge := TextLaenge(Text);
  while Laenge > 0 do begin
    SetLength(Eintrag, Laenge + 1);
    TextKopieren(Eintrag, Text, Laenge + 1);
    Name := Uppercase(Copy(Eintrag, 1, Pos('=', Eintrag) - 1));
    if (Pos('DOTNET_', Name) = 1) or (Pos('CORECLR_', Name) = 1) or (Pos('COMPLUS_', Name) = 1) or (Pos('COR_', Name) = 1) then begin
      VariableLoeschen(Name, 0);
      Log('Umgebungsvariable entfernt: ' + Name);
    end;
    Text := Text + Cardinal((Laenge + 1) * 2);
    Laenge := TextLaenge(Text);
  end;
end;

function Ausfuehren(Datei, Angaben: String): Integer;
begin
  if not Exec(Datei, Angaben, ExtractFileDir(Datei), SW_HIDE, ewWaitUntilTerminated, Result) then Result := -1;
  Log(ExtractFileName(Datei) + ' ' + Angaben + ': ' + IntToStr(Result));
end;

function TreiberFehlt: Boolean;
begin
  Result := not RegKeyExists(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO')
    and not RegKeyExists(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO');
end;

procedure InitializeWizard;
begin
  UmgebungSaeubern;
  Laden := CreateDownloadPage('Treiber PawnIO laden', 'Das Setup lädt den Treiber von der Seite des Herstellers.', nil);
  Ergebnisseite := CreateCustomPage(wpInfoAfter, 'Ergebnis', 'Was eingerichtet ist und was noch fehlt.');
  Ergebnisfeld := TNewMemo.Create(Ergebnisseite);
  Ergebnisfeld.Parent := Ergebnisseite.Surface;
  Ergebnisfeld.SetBounds(0, 0, Ergebnisseite.SurfaceWidth, Ergebnisseite.SurfaceHeight);
  Ergebnisfeld.Anchors := [akLeft, akTop, akRight, akBottom];
  Ergebnisfeld.ReadOnly := True;
  Ergebnisfeld.ScrollBars := ssVertical;
end;

{ Den Treiber legt das Setup nicht selbst bei: Er kommt vom Hersteller, geprüft gegen eine feste Prüfsumme. }
function TreiberLaden: Boolean;
begin
  Result := True;
  if TreiberGeladen or not TreiberFehlt then Exit;
  if SuppressibleMsgBox('Für die Werte von CPU und Mainboard braucht HwBridge den Treiber PawnIO. Er fehlt auf diesem PC.' + #13#10#13#10 +
    'Soll das Setup ihn jetzt vom Hersteller laden (github.com/namazso) und installieren? ' +
    'Er bleibt installiert, wenn du HwBridge später entfernst.' + #13#10#13#10 +
    'Ohne den Treiber liefert HwBridge nur einen Teil der Werte.', mbConfirmation, MB_YESNO, IDNO) <> IDYES then Exit;
  Laden.Clear;
  Laden.Add(TreiberAdresse, 'PawnIO_setup.exe', TreiberSumme);
  Laden.Show;
  try
    try
      Laden.Download;
      TreiberGeladen := True;
    except
      Log('Treiber laden: ' + GetExceptionMessage);
      Result := SuppressibleMsgBox('Der Treiber ließ sich nicht laden:' + #13#10 + GetExceptionMessage + #13#10#13#10 +
        'Ohne den Treiber weitermachen?', mbError, MB_YESNO, IDYES) = IDYES;
    end;
  finally
    Laden.Hide;
  end;
end;

function NextButtonClick(Seite: Integer): Boolean;
begin
  Result := (Seite <> wpReady) or TreiberLaden;
end;

procedure SymbolSchliessen;
var
  Versuch: Integer;
begin
  for Versuch := 1 to 25 do begin
    if FindWindowByClassName('HwBridge.Symbol') = 0 then Exit;
    if Versuch = 1 then PostMessage(FindWindowByClassName('HwBridge.Symbol'), $0010, 0, 0); { WM_CLOSE }
    Sleep(200);
  end;
end;

{ Offene KI-Programme halten Dateien der alten Fassung fest. Beendet werden sie nicht: Offene Dateien
  lassen sich umbenennen und verschwinden beim nächsten Setup. }
procedure AltesWegraeumen;
var
  Fund: TFindRec;
  Datei: String;
begin
  if not FindFirst(ExpandConstant('{app}\*'), Fund) then Exit;
  try
    repeat
      Datei := ExpandConstant('{app}\') + Fund.Name;
      if (Fund.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0) and (Fund.Name <> 'hintergrund.log') and (Pos('unins', Fund.Name) <> 1) then
        if not DeleteFile(Datei) and (ExtractFileExt(Datei) <> '.alt') then
          if not RenameFile(Datei, Datei + '.' + GetDateTimeString('yyyymmddhhnnss', #0, #0) + '.alt') then
            Log('Nicht wegzuräumen: ' + Datei);
    until not FindNext(Fund);
  finally
    FindClose(Fund);
  end;
end;

function Hat(Wert, Bit: Integer): Boolean;
begin
  Result := (Wert > 0) and (Wert and Bit <> 0);
end;

procedure Zeile(Text: String);
begin
  Ergebnisfeld.Lines.Add(Text);
  Log('Ergebnis: ' + Text);
end;

procedure Einrichten;
var
  Aufgaben, Treiber, Verbunden, Lage: Integer;
  Programm, Pfad: String;
begin
  if TreiberGeladen then begin
    WizardForm.StatusLabel.Caption := 'Der Treiber PawnIO wird installiert ...';
    Treiber := Ausfuehren(ExpandConstant('{tmp}\PawnIO_setup.exe'), '-install -silent');
    WindowsNeustart := Treiber = NeustartNoetig;
  end;
  WizardForm.StatusLabel.Caption := 'HwBridge wird gestartet ...';
  Programm := ExpandConstant('{app}\HwBridge.exe');
  Aufgaben := Ausfuehren(Programm, 'einrichten');
  if Aufgaben = AndererBenutzer then begin
    if SuppressibleMsgBox('HwBridge ist auf diesem PC schon für einen anderen Benutzer eingerichtet und arbeitet immer nur für einen.' + #13#10#13#10 +
      'Soll es ab jetzt für dich arbeiten? Beim anderen Benutzer liefert es dann keine Werte mehr.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      Aufgaben := Ausfuehren(Programm, 'einrichten uebernehmen')
    else begin
      Endcode := 1;
      Zeile('HwBridge ist aktualisiert und arbeitet weiter für den anderen Benutzer. Für dich ist nichts eingerichtet.');
      Exit;
    end;
  end;
  WizardForm.StatusLabel.Caption := 'KI-Programme werden verbunden ...';
  Verbunden := Ausfuehren(Programm, 'als-benutzer verbinden');
  WizardForm.StatusLabel.Caption := 'Warten auf die ersten Messwerte ...';
  Lage := Ausfuehren(Programm, 'als-benutzer pruefen');

  if Aufgaben <> 0 then begin
    Endcode := 1;
    Zeile('HwBridge ließ sich nicht einrichten. Der Grund steht in ' + ExpandConstant('{app}\hintergrund.log') + '.');
  end else if Lage = 0 then
    Zeile('HwBridge läuft und startet ab jetzt mit Windows.')
  else if Lage = 10 then
    Zeile('HwBridge läuft und startet ab jetzt mit Windows. Einzelne Werte sind nicht lesbar: Ein Klick auf das Symbol neben der Uhr zeigt, welche.')
  else begin
    Endcode := 1;
    Zeile('HwBridge ist eingerichtet, liefert aber noch keine Werte. Starte den PC neu. Hilft das nicht, steht der Grund in ' + ExpandConstant('{app}\hintergrund.log') + '.');
  end;
  if WindowsNeustart then
    Zeile('Der Treiber PawnIO arbeitet erst nach einem Neustart von Windows.')
  else if TreiberGeladen and (Treiber <> 0) then
    Zeile('Der Treiber PawnIO ließ sich nicht installieren (Code ' + IntToStr(Treiber) + '). Du bekommst ihn auf pawnio.eu.')
  else if TreiberFehlt then
    Zeile('Der Treiber PawnIO fehlt. Zum Nachholen starte dieses Setup noch einmal.');

  Zeile('');
  if Hat(Verbunden, 1) then Zeile('Mit Claude Code verbunden. Offene Sitzungen bitte neu starten.');
  if Hat(Verbunden, 2) then Zeile('Mit der Claude-App verbunden. Beende sie einmal ganz und öffne sie neu.');
  if Hat(Verbunden, 4) or (Verbunden < 0) then Zeile('Claude Code ließ sich nicht verbinden. Nimm dafür den Eintrag unten.');
  if Hat(Verbunden, 8) then Zeile('Die Einstellungen der Claude-App ließen sich nicht ändern. Öffne sie einmal und starte dieses Setup erneut, oder nimm den Eintrag unten.');
  if Verbunden = 0 then Zeile('Claude Code und die Claude-App sind auf diesem PC nicht installiert.');

  Pfad := Programm;
  StringChangeEx(Pfad, '\', '\\', True);
  Zeile('');
  Zeile('Eintrag für andere KI-Programme, zum Kopieren:');
  Zeile('{ "mcpServers": { "hwbridge": { "command": "' + Pfad + '", "args": ["mcp"] } } }');
  Zeile('');
  Zeile('Das Symbol neben der Uhr ist grün, solange HwBridge läuft. Windows 11 versteckt neue Symbole. Einblenden: ' +
    'Einstellungen > Personalisierung > Taskleiste > Weitere Taskleistensymbole.');
end;

procedure CurStepChanged(Schritt: TSetupStep);
begin
  if Schritt = ssInstall then begin
    SymbolSchliessen; { zuerst: Es speichert dabei noch den Verlauf und braucht dafür den Hintergrundteil }
    if Ausfuehren(ExpandConstant('{sys}\schtasks.exe'), '/end /tn HwBridge') = 0 then Sleep(2000); { bis der alte Teil seine Dateien freigibt }
    AltesWegraeumen;
  end;
  if Schritt = ssPostInstall then Einrichten;
end;

function NeedRestart: Boolean;
begin
  Result := WindowsNeustart;
end;

function GetCustomSetupExitCode: Integer;
begin
  Result := Endcode;
end;

procedure CurUninstallStepChanged(Schritt: TUninstallStep);
begin
  if Schritt <> usUninstall then Exit;
  UmgebungSaeubern;
  if Ausfuehren(ExpandConstant('{app}\HwBridge.exe'), 'abbauen') = 0 then Exit;
  { Das Programm fehlt oder startet nicht: wenigstens den Autostart entfernen. }
  Ausfuehren(ExpandConstant('{sys}\schtasks.exe'), '/end /tn HwBridge');
  Ausfuehren(ExpandConstant('{sys}\schtasks.exe'), '/delete /f /tn HwBridge');
  Ausfuehren(ExpandConstant('{sys}\schtasks.exe'), '/delete /f /tn "HwBridge Symbol"');
end;
