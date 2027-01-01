param([string]$AssemblyPath = "$PSScriptRoot\..\Kiritori\bin\x64\Release\Kiritori.exe")

# Run in a separate Windows PowerShell -STA process. No print or clipboard writes.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class DesktopActionNative {
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hwnd, int id, int mods, int key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] public static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool CloseClipboard();
}
'@

$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
[void]$assembly.GetType('Kiritori.Helpers.SR', $true).GetMethod('SetCulture').Invoke($null, @('en'))
$mainType = $assembly.GetType('Kiritori.MainApplication', $true)
$hotkeyType = $assembly.GetType('Kiritori.Helpers.HotkeySpec', $true)
$register = $mainType.GetMethod('ReRegisterIfChanged', [Reflection.BindingFlags]'NonPublic,Static')
$owner = New-Object Windows.Forms.Form
$competitor = New-Object Windows.Forms.Form
try {
    $original = [Activator]::CreateInstance($hotkeyType)
    $original.Key = [Windows.Forms.Keys]::F23
    $original.Mods = 'Ctrl,Alt,Shift'
    $busy = [Activator]::CreateInstance($hotkeyType)
    $busy.Key = [Windows.Forms.Keys]::F24
    $busy.Mods = $original.Mods
    if (![DesktopActionNative]::RegisterHotKey($competitor.Handle, 1, 7, [int]$busy.Key)) {
        throw 'Could not reserve the test hotkey.'
    }
    $arguments = [object[]]@($owner.Handle, 2, $original.PSObject.BaseObject, $null, 'TEST')
    $register.Invoke($null, $arguments)
    if ($null -eq $arguments[3]) { throw 'Could not register the original hotkey.' }
    $arguments[2] = $busy.PSObject.BaseObject
    $register.Invoke($null, $arguments)
    if ($null -ne $arguments[3]) { throw 'Failed registration left a stale cached key.' }
    $arguments[2] = $original.PSObject.BaseObject
    $register.Invoke($null, $arguments)
    if (![DesktopActionNative]::UnregisterHotKey($owner.Handle, 2)) {
        throw 'Restoring the original key did not create a Win32 registration.'
    }
    Write-Output 'PASS: restoring the original hotkey after a real Win32 registration conflict'
}
finally {
    [void][DesktopActionNative]::UnregisterHotKey($competitor.Handle, 1)
    $owner.Dispose()
    $competitor.Dispose()
}

$snapType = $assembly.GetType('Kiritori.SnapWindow', $true)
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$window = [Activator]::CreateInstance($snapType, [object[]]@($null))
$bitmap = New-Object Drawing.Bitmap 700,150
try {
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $font = New-Object Drawing.Font 'Arial',32
    try {
        $graphics.Clear([Drawing.Color]::White)
        $graphics.DrawString('WINDOW TEST 123', $font, [Drawing.Brushes]::Black, 20, 30)
    }
    finally { $graphics.Dispose(); $font.Dispose() }
    $window.ClientSize = $bitmap.Size
    $snapType.GetMethod('AssignMainImage', $flags).Invoke($window, [object[]]@($bitmap.PSObject.BaseObject, $null))
    $snapType.GetField('OverlayEnabled', $flags).SetValue($window, $true)
    # Hold the existing clipboard without clearing it. The OCR writer runs on another STA.
    if (![DesktopActionNative]::OpenClipboard($window.Handle)) { throw 'Could not lock the clipboard.' }
    try {
        $task = $snapType.GetMethod('RunPostCaptureOcrAsync', $flags).Invoke($window, @($true))
        $timeout = [Diagnostics.Stopwatch]::StartNew()
        while (!$task.IsCompleted -and $timeout.Elapsed.TotalSeconds -lt 20) {
            [Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 10
        }
        if (!$task.IsCompleted) { throw 'Timed out waiting for OCR and clipboard contention.' }
        if ($task.GetAwaiter().GetResult() -or $window.IsDisposed) { throw 'Failed copy closed the image or reported success.' }
        $overlay = $snapType.GetField('_overlayText', $flags).GetValue($window)
        if ($overlay -ne 'COPY FAILED') { throw "Expected recognized text to reach the failed copy, got '$overlay'." }
        Write-Output 'PASS: OCR and close keeps the image open when the clipboard rejects the recognized text'
    }
    finally { [void][DesktopActionNative]::CloseClipboard() }
}
finally { $window.Dispose(); $bitmap.Dispose() }
