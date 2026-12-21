# Run in a fresh PowerShell 7 process against the built Windows app.
param([Parameter(Mandatory)][string] $AssemblyPath)

$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$instance = [Reflection.BindingFlags]'NonPublic,Instance'

function Assert-ControlResult([bool] $ok, [string] $description) {
    if (!$ok) { throw "FAIL $description" }
    Write-Output "PASS $description"
}

# Only call the delegate-based helper. Never invoke a Windows power operation.
$suspend = [GameLocker.Services.PowerService].GetMethod('Suspend', [Reflection.BindingFlags]'NonPublic,Static')
$calls = [Collections.Generic.List[string]]::new()
$allowed = [Func[bool]]{ $calls.Add('privilege'); return $true }
$fake = [Func[bool,bool,bool,bool]]{ param($hibernate,$force,$disableWake)
    $calls.Add("$hibernate,$force,$disableWake")
    return $true
}
foreach ($action in [GameLocker.Services.PowerAction]::Sleep, [GameLocker.Services.PowerAction]::Hibernate) {
    $calls.Clear()
    $result = $suspend.Invoke($null, @($action, $allowed, $fake))
    $expected = $action -eq [GameLocker.Services.PowerAction]::Hibernate
    Assert-ControlResult ($result.Item1 -and ($calls -join '/') -eq "privilege/$expected,False,False") "power $action"
    $calls.Clear()
    $result = $suspend.Invoke($null, @($action, [Func[bool]]{ return $false }, $fake))
    Assert-ControlResult (!$result.Item1 -and $calls.Count -eq 0) "denied $action does not fall back"
}

$settings = [GameLocker.Models.AppSettings]::new()
$bindings = $settings.GetType().GetMethod('GetKeyboardShortcuts', $instance)
$settings.SystemEnabled = $true
$settings.GameLibraryEnabled = $true
$settings.GameLibraryKey = 0x77
$settings.DockShortcut = [GameLocker.Services.KeyboardShortcut]::new(0x78, 1)
$settings.FullscreenShortcut = [GameLocker.Services.KeyboardShortcut]::new(0x78, 2)
$json = [System.Text.Json.JsonSerializer]::Serialize($settings, $settings.GetType())
$restored = [System.Text.Json.JsonSerializer]::Deserialize($json, $settings.GetType())
$keys = $bindings.Invoke($restored, @($false))
$match = $keys.GetType().GetMethod('Match', $instance)
foreach ($case in @(@(0x76,0,'Launcher'), @(0x77,0,'Library'), @(0x78,1,'Dock'), @(0x78,2,'Fullscreen'))) {
    $key = [GameLocker.Services.KeyboardShortcut]::new($case[0], $case[1])
    $action = $match.Invoke($keys, @($key, $null))
    Assert-ControlResult ($action.ToString() -eq $case[2]) "keyboard round trip $action"
    Assert-ControlResult ($null -eq $match.Invoke($keys, @($key, $action))) "re-record $action"
}
$restored.SystemEnabled = $false
$disabled = $bindings.Invoke($restored, @($false))
Assert-ControlResult ($null -eq $match.Invoke($disabled, @($restored.DockShortcut, $null))) 'disabled dock releases its shortcut'
Assert-ControlResult ($null -eq $match.Invoke($keys, @([GameLocker.Services.KeyboardShortcut]::new(0x78, 0), $null))) 'exact modifier match'

