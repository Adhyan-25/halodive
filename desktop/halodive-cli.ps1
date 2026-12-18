param([Parameter(ValueFromRemainingArguments = $true)][string[]]$CliArgs)
$ErrorActionPreference = 'Stop'

$appPath = Join-Path $PSScriptRoot 'Halodive.exe'
if (!(Test-Path -LiteralPath $appPath -PathType Leaf)) {
    [Console]::Error.WriteLine('Halodive.exe must be beside halodive.cmd.')
    exit 2
}

$data = Join-Path $env:LOCALAPPDATA 'Halodive'
[IO.Directory]::CreateDirectory($data) | Out-Null
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $appPath).Path)
$resource = $assembly.GetManifestResourceStream('engine')
if ($null -eq $resource) {
    [Console]::Error.WriteLine('This Halodive.exe does not contain the Python runtime.')
    exit 2
}

$stage = $null
try {
    $stage = Join-Path $data ('stage-' + [guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $archivePath = Join-Path $stage 'runtime.zip'
    $archive = [IO.File]::Create($archivePath)
    try { $resource.CopyTo($archive) } finally { $archive.Dispose() }
    $resource.Dispose()

    $sha = [Security.Cryptography.SHA256]::Create()
    try { $digest = $sha.ComputeHash([IO.File]::ReadAllBytes($archivePath)) } finally { $sha.Dispose() }
    $id = ([BitConverter]::ToString($digest).Replace('-', '').Substring(0, 20))
    $runtime = Join-Path $data ('runtime-' + $id)
    if (!(Test-Path -LiteralPath $runtime -PathType Container)) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($archivePath, $stage)
        [IO.File]::Delete($archivePath)
        try { [IO.Directory]::Move($stage, $runtime); $stage = $null }
        catch {
            # Another Halodive process may have unpacked the same embedded runtime first.
            if (!(Test-Path -LiteralPath $runtime -PathType Container)) { throw }
        }
    }
    # Older embedded builds shipped pywin32 but omitted its isolated-path entries.
    # Add only existing package directories with an atomic file replacement, without starting the UI.
    $pthPath = Join-Path $runtime 'python313._pth'
    $pthLines = [Collections.Generic.List[string]]::new()
    $pthLines.AddRange([IO.File]::ReadAllLines($pthPath))
    $changed = $false
    foreach ($relative in @('packages/win32', 'packages/win32/lib', 'packages/pywin32_system32')) {
        if ((Test-Path -LiteralPath (Join-Path $runtime $relative) -PathType Container) -and
            -not ($pthLines -contains $relative)) {
            $pthLines.Add($relative)
            $changed = $true
        }
    }
    if ($changed) {
        $pthTemp = Join-Path $runtime ('python313._pth.' + [guid]::NewGuid().ToString('N'))
        $pthBackup = $pthTemp + '.bak'
        [IO.File]::WriteAllLines($pthTemp, $pthLines.ToArray(), [Text.Encoding]::ASCII)
        [IO.File]::Replace($pthTemp, $pthPath, $pthBackup)
        [IO.File]::Delete($pthBackup)
    }
    foreach ($relative in @('python.exe', 'python313._pth', 'halodive/__init__.py', 'packages/websockets/__init__.py')) {
        if (!(Test-Path -LiteralPath (Join-Path $runtime $relative) -PathType Leaf)) {
            throw "The packaged CLI runtime is incomplete: missing $relative"
        }
    }

    $python = Join-Path $runtime 'python.exe'
    $allArgs = @('-IB', '-m', 'halodive') + @($CliArgs)
    $quote = { param([string]$value)
        if ($value.Length -gt 0 -and $value -notmatch '[\s"]') { return $value }
        $builder = [Text.StringBuilder]::new()
        [void]$builder.Append('"')
        $slashes = 0
        foreach ($character in $value.ToCharArray()) {
            if ($character -eq '\') { $slashes++; continue }
            if ($character -eq '"') {
                [void]$builder.Append(('\' * (2 * $slashes + 1)))
                [void]$builder.Append('"')
            } else {
                if ($slashes) { [void]$builder.Append(('\' * $slashes)) }
                [void]$builder.Append($character)
            }
            $slashes = 0
        }
        if ($slashes) { [void]$builder.Append(('\' * (2 * $slashes))) }
        [void]$builder.Append('"')
        return $builder.ToString()
    }
    $arguments = ($allArgs | ForEach-Object { & $quote ([string]$_) }) -join ' '
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $python
    $start.Arguments = $arguments
    $start.WorkingDirectory = (Get-Location).Path
    $start.UseShellExecute = $false
    $process = [Diagnostics.Process]::Start($start)
    $process.WaitForExit()
    exit $process.ExitCode
} catch {
    [Console]::Error.WriteLine("Halodive CLI could not start: $($_.Exception.Message)")
    exit 2
} finally {
    if ($null -ne $resource) { $resource.Dispose() }
    if ($null -ne $stage -and (Test-Path -LiteralPath $stage -PathType Container)) {
        [IO.Directory]::Delete($stage, $true)
    }
}
