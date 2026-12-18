param(
    [string]$PythonZip,
    [string]$Destination = "$PSScriptRoot\dist",
    [string]$NativeClient,
    [string]$Dependencies = "$PSScriptRoot\build\packages"
)
$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot ('build\stage-' + [guid]::NewGuid().ToString('N'))
if (!$PythonZip) {
    $PythonZip = Join-Path $PSScriptRoot 'build\python.zip'
    if (!(Test-Path -LiteralPath $PythonZip -PathType Leaf)) {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $PythonZip) | Out-Null
        Invoke-WebRequest 'https://www.python.org/ftp/python/3.13.12/python-3.13.12-embed-amd64.zip' -OutFile $PythonZip -UseBasicParsing
    }
}
if (!$NativeClient) {
    $NativeClient = if ($env:CARGO_TARGET_DIR) {
        Join-Path $env:CARGO_TARGET_DIR 'release\halodive-windows.exe'
    } else {
        Join-Path $PSScriptRoot 'clients\target\release\halodive-windows.exe'
    }
}
if (!(Test-Path -LiteralPath $NativeClient -PathType Leaf)) {
    throw 'Missing halodive-windows.exe. Build the Windows release client and pass its path with -NativeClient.'
}
if (!(Test-Path -LiteralPath (Join-Path $Dependencies 'websockets\__init__.py') -PathType Leaf)) {
    throw 'Missing Windows Python 3.13 x64 dependencies. Pass a directory containing the installed project dependencies with -Dependencies.'
}
$sha = '76F238F606250C87C6BEAC75DCCD35EE99070A13490555936ABB6CB64ECCE3D0'
if ((Get-FileHash -LiteralPath $PythonZip).Hash -ne $sha) { throw 'Unexpected Python archive.' }
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Force -Path $cache,$Destination | Out-Null
$runtime = Join-Path $cache 'runtime.zip'
Copy-Item -LiteralPath $PythonZip -Destination $runtime
$zip = [IO.Compression.ZipFile]::Open($runtime, [IO.Compression.ZipArchiveMode]::Update)
function Add-RuntimeFile([string]$File, [string]$Entry) {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $zip,$File,$Entry,[IO.Compression.CompressionLevel]::Optimal) | Out-Null
}
function Add-RuntimeTree([string]$Root, [string]$Prefix) {
    $Root = (Resolve-Path -LiteralPath $Root).Path.TrimEnd('\','/')
    foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -File) {
        $relative = $file.FullName.Substring($Root.Length + 1).Replace('\','/')
        if ($relative -match '(^|/)(__pycache__/|\.lock$)|\.py[co]$' -or
            ($Prefix -eq 'packages' -and $relative -match '^(bin|Scripts)/|/direct_url\.json$|/uv_cache\.json$')) { continue }
        Add-RuntimeFile $file.FullName "$Prefix/$relative"
    }
}
try {
    $zip.GetEntry('python313._pth').Delete()
    $writer = [IO.StreamWriter]::new($zip.CreateEntry('python313._pth').Open())
    try {
        $writer.WriteLine('python313.zip'); $writer.WriteLine('.'); $writer.WriteLine('packages')
        # pywin32's isolated-runtime support paths are also required by MCP's Windows stdio transport.
        $writer.WriteLine('packages/win32'); $writer.WriteLine('packages/win32/lib'); $writer.WriteLine('packages/pywin32_system32')
    }
    finally { $writer.Dispose() }
    foreach ($file in Get-ChildItem "$PSScriptRoot\engine\*.py") {
        Add-RuntimeFile $file.FullName $file.Name
    }
    Add-RuntimeTree "$PSScriptRoot\src\halodive" 'halodive'
    Add-RuntimeTree $Dependencies 'packages'
    Add-RuntimeFile (Resolve-Path -LiteralPath $NativeClient).Path 'halodive-windows.exe'
    Add-RuntimeFile "$PSScriptRoot\LICENSE" 'NOTICE.txt'
} finally { $zip.Dispose() }

# Check the exact embedded interpreter in isolation; do not start a provider or capture a window.
$probe = Join-Path $cache 'probe'
[IO.Compression.ZipFile]::ExtractToDirectory($runtime, $probe)
& (Join-Path $probe 'python.exe') -IB -c 'from websockets.asyncio.server import serve; from halodive.config import Config; from halodive.server import Hub; import agent, dive, realtime, warm_voice'
if ($LASTEXITCODE) { throw 'Embedded Windows runtime could not import the Halodive desktop worker and planner.' }
$preview = '{"mode":"Preview","provider":"Offline","text":"scroll down"}' |
    & (Join-Path $probe 'python.exe') -IBu (Join-Path $probe 'dive.py')
if ($LASTEXITCODE -or (($preview -join ' ') -notmatch 'Scroll down 360')) {
    throw 'Embedded Windows worker did not return the expected offline preview.'
}
Write-Host 'Verified packaged planner imports and offline worker preview.'
$answer = '{"mode":"Preview","provider":"Offline","text":"what is 6 times 7"}' |
    & (Join-Path $probe 'python.exe') -IBu (Join-Path $probe 'dive.py')
if ($LASTEXITCODE -or (($answer -join ' ') -notmatch '"text":\s*"42"')) {
    throw 'Embedded quick decision test failed.'
}

# Use the same transparent halo artwork in the shell and executable.
$halo = Join-Path $PSScriptRoot 'desktop\assets\Halodive.png'
$icon = Join-Path $PSScriptRoot 'desktop\assets\Halodive.ico'
foreach ($asset in @($halo, $icon)) {
    if (!(Test-Path -LiteralPath $asset -PathType Leaf)) { throw "Missing artwork: $asset" }
}
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$speech = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll" | Select-Object -First 1).FullName
$refs = @("System.dll","System.Core.dll","System.Xml.dll","System.Xaml.dll","System.Drawing.dll","System.Windows.Forms.dll","System.Security.dll","System.Management.dll","System.IO.Compression.dll","System.IO.Compression.FileSystem.dll","System.Web.Extensions.dll","$fx\WPF\WindowsBase.dll","$fx\WPF\PresentationCore.dll","$fx\WPF\PresentationFramework.dll","$fx\WPF\UIAutomationClient.dll","$fx\WPF\UIAutomationTypes.dll",$speech)
$meta = "$env:WINDIR\System32\WinMetadata"
$refs += @("System.Runtime.dll","System.Runtime.WindowsRuntime.dll","$meta\Windows.Foundation.winmd",
           "$meta\Windows.Media.winmd","$meta\Windows.Graphics.winmd","$meta\Windows.Storage.winmd",
           "$meta\Windows.Globalization.winmd")
$argsList = $refs | ForEach-Object { "/reference:$_" }
$files = (Get-ChildItem "$PSScriptRoot\desktop\*.cs").FullName
$argsList += "/resource:$PSScriptRoot\desktop\Halo.xaml,haloPrompt"
& "$fx\csc.exe" /nologo /optimize+ /platform:x64 /target:winexe /codepage:65001 "/win32icon:$icon" "/resource:$halo,halo" "/resource:$runtime,engine" "/resource:$PSScriptRoot\desktop\Shell.xaml,shell" "/out:$Destination\Halodive.exe" @argsList @files
if ($LASTEXITCODE) { throw 'Build failed.' }
Copy-Item -LiteralPath "$PSScriptRoot\desktop\halodive.cmd" -Destination "$Destination\halodive.cmd"
Copy-Item -LiteralPath "$PSScriptRoot\desktop\halodive-cli.ps1" -Destination "$Destination\halodive-cli.ps1"
Get-Item "$Destination\Halodive.exe"