# Feed synthetic events directly to an uninstalled hook. Do not send keys to the desktop.
$hook = [GameLocker.Services.KeyboardHookService]::new()
$hookType = $hook.GetType()
$hookType.GetField('_running', $instance).SetValue($hook, $true)
$callback = $hookType.GetMethod('HookCallback', $instance)
$capture = $hookType.GetMethod('BeginCapture', $instance)
$buffer = [Runtime.InteropServices.Marshal]::AllocHGlobal(32)
function Invoke-TestKey([int] $vk, [int] $msg) {
    [Runtime.InteropServices.Marshal]::WriteInt32($buffer, $vk)
    $null = $callback.Invoke($hook, @(0, [IntPtr]$msg, $buffer))
}
try {
    [Runtime.InteropServices.Marshal]::Copy([byte[]]::new(32), 0, $buffer, 32)
    $calls.Clear()
    $onKey = [Action[int,int]]{ param($vk,$mods) $calls.Add("$vk/$mods") }
    $onCancel = [Action]{ $calls.Add('cancel') }
    # Disable the OEM guard while feeding synthetic keyboard events.
    $captureArgs = @($onKey, $onCancel, $null, $false, $true, $false)
    $capture.Invoke($hook, $captureArgs)
    Invoke-TestKey 0x5B 0x100
    Invoke-TestKey 0x5B 0x101
    Assert-ControlResult ($hookType.GetField('_captureMods', $instance).GetValue($hook) -eq 0) 'released Win key is not recorded'
    Invoke-TestKey 0x11 0x100
    Invoke-TestKey 0x78 0x100
    Invoke-TestKey 0x78 0x101
    Invoke-TestKey 0x11 0x101
    $capture.Invoke($hook, $captureArgs)
    Invoke-TestKey 0x1B 0x100
    Invoke-TestKey 0x1B 0x101
    Assert-ControlResult (($calls -join ',') -eq '120/1,cancel') 'Ctrl+F9 capture and Esc cancellation'

    $settings.DockShortcut = [GameLocker.Services.KeyboardShortcut]::new(0x78, 0)
    $settings.FullscreenShortcut = [GameLocker.Services.KeyboardShortcut]::new(0x79, 0)
    $hookType.GetMethod('SetShortcuts', $instance).Invoke($hook, @($bindings.Invoke($settings, @($false))))
    $hookType.GetMethod('add_DockTriggered', $instance).Invoke($hook, @([Action]{ $calls.Add('dock') }))
    $hookType.GetMethod('add_FullscreenTriggered', $instance).Invoke($hook, @([Action]{ $calls.Add('fullscreen') }))
    $calls.Clear()
    foreach ($vk in 0x78, 0x79) {
        Invoke-TestKey $vk 0x100
        Invoke-TestKey $vk 0x100
        Invoke-TestKey $vk 0x101
    }
    Assert-ControlResult (($calls -join ',') -eq 'dock,fullscreen') 'one action per press even on key repeat'
}
finally {
    [Runtime.InteropServices.Marshal]::FreeHGlobal($buffer)
    $hook.Dispose()
}

# Exercise the native overlay itself without starting the monitor helper or sampling hardware.
Add-Type -Name OverlayWindow -Namespace LauncherTest -MemberDefinition @'
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    public static extern bool IsWindowVisible(System.IntPtr hwnd);
'@
$type = $assembly.GetType('GameLocker.Services.MonitorOverlayWindow')
$options = @([GameLocker.Models.MonitorPosition]::TopCenter, 1.0, [GameLocker.Models.MonitorMetric]::CpuUsage,
    [GameLocker.Models.MonitorColorTheme]::Default, $false, [GameLocker.Models.MonitorLayout]::Horizontal)
$overlay = $type.GetConstructors()[0].Invoke($options + @($null, $null, $null))
try {
    Assert-ControlResult $overlay.Create() 'create monitor window'
    $handle = $type.GetField('_hwnd', $instance).GetValue($overlay)
    foreach ($case in @(@($false,$false,$false), @($true,$false,$false), @($false,$false,$false),
            @($false,$false,$true), @($false,$false,$false), @($false,$true,$false))) {
        $options[4] = $case[2]
        $type.GetMethod('ApplySettings').Invoke($overlay, $options)
        $overlay.SetForeground($case[0], $case[1])
        $expected = $case[0] -or $case[1] -or $case[2]
        Assert-ControlResult ([LauncherTest.OverlayWindow]::IsWindowVisible($handle) -eq $expected) "overlay launcher/game/always $case"
    }
}
finally { $overlay.Dispose() }
