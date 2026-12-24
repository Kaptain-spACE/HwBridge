# Entfernt die Hardware-Bruecke vollstaendig. In einer PowerShell mit Adminrechten ausfuehren.
# Danach noch: claude mcp remove --scope user hardware
$ErrorActionPreference = 'Stop'
$ziel = Join-Path $env:ProgramFiles 'HardwareBruecke'

if (Get-ScheduledTask -TaskName 'HardwareBruecke' -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName 'HardwareBruecke'
    Unregister-ScheduledTask -TaskName 'HardwareBruecke' -Confirm:$false
    Start-Sleep -Seconds 2
}
if (Test-Path $ziel) { Remove-Item -LiteralPath $ziel -Recurse -Force }
'Entfernt.'
