# Optional, per-user speech recognition. No microphone data is uploaded.
param([switch]$Multilingual)
$ErrorActionPreference = 'Stop'
$folder = Join-Path $env:LOCALAPPDATA 'Halodive\voice'
$staging = Join-Path $env:TEMP ("halodive-voice-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging -Force | Out-Null
function Get-HalodiveAsset($url,$name,$sha) {
    $path = Join-Path $staging $name
    Invoke-WebRequest -Uri $url -OutFile $path -UseBasicParsing
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $sha) {
        throw "Checksum mismatch for $name"
    }
}
try {
    Get-HalodiveAsset 'https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip' 'win.zip' 'ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b'
    Get-HalodiveAsset 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.en.bin' 'base.en.bin' 'a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002'
    if ($Multilingual) {
        Get-HalodiveAsset 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-base.bin' 'base.bin' '60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe'
    }
    Expand-Archive -LiteralPath "$staging\win.zip" -DestinationPath $staging
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    Copy-Item "$staging\Release\ggml*.dll","$staging\Release\whisper.dll","$staging\base.en.bin","$staging\Release\whisper-cli.exe" -Destination $folder -Force
    if ($Multilingual) { Copy-Item -LiteralPath "$staging\base.bin" -Destination $folder -Force }
    Write-Output "Whisper installed in $folder. Restart Halodive."
} finally {
    $dir = (Resolve-Path -LiteralPath $staging).Path
    if ((Split-Path $dir -Parent) -eq (Resolve-Path $env:TEMP).Path.TrimEnd('\') -and (Split-Path $dir -Leaf) -match '^halodive-voice-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
}
