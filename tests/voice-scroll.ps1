param([string]$AppDir = "$PSScriptRoot\..\dist", [switch]$Bench, [switch]$Chrome, [switch]$Combined, [switch]$Halo, [switch]$Calculator, [switch]$LiveFixture)
$tests = @()
if ($Calculator) { $tests += "--live-fixture"; $tests += "--calculator" }
if ($LiveFixture) { $tests += "--live-fixture" }
if ($Bench) { $tests += "--bench" }
if ($Chrome) { $tests += "--chrome" }
if ($Halo) { $tests += "--halo" }
if ($Combined) { $tests += "--combined" }
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$speech = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll" | Select-Object -First 1).FullName
& "$fx\csc.exe" /nologo /target:exe /platform:x64 /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /codepage:65001 "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/r:$fx\WPF\UIAutomationClient.dll" "/r:$fx\WPF\UIAutomationTypes.dll" "/r:$speech" "/out:$PSScriptRoot\..\build\VoiceScroll.exe" "$PSScriptRoot\VoiceScroll.cs" "$PSScriptRoot\LiveFixture.cs"
if($LASTEXITCODE){throw "compile failed"}

Push-Location $AppDir
try {
    & "$PSScriptRoot\..\build\VoiceScroll.exe" @tests @args
    if ($LASTEXITCODE) { throw "Speech-to-scroll test failed." }
} finally { Pop-Location }
