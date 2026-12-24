# Entfernt HwBridge vollstaendig. In einer PowerShell mit Adminrechten ausfuehren.
# Danach noch: claude mcp remove --scope user hwbridge
$ErrorActionPreference = 'Stop'
$ziel = Join-Path $env:ProgramFiles 'HwBridge'

if (Get-ScheduledTask -TaskName 'HwBridge' -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskName 'HwBridge'
    Unregister-ScheduledTask -TaskName 'HwBridge' -Confirm:$false
    Start-Sleep -Seconds 2
}
if (Test-Path $ziel) { Remove-Item -LiteralPath $ziel -Recurse -Force }
'Entfernt.'
