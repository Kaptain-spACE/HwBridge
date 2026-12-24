# Entfernt HwBridge vollstaendig. In einer PowerShell mit Adminrechten ausfuehren.
# Danach noch: claude mcp remove --scope user hwbridge
$ErrorActionPreference = 'Stop'
$ziel = Join-Path $env:ProgramFiles 'HwBridge'

foreach ($aufgabe in 'HwBridge Symbol', 'HwBridge') {
    if (Get-ScheduledTask -TaskName $aufgabe -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $aufgabe
        Unregister-ScheduledTask -TaskName $aufgabe -Confirm:$false
    }
}
# Auch ein von Hand gestartetes Symbol beenden, sonst bliebe die alte Fassung stehen.
Get-CimInstance Win32_Process -Filter "Name LIKE 'HwBridge.exe%'" | Where-Object CommandLine -match '\bsymbol\s*$' |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Start-Sleep -Seconds 2
if (Test-Path $ziel) { Remove-Item -LiteralPath $ziel -Recurse -Force }
'Entfernt.'
