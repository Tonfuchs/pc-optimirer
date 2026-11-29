<#
.SYNOPSIS
    Baut PowerBär als eigenständige Windows-Anwendung (x64). Auf dem Ziel-PC ist kein .NET nötig.

.DESCRIPTION
    Ergebnis im Ausgabeordner (Standard: dist):

    dist\PowerBaer.exe            die einzelne Programmdatei
    dist\LICENSE.md, THIRD-PARTY-NOTICES.md, DOTNET-THIRD-PARTY-NOTICES.txt
    dist\PowerBaer-Einzeldatei.zip  EXE samt Lizenzdateien, zum Weitergeben
    dist\PowerBaer-Ordner.zip     Ordnervariante zum Entpacken, z. B. nach "C:\Program Files\PowerBaer"
    dist\SHA256.txt               Prüfsummen

    Der Build bricht ab, wenn eine Lizenzdatei fehlt oder eine Mono-Datei mitgeliefert würde.

.PARAMETER SkipTests
    Überspringt die Unit-Tests.

.PARAMETER Icon
    Erzeugt vorher src\PowerBaer\app.ico neu aus assets\bears\logo.svg.

.PARAMETER OutDir
    Ausgabeordner, relativ zum Projekt. Standard ist "dist". Er wird vorher geleert.
    Praktisch ist ein zweiter Ordner, solange eine ältere PowerBär-Version aus "dist" läuft.
#>
param(
    [switch]$SkipTests,
    [switch]$Icon,
    [ValidatePattern('^dist[\w.\-]*$')]
    [string]$OutDir = 'dist'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\PowerBaer\PowerBaer.csproj'
$dist = Join-Path $root $OutDir

# Vor dem Leeren prüfen: Läuft die EXE noch, bliebe sonst ein halb gelöschter Ordner zurück.
if (Test-Path $dist) {
    foreach ($file in Get-ChildItem $dist -Recurse -File -Include '*.exe', '*.dll') {
        try { [IO.File]::Open($file.FullName, 'Open', 'ReadWrite', 'None').Close() }
        catch { throw "$($file.FullName) ist in Benutzung. Beende PowerBär (Tray-Symbol, Beenden) oder baue mit -OutDir dist-neu." }
    }
}

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) ist fehlgeschlagen (Code $LASTEXITCODE)." }
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Das .NET 8 SDK fehlt: https://dotnet.microsoft.com/download/dotnet/8.0'
}

