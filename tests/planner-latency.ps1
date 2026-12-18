param([string]$Runtime)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms
$form = [Windows.Forms.Form]::new()
$form.ShowInTaskbar = $false
$form.StartPosition = 'Manual'
$form.Location = [Drawing.Point]::new(-23000,-23000)
$form.Text = 'Disposable voice control test'
$form.Show()
try {
    $request = @{mode="Background";provider="Ollama";text="What number is shown?";model="offline-fixture";hwnd=$form.Handle.ToInt64();pid=$PID;started=(Get-Process -Id $PID).StartTime.ToFileTimeUtc();app="Fixture"} | ConvertTo-Json -Compress
    foreach ($warm in @($false,$true)) {
        $p=[Diagnostics.Process]::new()
        $p.StartInfo=[Diagnostics.ProcessStartInfo]::new((Join-Path $Runtime "python.exe"), "-IBu dive.py")
        $p.StartInfo.WorkingDirectory=$Runtime
        $p.StartInfo.UseShellExecute=$false
        $p.StartInfo.CreateNoWindow=$true
        $p.StartInfo.RedirectStandardInput=$true
        $p.StartInfo.RedirectStandardOutput=$true
        try {
            $clock=[Diagnostics.Stopwatch]::StartNew()
            if(!$p.Start()){throw "Worker did not start"}
            if ($warm) {
                $p.StandardInput.BaseStream.WriteByte(10)
                $p.StandardInput.BaseStream.Flush()
                Start-Sleep -Milliseconds 1900
                $clock.Restart()
            }
            $p.StandardInput.WriteLine($request)
            $line=$p.StandardOutput.ReadLineAsync()
            if(!$line.Wait(10000)){throw "Permission prompt timed out"}
            $ms=$clock.ElapsedMilliseconds
            if (($line.Result|ConvertFrom-Json).kind -ne "agent") { throw "Expected consent request" }
            $p.StandardInput.WriteLine('{"ok":false}')
            if (!$p.WaitForExit(5000) -or !$p.ExitCode) {throw "Expected refusal to stop task"}
            "Planner warm=$warm. Consent requested in $ms ms. Refusal respected."
        } finally {
            if (!$p.HasExited) { $p.Kill() }
            $p.Dispose()
        }
    }
} finally { $form.Dispose() }
