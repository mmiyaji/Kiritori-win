param([string]$AssemblyPath = "$PSScriptRoot\..\Kiritori\bin\x64\EffectsPreview\Kiritori.exe")

# Run with Windows PowerShell -STA. Hidden synthetic forms and bitmaps only.
# The process-local recording folder is isolated and no user settings are saved.
$ErrorActionPreference = 'Stop'
$env:KIRITORI_PORTABLE = '1'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @"
using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
public static class LiveRecordingRaceProbe
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    public static Exception ConsumerFailure;
    public static Thread StartWorker(object window, object queue, object options, int delayMs)
    {
        ConsumerFailure = null;
        var worker = new Thread(() => {
            Thread.Sleep(delayMs);
            try {
                window.GetType().GetMethod("GifWorkerLoop", Fields).Invoke(window, new[] { queue, options });
            } catch (Exception ex) { ConsumerFailure = ex; }
        });
        worker.IsBackground = true;
        worker.Start();
        return worker;
    }
    public static Thread StartHeldWorker(object window, object queue, object options, ManualResetEventSlim release)
    {
        ConsumerFailure = null;
        var worker = new Thread(() => {
            try {
                if(!release.Wait(15000)) throw new TimeoutException("Test did not release GIF consumer.");
                window.GetType().GetMethod("GifWorkerLoop", Fields).Invoke(window,new[]{queue,options});
            } catch(Exception ex){ConsumerFailure=ex;}
        });
        worker.IsBackground=true;
        worker.Start();
        return worker;
    }
    public static void SetSyntheticSource(object window, Bitmap source)
    {
        // Exercise production StartGifRecord with the pure identity seam,
        // never bind a real monitor or capture the user's desktop.
        var type = window.GetType();
        var identity = type.Assembly.GetType("Kiritori.Views.LiveCapture.CaptureSourceIdentity", true);
        var displayType = identity.GetNestedType("Display", BindingFlags.NonPublic);
        var listType = typeof(List<>).MakeGenericType(displayType);
        var list = (IList)Activator.CreateInstance(listType);
        object display = Activator.CreateInstance(displayType);
        var region = new Rectangle(0,0,source.Width,source.Height);
        displayType.GetField("Handle", Fields).SetValue(display, new IntPtr(1));
        displayType.GetField("Name", Fields).SetValue(display, "SYNTHETIC");
        displayType.GetField("Bounds", Fields).SetValue(display, region);
        list.Add(display);
        var readerType = typeof(Func<,>).MakeGenericType(typeof(Rectangle),listType);
        var reader = Expression.Lambda(readerType,Expression.Constant(list,listType),
            Expression.Parameter(typeof(Rectangle),"region")).Compile();
        var capture = identity.GetMethod("Capture", BindingFlags.Static|BindingFlags.NonPublic,
            null,new[]{typeof(Rectangle),readerType},null);
        type.GetProperty("SourceRectPhysical").SetValue(window,region,null);
        type.GetField("_selectedSourceIdentity",Fields).SetValue(window,capture.Invoke(null,new[]{(object)region,reader}));
        var old = type.GetField("_latest",Fields).GetValue(window) as Bitmap;
        if(old!=null)old.Dispose();
        type.GetField("_latest",Fields).SetValue(window,(Bitmap)source.Clone());
        type.GetField("_gifStartNoticeShownOnce",BindingFlags.Static|BindingFlags.NonPublic).SetValue(null,true);
    }
    public static void Run(object window, object recorder, object frame)
    {
        var type = window.GetType();
        var field = type.GetField("_rec", Fields);
        var receive = type.GetMethod("OnFrameArrived", Fields);
        int done = 0;
        var toggler = new Thread(() => {
            while (Volatile.Read(ref done) == 0) {
                field.SetValue(window, recorder);
                field.SetValue(window, null);
            }
        });
        toggler.IsBackground = true;
        toggler.Start();
        try {
            for (int i = 0; i < 10000; i++) receive.Invoke(window, new[] { frame });
        } finally {
            Volatile.Write(ref done, 1);
            toggler.Join();
            field.SetValue(window, null);
        }
    }
}
"@ -ReferencedAssemblies System.Drawing,System.Core
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$logOptions = [Activator]::CreateInstance($assembly.GetType('Kiritori.Services.Logging.LoggerOptions',$true))
$logOptions.Enabled=$false; $logOptions.WriteToFile=$false; $logOptions.WriteToDebug=$false
$assembly.GetType('Kiritori.Services.Logging.Log',$true).GetMethod('Configure').Invoke($null,[object[]]@($logOptions)) | Out-Null
$windowType = $assembly.GetType('Kiritori.Views.LiveCapture.LivePreviewWindow', $true)
$eventType = $assembly.GetType('Kiritori.Views.LiveCapture.LiveCaptureFrameEventArgs', $true)
$optionsType = $assembly.GetType('Kiritori.Services.Recording.FfmpegPipeOptions', $true)
$recorderType = $assembly.GetType('Kiritori.Services.Recording.FfmpegPipeRecorder', $true)
$gifOptionsType = $assembly.GetType('Kiritori.Views.LiveCapture.GifRecordOptions', $true)
$settingsType = $assembly.GetType('Kiritori.Properties.Settings',$true)
$settings = $settingsType.GetProperty('Default').GetValue($null,$null)
$saveFolder = Join-Path ([IO.Path]::GetTempPath()) ('Kiritori-GifLifecycle-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($saveFolder) | Out-Null
$previousFolder=$settings.LivePreviewSaveFolder; $previousLimit=$settings.GifMaxDurationSec
$settings.LivePreviewSaveFolder=$saveFolder; $settings.GifMaxDurationSec=0
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$staticFlags = [Reflection.BindingFlags]'Static,NonPublic'
function Set-Field($instance, $name, $value) { $instance.GetType().GetField($name, $flags).SetValue($instance, $value) }
function Get-Field($instance, $name) { $instance.GetType().GetField($name, $flags).GetValue($instance) }
function Assert-True($condition, $message) { if (-not $condition) { throw $message } }
function Assert-Disposed($bitmap, $message) {
    $disposed = $false
    try { $bitmap.GetPixel(0, 0) | Out-Null } catch { $disposed = $true }
    Assert-True $disposed $message
}
function Set-FrameColor($bitmap,$color) {
    $g=[Drawing.Graphics]::FromImage($bitmap)
    try { $g.Clear($color) } finally { $g.Dispose() }
}
function New-FrameEvent($source) {
    return $eventType.GetConstructor([type[]]@([Drawing.Bitmap], [bool])).Invoke(
        [object[]]@($source.PSObject.BaseObject, $false))
}
function Wait-Recordings([int]$timeout) {
    return [bool]$windowType.GetMethod('WaitForAllRecorderStopsOnExit',$staticFlags).Invoke($null,[object[]]@($timeout))
}
function Stop-Gif($window,[string]$path) {
    Set-Field $window '_gifStopGate' ([int]1)
    $windowType.GetMethod('StopGifRecordAndSave',$flags).Invoke($window,[object[]]@($path.PSObject.BaseObject)) | Out-Null
}
function Close-Hidden($window) {
    $closedArgs = New-Object Windows.Forms.FormClosedEventArgs ([Windows.Forms.CloseReason]::UserClosing)
    $windowType.GetMethod('OnFormClosed',$flags).Invoke($window,[object[]]@($closedArgs.PSObject.BaseObject)) | Out-Null
}
function Reset-GifSample($window) {
    $clock=Get-Field $window '_gifClock'
    if ($clock.ElapsedMilliseconds -lt 50) { Start-Sleep -Milliseconds 60 }
    Set-Field $window '_gifLastMs' ([long]($clock.ElapsedMilliseconds - 30))
    # Explicitly remove sampler throttling in this ownership fixture. The
    # real cadence is separately exercised by LiveFps/LiveGifActualProbe.
    (Get-Field $window '_gifInputDeadline').GetType().GetMethod('Reset',$flags).Invoke(
        (Get-Field $window '_gifInputDeadline'),$null) | Out-Null
}
function New-GifQueue($window) {
    Set-Field $window '_maxFps' 0
    $queueField=$windowType.GetField('_gifQueue',$flags)
    $queue=[Activator]::CreateInstance($queueField.FieldType)
    $queueField.SetValue($window,$queue)
    (Get-Field $window '_gifClock').Restart()
    Reset-GifSample $window
    return ,$queue
}
function New-GifLists($window) {
    $frames=New-Object 'Collections.Generic.List[Drawing.Bitmap]'
    $delays=New-Object 'Collections.Generic.List[int]'
    Set-Field $window '_gifFrames' $frames.PSObject.BaseObject
    Set-Field $window '_gifDelaysCs' $delays.PSObject.BaseObject
    return @{ Frames=$frames; Delays=$delays }
}
function Get-SavedGifs { @(Get-ChildItem -LiteralPath $saveFolder -File -Filter '*.gif') }
function Assert-NewGif($before,[string]$message) {
    $new=@(Get-SavedGifs | Where-Object { $_.FullName -notin $before })
    Assert-True ($new.Count -eq 1) $message
    $bitmap=New-Object Drawing.Bitmap $new[0].FullName
    try { Assert-True ($bitmap.Width -gt 0 -and $bitmap.Height -gt 0) 'Published GIF was invalid' }
    finally { $bitmap.Dispose() }
}
try {
    # Original race, memory cap, and late-callback/resource invariants.
    $window=[Activator]::CreateInstance($windowType)
    $source=New-Object Drawing.Bitmap 24,24; Set-FrameColor $source ([Drawing.Color]::White)
    $queued=$null; $buffered=$null; $recorder=$null
    try {
        Set-Field $window '_maxFps' 0
        $options=[Activator]::CreateInstance($optionsType); $options.Width=24; $options.Height=24
        $recorder=[Activator]::CreateInstance($recorderType,[object[]]@($options))
        $event=New-FrameEvent $source
        [LiveRecordingRaceProbe]::Run($window,$recorder,$event)
        Write-Output 'PASS: 10000 frames concurrent with recorder reference changes'

        $queue=New-GifQueue $window
        $bytesPerFrame=[long](24*24*4); $limit=[long](512*1024*1024)
        $receive=$windowType.GetMethod('OnFrameArrived',$flags)
        foreach($field in @('_gifBufferedBytes','_gifQueuedBytes')){
            Set-Field $window '_gifBufferedBytes' ([long]0)
            Set-Field $window '_gifQueuedBytes' ([long]0)
            Set-Field $window $field ($limit-$bytesPerFrame+1)
            Reset-GifSample $window
            $receive.Invoke($window,[object[]]@($event)) | Out-Null
            Assert-True ($queue.Count -eq 0) 'GIF frame exceeded shared memory budget'
        }
        Set-Field $window '_gifBufferedBytes' ([long]0)
        Set-Field $window '_gifQueuedBytes' ([long]0)
        Reset-GifSample $window
        $receive.Invoke($window,[object[]]@($event)) | Out-Null
        Assert-True ($queue.Count -eq 1) 'GIF frame below memory budget was rejected'
        Assert-True ((Get-Field $window '_gifQueuedBytes') -eq $bytesPerFrame) 'Queued memory not reserved'
        $queued=$queue.ToArray()[0].Item1
        Write-Output 'PASS: GIF budget includes raw queue and processed buffers before cloning'

        $lists=New-GifLists $window
        $buffered=New-Object Drawing.Bitmap 24,24
        Set-FrameColor $buffered ([Drawing.Color]::Red)
        $lists.Frames.Add($buffered); $lists.Delays.Add(10)
        Set-Field $window '_gifBufferedBytes' $bytesPerFrame
        $gifOptions=[Activator]::CreateInstance($gifOptionsType)
        $worker=[LiveRecordingRaceProbe]::StartWorker($window,$queue,$gifOptions,200)
        Set-Field $window '_gifWorkerThread' $worker
        $before=@((Get-SavedGifs).FullName)
        Close-Hidden $window
        Assert-True (-not (Wait-Recordings 10)) 'Active close did not register unfinished GIF finalization'
        Assert-True (Wait-Recordings 10000) 'Active close did not finalize'
        Assert-NewGif $before 'Active close did not save exactly one recording'
        Assert-Disposed $queued 'Close/save left queued bitmap alive'
        Assert-Disposed $buffered 'Close/save left retained bitmap alive'
        Assert-True ($null -eq (Get-Field $window '_gifFrames')) 'Retained GIF frame list'
        Assert-True ((Get-Field $window '_gifQueuedBytes') -eq 0) 'Retained queued byte accounting'
        Assert-True ((Get-Field $window '_gifBufferedBytes') -eq 0) 'Retained buffered byte accounting'
        Assert-True ($null -eq [LiveRecordingRaceProbe]::ConsumerFailure) 'Consumer failed during close'
        $receive.Invoke($window,[object[]]@($event)) | Out-Null
        Assert-True ($null -eq (Get-Field $window '_latest')) 'Late frame callback published after close'
        Write-Output 'PASS: active close atomically saves queued/retained GIF images, disposes all ownership and rejects late callbacks'
    } finally {
        if ($recorder) { $recorder.Dispose() }
        if ($queued) { $queued.Dispose() }
        if ($buffered) { $buffered.Dispose() }
        $window.Dispose(); $source.Dispose()
    }

    # Original production worker ownership, adapted to zero-copy transfer.
    $window=[Activator]::CreateInstance($windowType); $source=New-Object Drawing.Bitmap 24,24; Set-FrameColor $source ([Drawing.Color]::White)
    try {
        $queue=New-GifQueue $window; $lists=New-GifLists $window
        $event=New-FrameEvent $source
        for($index=0;$index -lt 3;$index++){
            Reset-GifSample $window
            $windowType.GetMethod('OnFrameArrived',$flags).Invoke($window,[object[]]@($event)) | Out-Null
        }
        Assert-True ($queue.Count -eq 3) 'Worker fixture did not accept three frames'
        $rawImages=@($queue.ToArray() | ForEach-Object { $_.Item1 })
        $queue.CompleteAdding()
        $gifOptions=[Activator]::CreateInstance($gifOptionsType)
        $windowType.GetMethod('GifWorkerLoop',$flags).Invoke($window,[object[]]@($queue,$gifOptions)) | Out-Null
        Assert-True ((Get-Field $window '_gifQueuedBytes') -eq 0) 'Consumer leaked raw reservations'
        Assert-True ($lists.Frames.Count -eq 1) 'Identical prepared frames were not deduplicated'
        Assert-True ([object]::ReferenceEquals($lists.Frames[0],$rawImages[0])) 'Accepted ownership was not transferred'
        $rawImages[0].GetPixel(0,0) | Out-Null
        foreach($rawImage in @($rawImages[1],$rawImages[2])) { Assert-Disposed $rawImage 'Duplicate raw bitmap was retained' }
        $path=Join-Path $saveFolder 'transfer.gif'
        Stop-Gif $window $path
        Assert-True (Wait-Recordings 10000) 'Transferred frame not finalized'
        Assert-True (Test-Path -LiteralPath $path) 'Transferred recording missing'
        foreach($rawImage in $rawImages) { Assert-Disposed $rawImage 'Finalization retained a raw/processed bitmap' }
        Write-Output 'PASS: worker transfers one owned frame, disposes duplicates and releases all reservations after save'
    } finally { $window.Dispose(); $source.Dispose() }

    # Delayed consumer: explicit stop + close and a bounded application-exit
    # wait must preserve the actual queue and eventual file.
    $window=[Activator]::CreateInstance($windowType); $source=New-Object Drawing.Bitmap 24,24; Set-FrameColor $source ([Drawing.Color]::White)
    try {
        $queue=New-GifQueue $window; $lists=New-GifLists $window
        $event=New-FrameEvent $source
        $windowType.GetMethod('OnFrameArrived',$flags).Invoke($window,[object[]]@($event)) | Out-Null
        $queued=$queue.ToArray()[0].Item1
        $gifOptions=[Activator]::CreateInstance($gifOptionsType)
        $release=New-Object Threading.ManualResetEventSlim($false)
        $worker=[LiveRecordingRaceProbe]::StartHeldWorker($window,$queue,$gifOptions,$release)
        Set-Field $window '_gifWorkerThread' $worker
        $path=Join-Path $saveFolder 'delayed.gif'
        Stop-Gif $window $path
        Assert-True (-not (Wait-Recordings 20)) 'Bounded exit wait ignored delayed consumer'
        Assert-True (-not (Test-Path -LiteralPath $path)) 'File published before worker completion'
        Assert-True (-not [bool]$windowType.GetMethod('StartGifRecord',$flags).Invoke($window,$null)) 'Reentrant start allowed while old session saving'
        Close-Hidden $window
        Assert-True (-not (Wait-Recordings 10)) 'Close removed delayed finalization from registry'
        $release.Set()
        Assert-True (Wait-Recordings 10000) 'Exit wait did not include delayed publication'
        Assert-True (Test-Path -LiteralPath $path) 'Explicit stop then close lost recording'
        Assert-True ($null -eq [LiveRecordingRaceProbe]::ConsumerFailure) 'Queue destroyed before consumer exit'
        Assert-Disposed $queued 'Deferred finalization retained bitmap'
        Assert-True ($null -eq (Get-Field $window '_gifFrames')) 'Deferred finalization retained frames'
        Write-Output 'PASS: stop-then-close waits through delayed worker and actual publication; reentrant start blocked'
    } finally {
        if($release){$release.Set(); Wait-Recordings 15000 | Out-Null; $release.Dispose(); $release=$null}
        $window.Dispose(); $source.Dispose()
    }

    # Actual StartGifRecord twice with synthetic source, never real desktop.
    $window=[Activator]::CreateInstance($windowType); $source=New-Object Drawing.Bitmap 24,24; Set-FrameColor $source ([Drawing.Color]::White)
    try {
        [LiveRecordingRaceProbe]::SetSyntheticSource($window,$source)
        for($i=1;$i -le 2;$i++){
            Assert-True ([bool]$windowType.GetMethod('StartGifRecord',$flags).Invoke($window,$null)) 'Production GIF start failed'
            Start-Sleep -Milliseconds 40
            $path=Join-Path $saveFolder ("repeated"+$i+".gif")
            Stop-Gif $window $path
            Assert-True (Wait-Recordings 10000) 'Repeated session did not finalize'
            Assert-True (Test-Path -LiteralPath $path) 'Repeated recording missing'
            Assert-True ((Get-Field $window '_gifStopGate') -eq 0 -and -not (Get-Field $window '_gifFinalizationActive')) 'Finalization gate did not reset after cleanup'
            Assert-True ((Get-Field $window '_gifQueuedBytes') -eq 0 -and (Get-Field $window '_gifBufferedBytes') -eq 0) 'Repeated session leaked ownership accounting'
        }
        Write-Output 'PASS: production Start/Stop twice in same preview with independent clean sessions'
    } finally { $window.Dispose(); $source.Dispose() }

    Assert-True (-not [bool]$windowType.GetMethod('ConsumeUnreportedRecordingFailures',$staticFlags).Invoke($null,$null)) 'Successful close incorrectly reported save failure'
    # Application exit can explicitly abandon after the bounded wait, but
    # timeout alone must not cancel the accepted task.
    $window=[Activator]::CreateInstance($windowType); $source=New-Object Drawing.Bitmap 24,24; Set-FrameColor $source ([Drawing.Color]::White)
    try {
        $queue=New-GifQueue $window; $lists=New-GifLists $window
        $event=New-FrameEvent $source
        $windowType.GetMethod('OnFrameArrived',$flags).Invoke($window,[object[]]@($event)) | Out-Null
        $queued=$queue.ToArray()[0].Item1
        $gifOptions=[Activator]::CreateInstance($gifOptionsType)
        $release=New-Object Threading.ManualResetEventSlim($false)
        $worker=[LiveRecordingRaceProbe]::StartHeldWorker($window,$queue,$gifOptions,$release)
        Set-Field $window '_gifWorkerThread' $worker
        $path=Join-Path $saveFolder 'abandoned.gif'
        Stop-Gif $window $path
        Assert-True (-not (Wait-Recordings 10)) 'Abandonment fixture did not exercise timeout'
        $windowType.GetMethod('CancelPendingGifFinalizations',$staticFlags).Invoke($null,$null) | Out-Null
        $release.Set()
        Assert-True (Wait-Recordings 10000) 'Explicit abandonment did not clean up accepted work'
        Assert-True (-not (Test-Path -LiteralPath $path)) 'Explicit abandonment published an output'
        Assert-Disposed $queued 'Abandoned frame ownership leaked'
        Assert-True ([bool]$windowType.GetMethod('ConsumeUnreportedRecordingFailures',$staticFlags).Invoke($null,$null)) 'Explicit abandonment failed silently'
        Write-Output 'PASS: explicit abandonment cancels tracked work, cleans ownership and reports failure'
    } finally {
        if($release){$release.Set(); Wait-Recordings 15000 | Out-Null; $release.Dispose(); $release=$null}
        $window.Dispose(); $source.Dispose()
    }
    Assert-True (@(Get-ChildItem -LiteralPath $saveFolder -File -Filter '.kiritori-gif-*').Count -eq 0) 'Temporary GIF staging remained'
    Write-Output 'PASS: no orphan staging'
} finally {
    $settings.LivePreviewSaveFolder=$previousFolder; $settings.GifMaxDurationSec=$previousLimit
    # Only known data created in this invocation's unique scratch directory.
    foreach($file in @(Get-ChildItem -LiteralPath $saveFolder -File)){ Remove-Item -LiteralPath $file.FullName -Force }
    Remove-Item -LiteralPath $saveFolder -Force
}
