[CmdletBinding()]
param([switch]$Baseline)
$ErrorActionPreference = 'Stop'
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$exe = Join-Path ([IO.Path]::GetTempPath()) ("HalodiveRealtimePreview-" + [Guid]::NewGuid() + ".exe")
try {
    $files = @("$PSScriptRoot\RealtimePreviewCheck.cs")
    $options = @()
    if ($Baseline) { $options += '/define:BASELINE' }
    else { $files += "$PSScriptRoot\..\desktop\RealtimePreview.cs" }
    & "$fx\csc.exe" /nologo /target:exe /platform:x64 /r:System.Xaml.dll "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/out:$exe" @options @files
    if ($LASTEXITCODE) { throw 'Realtime preview check compile failed.' }
    & $exe
    if ($LASTEXITCODE) { throw ('Realtime preview check failed: ' + $LASTEXITCODE) }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
