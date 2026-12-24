# Baut dist\HwBridge-Setup.exe: Tests, Programm mit eigener .NET-Laufzeit, Lizenzhinweise, Setup.
# Braucht das .NET-10-SDK und Inno Setup 6 (winget install JRSoftware.InnoSetup).
$ErrorActionPreference = 'Stop'
$wurzel = Split-Path $PSScriptRoot
$projekt = Join-Path $wurzel 'src\HwBridge'
$programm = Join-Path $wurzel 'dist\programm'
$iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 fehlt.' }
$fassung = ([xml](Get-Content "$projekt\HwBridge.csproj" -Raw)).Project.PropertyGroup.Version | Where-Object { $_ }

dotnet test "$wurzel\tests\HwBridge.Tests" -c Release --nologo -v q
if ($LASTEXITCODE) { throw 'Tests fehlgeschlagen.' }

# Reste einer frueheren Fassung kaemen sonst mit ins Setup.
if (Test-Path $programm) { Remove-Item -LiteralPath $programm -Recurse -Force }
dotnet publish $projekt -c Release --self-contained true -o $programm --nologo -v q
if ($LASTEXITCODE) { throw 'Bau fehlgeschlagen.' }

# Vor dem Weitergeben: Der Pfad dieses PCs samt Benutzername darf nicht mit hinaus.
foreach ($datei in Get-ChildItem $programm -Filter 'HwBridge.*' | Where-Object Extension -ne '.pdb') {
    $inhalt = [IO.File]::ReadAllBytes($datei.FullName)
    foreach ($art in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
        if ($art.GetString($inhalt).Contains($env:USERPROFILE)) { throw "$($datei.Name) enthaelt $env:USERPROFILE" }
    }
}

# Lizenzhinweise aus den Paketen, die wirklich im Setup stecken.
$pakete = "$env:USERPROFILE\.nuget\packages"
$deps = Get-Content "$programm\HwBridge.deps.json" -Raw | ConvertFrom-Json
$hinweise = @("HwBridge $fassung enth$([char]0xE4)lt diese Bestandteile anderer Hersteller, unver$([char]0xE4)ndert. Den Quelltext gibt es unter der jeweiligen Adresse.", '')
$volltexte = @()
foreach ($eintrag in $deps.libraries.PSObject.Properties | Where-Object { $_.Value.type -in 'package', 'runtimepack' }) {
    $name, $stand = $eintrag.Name -replace '^runtimepack\.' -split '/'
    $ordner = Join-Path $pakete "$name\$stand".ToLowerInvariant()
    $m = ([xml](Get-Content (Get-ChildItem $ordner -Filter *.nuspec).FullName -Raw -Encoding UTF8)).package.metadata
    $lizenz = if ($m.license.type -eq 'expression') { $m.license.'#text' } elseif ($m.license) { 'siehe unten' } else { $m.licenseUrl }
    $quelle = if ($m.repository.url) { $m.repository.url } else { $m.projectUrl }
    $hinweise += "$name $stand", "  Lizenz: $lizenz", "  $($m.copyright)", "  $quelle", ''
    # Alle .NET-Pakete von Microsoft teilen sich den Text aus der Laufzeit.
    if ($name -like 'Microsoft.NETCore.App.Runtime*' -or $m.license.type -eq 'file') {
        $volltexte += Get-ChildItem $ordner -File | Where-Object Name -match '^(LICENSE|THIRD-PARTY)' |
            ForEach-Object { "==== $name, $($_.Name) ====", '', (Get-Content $_.FullName -Raw -Encoding UTF8), '' }
    }
}
$volltexte += Get-ChildItem "$PSScriptRoot\lizenzen" -File |
    ForEach-Object { "==== $($_.BaseName) ====", '', (Get-Content $_.FullName -Raw -Encoding UTF8), '' }
Copy-Item "$wurzel\LICENSE" "$programm\LICENSE.txt"
$hinweise + $volltexte | Out-File "$programm\LIZENZEN.txt" -Encoding utf8

& $iscc /Qp "/DFassung=$fassung" "$PSScriptRoot\HwBridge.iss"
if ($LASTEXITCODE) { throw 'Setup fehlgeschlagen.' }
$setup = Get-Item "$wurzel\dist\HwBridge-Setup.exe"
# Die Homepage nennt Fassung, Groesse und Pruefsumme genau dieses Setups.
$seite = "$wurzel\homepage\index.html"
$html = [IO.File]::ReadAllText($seite)
$html = $html -replace '(<code id="summe">)[0-9a-f]*', ('${1}' + (Get-FileHash $setup).Hash.ToLowerInvariant())
$html = $html -replace '\d+ MB, Version [\d.]+', ('{0:N0} MB, Version {1}' -f ($setup.Length / 1MB), $fassung)
[IO.File]::WriteAllText($seite, $html)
'{0}, {1:N1} MB, SHA-256 {2}' -f $setup.FullName, ($setup.Length / 1MB), (Get-FileHash $setup).Hash
