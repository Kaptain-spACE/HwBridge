# Richtet HwBridge ein oder aktualisiert es. Braucht Adminrechte.
# Vorher bauen: dotnet publish src\HwBridge -c Release -o dist
param(
    [Parameter(Mandatory)] [string] $Benutzer   # Form: RECHNER\Name
)
$ErrorActionPreference = 'Stop'
# Nicht als Vorgabe im param-Block: Dort ist $PSScriptRoot in Windows PowerShell 5.1 leer.
$Bericht = Join-Path $PSScriptRoot 'dist\einrichten.log'
$ziel = Join-Path $env:ProgramFiles 'HwBridge'
$name = 'HwBridge'
$symbol = 'HwBridge Symbol'

try {
    $quelle = Join-Path $PSScriptRoot 'dist'
    if (-not (Test-Path "$quelle\HwBridge.exe")) { throw "Nicht gebaut: $quelle" }

    foreach ($aufgabe in $symbol, $name) {
        if (Get-ScheduledTask -TaskName $aufgabe -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $aufgabe }
    }
    # Auch ein von Hand gestartetes Symbol beenden, sonst bliebe die alte Fassung stehen.
    Get-CimInstance Win32_Process -Filter "Name LIKE 'HwBridge.exe%'" | Where-Object CommandLine -match '\bsymbol\s*$' |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Seconds 2

    # Laufende MCP-Teile anderer Sitzungen halten Dateien offen. Sie werden nicht beendet:
    # Offene Dateien lassen sich umbenennen und verschwinden beim naechsten Lauf.
    New-Item -ItemType Directory -Force $ziel | Out-Null
    foreach ($datei in Get-ChildItem $ziel -Recurse -File) {
        if ($datei.Name -eq 'hintergrund.log') { continue }
        try { Remove-Item -LiteralPath $datei.FullName -Force }
        catch {
            if ($datei.Name -notlike '*.alt') {
                Rename-Item -LiteralPath $datei.FullName -NewName "$($datei.Name).$([DateTime]::Now.Ticks).alt"
            }
        }
    }
    Get-ChildItem $quelle -Exclude '*.log' | Copy-Item -Destination $ziel -Recurse -Force

    # Als Systemkonto, nicht als Benutzer mit Adminrechten: Dessen Umgebungsvariablen kann jedes
    # Programm aendern und darueber Code in .NET-Programme laden. Lesen darf nur der angegebene Benutzer.
    $sid = (New-Object Security.Principal.NTAccount $Benutzer).Translate([Security.Principal.SecurityIdentifier]).Value
    $aktion = New-ScheduledTaskAction -Execute "$ziel\HwBridge.exe" -Argument "hintergrund $sid" -WorkingDirectory $ziel
    $ausloeser = New-ScheduledTaskTrigger -AtLogOn -User $Benutzer
    $konto = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
    $regeln = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
        -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    Register-ScheduledTask -TaskName $name -Action $aktion -Trigger $ausloeser -Principal $konto -Settings $regeln `
        -Description 'Liest Hardware-Sensoren fuer die MCP-Schnittstelle HwBridge (nur lesend).' -Force | Out-Null
    Start-ScheduledTask -TaskName $name

    # Das Symbol neben der Uhr: als normaler Benutzer, ohne Adminrechte.
    $aktion = New-ScheduledTaskAction -Execute "$ziel\HwBridge.exe" -Argument 'symbol' -WorkingDirectory $ziel
    $konto = New-ScheduledTaskPrincipal -UserId $Benutzer -LogonType Interactive -RunLevel Limited
    Register-ScheduledTask -TaskName $symbol -Action $aktion -Trigger $ausloeser -Principal $konto -Settings $regeln `
        -Description 'Zeigt neben der Uhr, ob HwBridge laeuft.' -Force | Out-Null
    Start-ScheduledTask -TaskName $symbol
    'OK' | Out-File $Bericht -Encoding utf8
}
catch {
    ($_ | Out-String) + $_.ScriptStackTrace | Out-File $Bericht -Encoding utf8
    exit 1
}
