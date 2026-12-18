# Build into a fresh folder. No system-wide Python packages or running app are changed.
param(
    [string]$PythonPath = "python",
    [string]$PythonZip,
    [string]$Destination,
    [switch]$UseUv
)
$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
$oldFlags = $env:RUSTFLAGS
try {
    $version = & $PythonPath -c "import sys, struct; print(sys.version_info[:2]==(3,13) and struct.calcsize('P')==8)"
    if ($LASTEXITCODE -or $version -ne "True") { throw "Use 64-bit Python 3.13 with -PythonPath." }
    $id = [guid]::NewGuid().ToString("N").Substring(0, 10)
    $packages = Join-Path $PSScriptRoot "build\packages-$id"
    if (!$Destination) { $Destination = Join-Path $PSScriptRoot "dist\windows-$id" }
    if (Test-Path -LiteralPath $Destination) { throw "Choose a new, empty destination path." }
    $deps = & $PythonPath -c "import tomllib; print(*tomllib.load(open('pyproject.toml','rb'))['project']['dependencies'],sep=chr(10))"
    if ($LASTEXITCODE -or !$deps) { throw "Cannot read package requirements." }
    if ($UseUv) {
        & uv pip install --python $PythonPath --only-binary=:all: --target $packages @deps
    } else {
        & $PythonPath -m pip install --disable-pip-version-check --no-compile --only-binary=:all: --target $packages @deps
    }
    if ($LASTEXITCODE) { throw "Dependency installation failed." }

    # Remap home directories, including profiles containing spaces.
    $separator = [char]31
    $oldEncoded = $env:CARGO_ENCODED_RUSTFLAGS
    try {
        $flags = if ($oldEncoded) { $oldEncoded } elseif ($oldFlags) { ($oldFlags -split '\s+') -join $separator } else { "" }
        $remap = "--remap-path-prefix=$env:USERPROFILE=/build"
        if (!$flags.Contains($remap)) { $flags = ($flags + $separator + $remap).Trim($separator) }
        $env:CARGO_ENCODED_RUSTFLAGS = $flags
        & cargo build --manifest-path clients/Cargo.toml --locked --release -p halodive-windows --bin halodive-windows
        if ($LASTEXITCODE) { throw "Native build failed." }
    } finally {
        $env:CARGO_ENCODED_RUSTFLAGS = $oldEncoded
    }

    & "$PSScriptRoot\build.ps1" -Dependencies $packages -Destination $Destination -PythonZip $PythonZip
    $app = Join-Path $Destination "Halodive.exe"
    $check = Start-Process -FilePath $app -ArgumentList "--verify-package" -WindowStyle Hidden -PassThru -Wait
    if ($check.ExitCode) { throw "Package verification failed." }
    foreach ($file in @("README.md","COMMANDS.md","CLI.md","install-voice.ps1","LICENSE")) {
        Copy-Item -LiteralPath $file -Destination $Destination
    }
    $report = New-Item -ItemType Directory -Path (Join-Path $Destination "docs\benchmarks") -Force
    Copy-Item -LiteralPath "docs\windows-comparison.md" -Destination (Join-Path $Destination "docs")
    Copy-Item -LiteralPath "docs\benchmarks\action-latency.csv","docs\benchmarks\api-latency.csv","docs\benchmarks\realtime-simulation.csv","docs\benchmarks\terra-fast.csv","docs\benchmarks\screen-questions.csv" -Destination $report.FullName
    $media = New-Item -ItemType Directory -Path (Join-Path $Destination "docs\media") -Force
    Copy-Item -LiteralPath "docs\media\halodive-api.gif" -Destination $media.FullName
    foreach ($example in @("tests\api_latency.py","tests\action_latency.py","tests\local_title_latency.py",
                           "tests\VoiceScroll.cs","tests\PointerLookup.cs","tests\RealtimeAudioCheck.cs",
                           "tests\HaloPromptCheck.cs","desktop\RealtimeAudio.cs","engine\planner.py",
                           "engine\dive.py","engine\windows.py","engine\grammar.py","engine\decider.py",
                           "engine\launcher.py","engine\addresses.py","engine\packets.py")) {
        $folder = New-Item -ItemType Directory -Path (Join-Path $Destination (Split-Path $example)) -Force
        Copy-Item -LiteralPath $example -Destination $folder.FullName
    }
    $art = Join-Path $Destination "desktop\assets"
    New-Item -ItemType Directory -Force -Path $art | Out-Null
    Copy-Item -LiteralPath "desktop\assets\Halodive.png" -Destination $art
    & "$PSScriptRoot\notices.ps1" -Dependencies $packages -Destination $Destination
    Write-Host "Verified Halodive in $Destination"
} finally {
    Pop-Location
}