if ($Icon) {
    Write-Host '== Programmsymbol erzeugen ==' -ForegroundColor Cyan
    Invoke-Dotnet build $project -c Debug --nologo -v quiet
    $debugExe = Join-Path $root 'src\PowerBaer\bin\Debug\net8.0-windows\win-x64\PowerBaer.exe'
    $iconPath = Join-Path $root 'src\PowerBaer\app.ico'
    $process = Start-Process $debugExe -ArgumentList '--make-icon', "`"$iconPath`"" -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw 'Das Symbol ließ sich nicht erzeugen.' }
}

if (-not $SkipTests) {
    Write-Host '== Tests ==' -ForegroundColor Cyan
    Invoke-Dotnet test (Join-Path $root 'tests\PowerBaer.Tests\PowerBaer.Tests.csproj') -c Release --nologo
}

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory $dist | Out-Null

$common = @($project, '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--nologo',
    '-p:DebugType=none', '-p:DebugSymbols=false')

Write-Host '== Einzeldatei ==' -ForegroundColor Cyan
$single = Join-Path $dist 'einzeldatei'
Invoke-Dotnet publish @common -o $single '-p:PublishSingleFile=true' `
    '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true'
Move-Item (Join-Path $single 'PowerBaer.exe') $dist
Remove-Item $single -Recurse -Force

Write-Host '== Ordnervariante ==' -ForegroundColor Cyan
$folder = Join-Path $dist 'PowerBaer'
Invoke-Dotnet publish @common -o $folder '-p:PublishSingleFile=false'

# Platz für eigene Grafiken und die Anleitung dazu.
$bears = Join-Path $folder 'assets\bears'
New-Item -ItemType Directory $bears -Force | Out-Null
Copy-Item (Join-Path $root 'assets\bears\README.md') $bears
Copy-Item (Join-Path $root 'README.md') $folder

Write-Host '== Lizenzdateien ==' -ForegroundColor Cyan
# Die .NET-Hinweise kommen aus genau der Laufzeit, die gerade mitgeliefert wird.
$runtimeConfig = Get-Content (Join-Path $folder 'PowerBaer.runtimeconfig.json') -Raw | ConvertFrom-Json
$runtime = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$dotnetNotices = Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$runtime\THIRD-PARTY-NOTICES.TXT"
if (-not (Test-Path $dotnetNotices)) { throw "Die .NET-Lizenzhinweise fehlen: $dotnetNotices" }

$licenseFiles = 'LICENSE.md', 'THIRD-PARTY-NOTICES.md', 'DOTNET-THIRD-PARTY-NOTICES.txt'
foreach ($target in $dist, $folder) {
    Copy-Item (Join-Path $root 'LICENSE.md'), (Join-Path $root 'THIRD-PARTY-NOTICES.md') $target
    Copy-Item $dotnetNotices (Join-Path $target 'DOTNET-THIRD-PARTY-NOTICES.txt')
}

$folderZip = Join-Path $dist 'PowerBaer-Ordner.zip'
Compress-Archive -Path $folder -DestinationPath $folderZip
$singleZip = Join-Path $dist 'PowerBaer-Einzeldatei.zip'
Compress-Archive -Path (@('PowerBaer.exe') + $licenseFiles | ForEach-Object { Join-Path $dist $_ }) -DestinationPath $singleZip

Write-Host '== Prüfung ==' -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($check in @(@{ Zip = $singleZip; Prefix = ''; Exe = 'PowerBaer.exe' },
                     @{ Zip = $folderZip; Prefix = 'PowerBaer/'; Exe = 'PowerBaer.exe' })) {
    $archive = [IO.Compression.ZipFile]::OpenRead($check.Zip)
    try { $entries = $archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') } }
    finally { $archive.Dispose() }
    foreach ($name in @($check.Exe) + $licenseFiles) {
        if ($entries -notcontains ($check.Prefix + $name)) { throw "$name fehlt in $($check.Zip)." }
    }
    if ($entries -match 'Mono\.?Posix') { throw "Mono-Datei in $($check.Zip)." }
}
foreach ($name in @('PowerBaer.exe') + $licenseFiles) {
    if (-not (Test-Path (Join-Path $dist $name))) { throw "$name fehlt in dist." }
}
$mono = Get-ChildItem $folder -Recurse -File | Where-Object Name -match 'Mono\.?Posix'
if ($mono) { throw "Mono-Dateien in der Ordnervariante: $($mono.Name -join ', ')" }

# Das Inhaltsverzeichnis einer Einzeldatei steht unkomprimiert darin.
$bundle = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes((Join-Path $dist 'PowerBaer.exe')))
if (-not $bundle.Contains('LibreHardwareMonitorLib.dll')) { throw 'Das Inhaltsverzeichnis der Einzeldatei ließ sich nicht prüfen.' }
foreach ($file in 'Mono.Posix.NETStandard.dll', 'MonoPosixHelper.dll') {
    if ($bundle.Contains($file)) {
        # deps.json darf den Namen erwähnen, als gebündelte Datei darf er nicht auftauchen.
        throw "$file taucht in der Einzeldatei auf."
    }
}
Write-Host 'Lizenzdateien vollständig, keine Mono-Dateien enthalten.'

Get-ChildItem $dist -File | Where-Object Extension -In '.exe', '.zip' |
    ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } |
    Set-Content (Join-Path $dist 'SHA256.txt')

Write-Host '== Fertig ==' -ForegroundColor Green
Get-ChildItem $dist -File | ForEach-Object { '{0,-26} {1,8:N1} MB' -f $_.Name, ($_.Length / 1MB) }
