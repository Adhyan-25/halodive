$ErrorActionPreference = 'Stop'
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$exe = Join-Path ([IO.Path]::GetTempPath()) ("HalodiveListeningHalo-" + [Guid]::NewGuid() + ".exe")
try {
    & "$fx\csc.exe" /nologo /target:exe /platform:x64 /r:System.Xaml.dll "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/out:$exe" "$PSScriptRoot\..\desktop\ListeningHalo.cs" "$PSScriptRoot\ListeningHaloSmoke.cs"
    if ($LASTEXITCODE) { throw 'ListeningHalo smoke compile failed.' }
    & $exe
    if ($LASTEXITCODE) { throw 'ListeningHalo smoke failed.' }
} finally {
    if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
}
