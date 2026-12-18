# Retain notices from the exact wheels and Rust crates in the package.
param([Parameter(Mandatory)][string]$Dependencies, [Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$notices = Join-Path $Destination 'ThirdParty'
New-Item -ItemType Directory -Path $notices -Force | Out-Null
function Copy-HalodiveNotices([string]$Root, [string]$Name) {
    $files = Get-ChildItem -LiteralPath $Root -Recurse -File | Where-Object { $_.Name -match '^(LICEN[SC]E|COPYING|NOTICE|AUTHORS|UNLICENSE)' }
    if (!$files) { throw "No license file found for $Name." }
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($Root.Length).TrimStart('\','/')
        $dest = Join-Path (Join-Path $notices $Name) $relative
        New-Item -ItemType Directory -Path (Split-Path $dest -Parent) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $dest
    }
}
foreach ($wheel in Get-ChildItem -LiteralPath $Dependencies -Directory -Filter '*.dist-info') {
    Copy-HalodiveNotices $wheel.FullName ($wheel.Name -replace '\.dist-info$','')
}
$crates = & cargo tree --manifest-path "$PSScriptRoot\clients\Cargo.toml" --locked -p halodive-windows --prefix none -e normal --no-dedupe -f '{p}|{l}'
if ($LASTEXITCODE -or !$crates) { throw "Cannot read Rust package list." }
$cargo = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $env:USERPROFILE '.cargo' }
$index = foreach ($line in ($crates | Sort-Object -Unique)) {
    if ($line -match '^halodive-') { continue }
    if ($line -notmatch '^([\w-]+) v([^ |]+).*?\|(.+)$') { throw "Unknown package format." }
    $name = "$($Matches[1])-$($Matches[2])"
    $path = Get-Item -Path "$cargo\registry\src\*\$name" -ErrorAction Stop | Select-Object -First 1
    Copy-HalodiveNotices $path.FullName $name
    $line
}
$index | Set-Content -LiteralPath (Join-Path $notices 'Rust.txt') -Encoding UTF8
Add-Type -AssemblyName System.IO.Compression.FileSystem
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path (Join-Path $Destination 'Halodive.exe')).Path))
$stream = $assembly.GetManifestResourceStream('engine')
$zip = [IO.Compression.ZipArchive]::new($stream)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('LICENSE.txt'), (Join-Path $notices 'Python.txt'), $true)
} finally { $zip.Dispose(); $stream.Dispose() }
