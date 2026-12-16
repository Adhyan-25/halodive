$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$speech = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll" | Select-Object -First 1).FullName
& "$fx\csc.exe" /nologo /target:exe /platform:x64 /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /codepage:65001 "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/r:$speech" "/out:$PSScriptRoot\..\build\VoiceScroll.exe" "$PSScriptRoot\VoiceScroll.cs"
if($LASTEXITCODE){throw "compile failed"}

Push-Location "$PSScriptRoot\..\dist"
try {
    & "$PSScriptRoot\..\build\VoiceScroll.exe" @args
    if ($LASTEXITCODE) { throw "Speech-to-scroll test failed." }
} finally { Pop-Location }
