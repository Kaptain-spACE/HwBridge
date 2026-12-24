# Richtet die Hardware-Bruecke ein oder aktualisiert sie. Braucht Adminrechte.
# Vorher bauen: dotnet publish src\HardwareBruecke -c Release -o dist
param(
    [Parameter(Mandatory)] [string] $Benutzer   # Form: RECHNER\Name
)
$ErrorActionPreference = 'Stop'
# Nicht als Vorgabe im param-Block: Dort ist $PSScriptRoot in Windows PowerShell 5.1 leer.
$Bericht = Join-Path $PSScriptRoot 'dist\einrichten.log'
$ziel = Join-Path $env:ProgramFiles 'HardwareBruecke'
$name = 'HardwareBruecke'

try {
    $quelle = Join-Path $PSScriptRoot 'dist'
    if (-not (Test-Path "$quelle\HardwareBruecke.exe")) { throw "Nicht gebaut: $quelle" }

    if (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $name
        Start-Sleep -Seconds 2
    }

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

    # Mit Adminrechten beim Anmelden, ohne Zeitgrenze, auch im Akkubetrieb.
    $aktion = New-ScheduledTaskAction -Execute "$ziel\HardwareBruecke.exe" -Argument 'hintergrund' -WorkingDirectory $ziel
    $ausloeser = New-ScheduledTaskTrigger -AtLogOn -User $Benutzer
    $konto = New-ScheduledTaskPrincipal -UserId $Benutzer -LogonType Interactive -RunLevel Highest
    $regeln = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
        -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1)
    Register-ScheduledTask -TaskName $name -Action $aktion -Trigger $ausloeser -Principal $konto -Settings $regeln `
        -Description 'Liest Hardware-Sensoren fuer die MCP-Schnittstelle Hardware-Bruecke (nur lesend).' -Force | Out-Null
    Start-ScheduledTask -TaskName $name
    'OK' | Out-File $Bericht -Encoding utf8
}
catch {
    ($_ | Out-String) + $_.ScriptStackTrace | Out-File $Bericht -Encoding utf8
    exit 1
}
