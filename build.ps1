param([string]$PythonZip, [string]$Destination = "$PSScriptRoot\dist")
$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $cache,$Destination | Out-Null
if (!$PythonZip) {
    $PythonZip = Join-Path $cache 'python.zip'
    if (!(Test-Path -LiteralPath $PythonZip)) {
        Invoke-WebRequest 'https://www.python.org/ftp/python/3.13.12/python-3.13.12-embed-amd64.zip' -OutFile $PythonZip
    }
}
$sha = '76F238F606250C87C6BEAC75DCCD35EE99070A13490555936ABB6CB64ECCE3D0'
if ((Get-FileHash -LiteralPath $PythonZip).Hash -ne $sha) { throw 'Unexpected Python archive.' }
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem
$runtime = Join-Path $cache 'runtime.zip'
Copy-Item -LiteralPath $PythonZip -Destination $runtime -Force
$zip = [IO.Compression.ZipFile]::Open($runtime, [IO.Compression.ZipArchiveMode]::Update)
try {
    foreach ($file in Get-ChildItem "$PSScriptRoot\engine\*.py") {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$file.FullName,$file.Name) | Out-Null
    }
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,"$PSScriptRoot\LICENSE","NOTICE.txt") | Out-Null
} finally { $zip.Dispose() }

# Vector artwork rendered at build time to a transparent Windows icon.
$art = New-Object Drawing.Bitmap 256,256
$g = [Drawing.Graphics]::FromImage($art)
$g.SmoothingMode = 'AntiAlias'
$g.TranslateTransform(128,128)
$g.RotateTransform(-26)
$fill = New-Object Drawing.Drawing2D.LinearGradientBrush ([Drawing.Point]::new(0,-120)),([Drawing.Point]::new(0,120)),([Drawing.Color]::FromArgb(124,91,248)),([Drawing.Color]::FromArgb(63,38,178))
$g.FillEllipse($fill,-123,-123,246,246)
$g.DrawEllipse([Drawing.Pen]::new([Drawing.Color]::White,16),-94,-43,188,86)
$g.FillEllipse([Drawing.Brushes]::White,-25,-25,50,50)
$g.FillEllipse([Drawing.Brushes]::Aquamarine,34,-58,34,34)
$g.Dispose()
$png = New-Object IO.MemoryStream
$art.Save($png,[Drawing.Imaging.ImageFormat]::Png)
$icon = Join-Path $cache 'Halodive.ico'
$writer = [IO.BinaryWriter]::new([IO.File]::Create($icon))
$writer.Write([byte[]](0,0,1,0,1,0,0,0,0,0,1,0,32,0))
$writer.Write([int]$png.Length)
$writer.Write([int]22)
$writer.Write($png.ToArray())
$writer.Close()
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$speech = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Speech\*\System.Speech.dll" | Select-Object -First 1).FullName
$refs = @("System.dll","System.Core.dll","System.Xml.dll","System.Xaml.dll","System.Drawing.dll","System.Windows.Forms.dll","System.Security.dll","System.IO.Compression.dll","System.IO.Compression.FileSystem.dll","System.Web.Extensions.dll","$fx\WPF\WindowsBase.dll","$fx\WPF\PresentationCore.dll","$fx\WPF\PresentationFramework.dll",$speech)
$argsList = $refs | ForEach-Object { "/reference:$_" }
$files = (Get-ChildItem "$PSScriptRoot\desktop\*.cs").FullName
& "$fx\csc.exe" /nologo /optimize+ /platform:x64 /target:winexe /codepage:65001 "/win32icon:$icon" "/resource:$runtime,engine" "/resource:$PSScriptRoot\desktop\Shell.xaml,shell" "/out:$Destination\Halodive.exe" @argsList @files
if ($LASTEXITCODE) { throw 'Build failed.' }
Get-Item "$Destination\Halodive.exe"
