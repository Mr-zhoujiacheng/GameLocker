param([Parameter(Mandatory)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
Add-Type -TypeDefinition @'
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Reflection;
public static class OverlayProbe {
    [DllImport("user32.dll")] static extern bool PeekMessageW(IntPtr msg, IntPtr hwnd, uint lo, uint hi, uint remove);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(IntPtr msg);
    [DllImport("kernel32.dll")] static extern void Sleep(uint ms);
    public static bool Check(object window, object snap, IntPtr hwnd, object gate, bool? show = null) {
        var update = window.GetType().GetMethod("Update");
        var started = new ManualResetEventSlim();
        var visibility = window.GetType().GetMethod("SetForeground");
        var work = Task.Run(() => {
            started.Set();
            if (show.HasValue) visibility.Invoke(window, new object[]{false, show.Value});
            if (snap != null) {
                for(int i = 0; i < 10; i++) update.Invoke(window, new[]{Activator.CreateInstance(snap.GetType())});
                update.Invoke(window, new[]{snap});
            }
        });
        if (!started.Wait(3000)) throw new TimeoutException();
        // Model a busy UI thread without processing synchronous window messages.
        for (var n=0;n<100 && !work.IsCompleted;n++) Sleep(5);
        bool free=Monitor.TryEnter(gate);
        if (free) Monitor.Exit(gate);
        bool returned=work.IsCompleted;
        Console.WriteLine($"Worker returned before pump={returned}, UI can acquire render lock={free}");
        int messages = 0;
        var msg=Marshal.AllocHGlobal(64);
        try {
            for(int n=0; n<300; n++){
                if (PeekMessageW(msg,hwnd,0x8002,0x8002,1)) {
                    messages++;
                    DispatchMessageW(msg);
                }
                else if (work.IsCompleted) break;
                Sleep(2);
            }
            if(!work.IsCompleted) throw new TimeoutException("worker stuck after pump");
            work.GetAwaiter().GetResult();
        } finally { Marshal.FreeHGlobal(msg); }
        return returned && free && messages == 1;
    }
}
'@
$type = $asm.GetType('GameLocker.Services.MonitorOverlayWindow')
Write-Output $asm.GetName().Version.ToString()
$options = @([GameLocker.Models.MonitorPosition]::TopCenter, 1.0, [GameLocker.Models.MonitorMetric]::Fps,
    [GameLocker.Models.MonitorColorTheme]::Default, $false, [GameLocker.Models.MonitorLayout]::Vertical)
$overlay = $type.GetConstructors()[0].Invoke($options + @($null,$null,$null))
$flags = [Reflection.BindingFlags]'NonPublic,Instance'
try {
    if (!$overlay.Create()) { throw 'Create failed' }
    $handle = $type.GetField('_hwnd',$flags).GetValue($overlay)
    $gate = $type.GetField('_renderGate',$flags).GetValue($overlay)
    $overlay.SetForeground($false,$true)
    $h = $type.GetField('_height',$flags)
    $before = $h.GetValue($overlay)
    $sample = [GameLocker.Services.MonitorSnapshot]::new()
    $sample.Fps = 65.56
    $sample.GetType().GetField('UseSubmissionFps',$flags).SetValue($sample,$true)
    $safe = [OverlayProbe]::Check($overlay, $sample, $handle, $gate)
    $after = $h.GetValue($overlay)
    "Height $before -> $after"
    if ($after -le $before) { throw 'Fallback FPS layout did not grow' }
    if (!$safe) { throw 'FPS refresh blocked the worker or failed to coalesce' }
    $visible = $type.GetField('_visible',$flags)
    if (![OverlayProbe]::Check($overlay,$null,$handle,$gate,$false) -or $visible.GetValue($overlay)) {
        throw 'Background hide failed without new data'
    }
    $next = [GameLocker.Services.MonitorSnapshot]::new()
    $next.OutputFps = 52.37
    if (![OverlayProbe]::Check($overlay,$next,$handle,$gate,$true) -or !$visible.GetValue($overlay) -or
        $h.GetValue($overlay) -ne $before -or $type.GetField('_snapshot',$flags).GetValue($overlay) -ne $next) {
        throw 'Restore did not render latest FPS'
    }
    Write-Output 'PASS nonblocking overlay updates, layout changes, coalescing, hide and restore'
}
finally { $overlay.Dispose() }
