param(
    [string]$App = "$PSScriptRoot\..\dist\Halodive-0.0.0-windows-x64\Halodive.exe",
    [ValidateRange(1,20)][int]$Runs = 5,
    [switch]$IncludeOpenAI,
    [switch]$Astra,
    [switch]$ModelChain,
    [switch]$WarmScroll,
    [switch]$ChangingWindow,
    [switch]$LocalSequence,
    [switch]$ScreenReasoning,
    [switch]$Interrupt,
    [switch]$Chrome,
    [switch]$Headset,
    [switch]$RealtimeSimulation,
    [switch]$TerraFast,
    [switch]$Fast
)
# Live tests use the signed-in ChatGPT plan. LocalSequence replaces the model.
$ErrorActionPreference = 'Stop'
if ($IncludeOpenAI -and [string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) {
    throw 'IncludeOpenAI requires OPENAI_API_KEY in this shell. Omit the switch for the ChatGPT and loopback runs.'
}
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$speech = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll" | Select-Object -First 1).FullName
$folder = New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot ("..\build\speech-" + [guid]::NewGuid().ToString("N")))
$exe = Join-Path $folder.FullName "SpeechLatency.exe"
& "$fx\csc.exe" /nologo /target:exe /platform:x64 /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:System.Web.Extensions.dll /codepage:65001 "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" "/r:$speech" "/out:$exe" "$PSScriptRoot\SpeechLatency.cs" "$PSScriptRoot\ChromeSpeech.cs"
if ($LASTEXITCODE) {throw "Compilation failed"}
$runtime = Join-Path $folder.FullName 'runtime'
Write-Output $runtime
$option = if ($LocalSequence) { 'sequence' } elseif ($ChangingWindow) { 'color' } elseif ($WarmScroll) { 'warm' } elseif ($ModelChain) { 'chain' } elseif ($Astra) { 'astra' } elseif ($IncludeOpenAI) { 'openai' } else { 'standard' }
if ($ScreenReasoning) { $option='reason' }
if ($Interrupt) { $option='interrupt' }
if ($Chrome) { $option='chrome' }
if ($Headset) { $option='headset' }
if ($RealtimeSimulation) { $option='simulation' }
if ($TerraFast) { $option='terra-fast' }
& $exe (Resolve-Path -LiteralPath $App).Path $runtime "$PSScriptRoot\speech-latency.py" $Runs $option $Fast.IsPresent
if ($LASTEXITCODE) { throw "Speech benchmark did not complete" }
if ($Fast -and $option -in 'astra','chain','color','reason','interrupt','chrome','headset') {
    $tiers = Get-Content -LiteralPath (Join-Path $runtime 'tiers.csv')
    if (!$tiers -or ($tiers | Where-Object { $_ -ne 'priority,priority' })) {
        throw 'Codex did not confirm Fast for every voice request'
    }
}
if ($LocalSequence -or $ScreenReasoning -or $Interrupt -or $Chrome -or $Headset) { return }
if ($ChangingWindow) { Write-Output (Join-Path $runtime 'color.csv'); return }
& "$runtime\python.exe" -IB -X utf8 "$PSScriptRoot\summarize-speech.py" $runtime
if ($LASTEXITCODE) {throw 'Could not summarize benchmark results'}
if ($ModelChain -or $WarmScroll -or $RealtimeSimulation -or $TerraFast) { Write-Output (Join-Path $folder.FullName 'speech-times.csv') }
else { Write-Output (Join-Path $folder.FullName 'speech-latency.html') }
