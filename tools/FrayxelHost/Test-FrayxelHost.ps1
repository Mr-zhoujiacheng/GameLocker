$ErrorActionPreference = 'Stop'

$hostExe = Resolve-Path "$PSScriptRoot\..\..\Resources\Frayxel\FrayxelHost.exe"
$scratch = Join-Path $env:TEMP ("frayxel-smoke-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $scratch | Out-Null

# Spawn a lightweight animated WinForms window in a child PowerShell process so WGC receives changing frames
$windowScript = @'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$form = New-Object System.Windows.Forms.Form
$form.Text = "FrayxelSmokeTarget"
$form.ClientSize = New-Object System.Drawing.Size(640, 360)
$form.StartPosition = "Manual"
$form.Location = New-Object System.Drawing.Point(80, 80)
$form.BackColor = [System.Drawing.Color]::FromArgb(20, 24, 34)
$form.GetType().GetProperty("DoubleBuffered", [System.Reflection.BindingFlags]"NonPublic,Instance").SetValue($form, $true, $null)
$script:x = 0
$form.Add_Paint({
    param($s, $e)
    $g = $e.Graphics
    $b1 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(64, 196, 255))
    $b2 = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 180, 64))
    $g.FillRectangle($b1, ($script:x % 580), 40, 60, 280)
    $g.FillEllipse($b2, (540 - ($script:x % 540)), 120, 80, 80)
    $b1.Dispose(); $b2.Dispose()
})
$timer = New-Object System.Windows.Forms.Timer
$timer.Interval = 33
$timer.Add_Tick({
    $script:x += 12
    $form.Invalidate()
})
$form.Add_Shown({
    [System.IO.File]::WriteAllText($env:SMOKE_HWND_FILE, $form.Handle.ToInt64().ToString())
    $timer.Start()
})
[System.Windows.Forms.Application]::Run($form)
'@

$hwndFile = Join-Path $scratch "hwnd.txt"
$winScriptPath = Join-Path $scratch "target.ps1"
Set-Content -Path $winScriptPath -Value $windowScript -Encoding UTF8

$env:SMOKE_HWND_FILE = $hwndFile
$winProc = Start-Process -FilePath "powershell.exe" -ArgumentList "-NoProfile","-ExecutionPolicy","Bypass","-STA","-File",$winScriptPath -PassThru

try {
    $deadline = (Get-Date).AddSeconds(8)
    while (-not (Test-Path $hwndFile) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (-not (Test-Path $hwndFile)) { throw "Smoke target window failed to report HWND." }
    $hwnd = (Get-Content $hwndFile).Trim()
    Write-Host "Target HWND: $hwnd"

    foreach ($case in @(
        @{ Name = "fixed-3x-hdr"; Args = @("--hwnd", $hwnd, "--quality", "balanced", "--mode", "fixed", "--multiplier", "3", "--hdr", "1", "--require-foreground", "0") },
        @{ Name = "adaptive-90-sdr"; Args = @("--hwnd", $hwnd, "--quality", "performance", "--mode", "adaptive", "--target-fps", "90", "--hdr", "0", "--require-foreground", "0") }
    )) {
        $statusPath = Join-Path $scratch "$($case.Name).status.json"
        $logPath = Join-Path $scratch "$($case.Name).log"
        $stopName = "Local\GameLocker_FrayxelSmoke_" + [guid]::NewGuid().ToString("N")
        $stopEvt = New-Object System.Threading.EventWaitHandle($false, [System.Threading.EventResetMode]::ManualReset, $stopName)

        $allArgs = $case.Args + @("--status", $statusPath, "--log", $logPath, "--stop-event", $stopName)
        $proc = Start-Process -FilePath $hostExe -ArgumentList $allArgs -PassThru
        try {
            $ok = $false
            $lastJson = $null
            $endAt = (Get-Date).AddSeconds(6)
            while ((Get-Date) -lt $endAt) {
                if ($proc.HasExited) { break }
                if (Test-Path $statusPath) {
                    try {
                        $raw = Get-Content $statusPath -Raw
                        $st = $raw | ConvertFrom-Json
                        $lastJson = $st
                        if ($st.state -eq "scaling" -and $st.active -eq $true -and $st.outputFps -gt 10) {
                            $ok = $true
                            break
                        }
                    } catch {}
                }
                Start-Sleep -Milliseconds 150
            }

            Start-Sleep -Milliseconds 600
            if (Test-Path $statusPath) {
                try { $lastJson = (Get-Content $statusPath -Raw) | ConvertFrom-Json } catch {}
            }

            [void]$stopEvt.Set()
            $exited = $proc.WaitForExit(3000)
            if (-not $exited) {
                $proc.Kill()
                throw "Case $($case.Name): FrayxelHost did not exit cleanly on stop event."
            }

            Write-Host "=== CASE $($case.Name) ==="
            Write-Host "ExitCode=$($proc.ExitCode) State=$($lastJson.state) SDK=$($lastJson.sdkVersion) HDR=$($lastJson.hdrActive) Size=$($lastJson.width)x$($lastJson.height) SrcFPS=$($lastJson.sourceFps) OutFPS=$($lastJson.outputFps) FlowMs=$($lastJson.flowMs) FusionMs=$($lastJson.fusionMs) Err=$($lastJson.error)"
            if (Test-Path $logPath) { Get-Content $logPath | ForEach-Object { Write-Host "  LOG: $_" } }

            if (-not $ok -or $proc.ExitCode -ne 0) {
                throw "Case $($case.Name) failed verification."
            }
        } finally {
            $stopEvt.Dispose()
            if (-not $proc.HasExited) { $proc.Kill() }
        }
    }

    Write-Host "ALL FRAYXEL HOST SMOKE TESTS PASSED!"
} finally {
    if ($winProc -and -not $winProc.HasExited) { $winProc.Kill() }
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $scratch
}
