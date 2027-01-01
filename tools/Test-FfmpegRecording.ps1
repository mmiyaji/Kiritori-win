param(
    [Parameter(Mandatory=$true)][string]$AssemblyPath,
    [Parameter(Mandatory=$true)][string]$FfmpegPath,
    [string]$VerifierPath,
    [Parameter(Mandatory=$true)][string]$OutputDirectory
)
# Called by Test-FfmpegModule.ps1 after checking the official archive and payload digests.
# Use only synthetic bitmaps. Never start the installed app or persist its settings.
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($VerifierPath)) { $VerifierPath = $FfmpegPath }
$VerifierPath = (Resolve-Path -LiteralPath $VerifierPath).Path
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $AssemblyPath).Path)
$optionsType = $assembly.GetType('Kiritori.Services.Recording.FfmpegPipeOptions',$true)
$recorderType = $assembly.GetType('Kiritori.Services.Recording.FfmpegPipeRecorder',$true)
$root = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $root) { throw 'Recording proof requires a new scratch directory.' }
[IO.Directory]::CreateDirectory($root) | Out-Null
$logOptions = [Activator]::CreateInstance($assembly.GetType('Kiritori.Services.Logging.LoggerOptions',$true))
$logOptions.WriteToFile = $false
$logOptions.WriteToDebug = $false
$assembly.GetType('Kiritori.Services.Logging.Log',$true).GetMethod('Configure').Invoke($null,[object[]]@($logOptions)) | Out-Null
function Assert-True([bool]$condition,[string]$message) { if (!$condition) { throw $message } }
function New-Recorder([string]$path,[bool]$alternate=$false) {
    $options = [Activator]::CreateInstance($optionsType)
    $options.OutputPath = $path
    $options.AllowAlternateOutputPath = $alternate
    $options.Width = 33
    $options.Height = 31
    $options.Fps = 10
    $options.FfmpegPath = (Resolve-Path -LiteralPath $FfmpegPath).Path
    return [Activator]::CreateInstance($recorderType,[object[]]@($options))
}
$flags = [Reflection.BindingFlags]'Instance,NonPublic'
$frameCounter = $recorderType.GetField('_writtenFrames',$flags)
$inputField = $recorderType.GetField('_stdin',$flags)
$writerFailureField = $recorderType.GetField('_writerFailure',$flags)
function Wait-Frames($rec,[int]$count) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($frameCounter.GetValue($rec) -lt $count -and $clock.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 25 }
    Assert-True ($frameCounter.GetValue($rec) -ge $count) 'Recorder did not produce the expected frames.'
}
Add-Type -TypeDefinition @'
using System;
using System.IO;
public sealed class PartialWriteFaultStream : Stream {
    private readonly Stream inner;
    public PartialWriteFaultStream(Stream inner) { this.inner=inner; }
    public override void Write(byte[] buffer,int offset,int count) { inner.Write(buffer,offset,Math.Max(1,count/2)); throw new IOException("Synthetic partial frame write"); }
    public override bool CanRead {get{return false;}} public override bool CanSeek {get{return false;}} public override bool CanWrite {get{return true;}}
    public override long Length {get{throw new NotSupportedException();}} public override long Position {get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
    public override void Flush(){inner.Flush();} public override int Read(byte[] b,int o,int c){throw new NotSupportedException();}
    public override long Seek(long o,SeekOrigin p){throw new NotSupportedException();} public override void SetLength(long l){throw new NotSupportedException();}
    protected override void Dispose(bool disposing){if(disposing) inner.Dispose();base.Dispose(disposing);}
}
public sealed class SlowCloseStream : Stream {
    private readonly Stream inner;
    public volatile bool CloseFinished;
    public SlowCloseStream(Stream inner) { this.inner=inner; }
    public override void Write(byte[] buffer,int offset,int count) { inner.Write(buffer,offset,count); }
    public override bool CanRead {get{return false;}} public override bool CanSeek {get{return false;}} public override bool CanWrite {get{return true;}}
    public override long Length {get{throw new NotSupportedException();}} public override long Position {get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
    public override void Flush(){inner.Flush();} public override int Read(byte[] b,int o,int c){throw new NotSupportedException();}
    public override long Seek(long o,SeekOrigin p){throw new NotSupportedException();} public override void SetLength(long l){throw new NotSupportedException();}
    protected override void Dispose(bool disposing){if(disposing){try{System.Threading.Thread.Sleep(5500);inner.Dispose();}finally{CloseFinished=true;}}base.Dispose(disposing);}
}
public sealed class SlowDrainStream : Stream {
    private readonly Stream inner;
    private readonly int frameBytes;
    private int offset, frames;
    public SlowDrainStream(Stream inner,int frameBytes) { this.inner=inner; this.frameBytes=frameBytes; }
    public override void Write(byte[] buffer,int start,int count) {
        if (offset==0) System.Threading.Thread.Sleep(frames==0?1500:180);
        inner.Write(buffer,start,count); offset+=count;
        if(offset==frameBytes){offset=0;frames++;}
    }
    public override bool CanRead {get{return false;}} public override bool CanSeek {get{return false;}} public override bool CanWrite {get{return true;}}
    public override long Length {get{throw new NotSupportedException();}} public override long Position {get{throw new NotSupportedException();}set{throw new NotSupportedException();}}
    public override void Flush(){inner.Flush();} public override int Read(byte[] b,int o,int c){throw new NotSupportedException();}
    public override long Seek(long o,SeekOrigin p){throw new NotSupportedException();} public override void SetLength(long l){throw new NotSupportedException();}
    protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}
}
'@
function Assert-FullDecode([string]$path) {
    $psi = New-Object Diagnostics.ProcessStartInfo
    $psi.FileName = $VerifierPath
    $psi.Arguments = '-hide_banner -loglevel error -xerror -i "{0}" -f null -' -f $path
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $decoder = [Diagnostics.Process]::Start($psi)
    try {
        if (!$decoder.WaitForExit(15000)) { $decoder.Kill(); throw 'Full decode timed out' }
        Assert-True ($decoder.ExitCode -eq 0) "Recovered recording failed full decode: $path"
    } finally { $decoder.Dispose() }
}
function Assert-NoStaging { Assert-True (@(Get-ChildItem -LiteralPath $root -Force -Filter '.kiritori-recording-*').Count -eq 0) 'Recorder left a temporary file.' }
function Assert-FailedStop($rec) {
    $failed = $false
    try { $rec.StopAsync(5000).GetAwaiter().GetResult() | Out-Null } catch { $failed = $true }
    Assert-True $failed 'Unexpected recording success.'
    # The cached Task must retain the same failure for another caller.
    $failedAgain = $false
    try { $rec.StopAsync(5000).GetAwaiter().GetResult() | Out-Null } catch { $failedAgain = $true }
    Assert-True $failedAgain 'A second stop lost the failure result.'
}
$bitmap = New-Object Drawing.Bitmap 33,31
$graphics = [Drawing.Graphics]::FromImage($bitmap)
try { $graphics.Clear([Drawing.Color]::Red) } finally { $graphics.Dispose() }
try {
    $positive = Join-Path $root 'success.mp4'
    $rec = New-Recorder $positive
    try {
        $rec.Start($null,$null)
        $rec.UpdateLatestFrame($bitmap)
        Wait-Frames $rec 3
        Assert-True (!(Test-Path -LiteralPath $positive)) 'Unfinalized data appeared at the final path.'
        $a = $rec.StopAsync(10000); $b = $rec.StopAsync(10000)
        Assert-True ([object]::ReferenceEquals($a,$b)) 'Concurrent stop did not share completion.'
        $a.GetAwaiter().GetResult() | Out-Null
        Assert-True ((Get-Item -LiteralPath $positive).Length -gt 0) 'Final output missing.'
        $decoded = Join-Path $root 'decoded.bmp'
        $psi = New-Object Diagnostics.ProcessStartInfo
        $psi.FileName = $VerifierPath
        $psi.Arguments = '-hide_banner -loglevel error -xerror -i "{0}" -f null -' -f $positive
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $fullDecode = [Diagnostics.Process]::Start($psi)
        try { if (!$fullDecode.WaitForExit(15000)) { $fullDecode.Kill(); throw 'Full decode timed out' }; Assert-True ($fullDecode.ExitCode -eq 0) 'Full decode failed.' } finally { $fullDecode.Dispose() }
        $psi.Arguments = '-hide_banner -loglevel error -i "{0}" -frames:v 1 -y "{1}"' -f $positive,$decoded
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
        $proc = [Diagnostics.Process]::Start($psi)
        try { if (!$proc.WaitForExit(15000)) { $proc.Kill(); throw 'Decode timed out' }; Assert-True ($proc.ExitCode -eq 0) 'Decode failed.' } finally { $proc.Dispose() }
        $image = [Drawing.Bitmap]::FromFile($decoded)
        try {
            Assert-True ($image.Width -eq 34 -and $image.Height -eq 32) 'Unexpected padded frame size.'
            $pixel = $image.GetPixel(10,10)
            Assert-True ($pixel.R -gt 200 -and $pixel.G -lt 50 -and $pixel.B -lt 50) 'Decoded video lost source pixels.'
        } finally { $image.Dispose() }
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $bad = Join-Path $root 'failed.mp4'
    $rec = New-Recorder $bad
    try {
        $rec.Start($null,'-kiritori-invalid-option')
        Start-Sleep -Milliseconds 400
        Assert-FailedStop $rec
        Assert-True (!(Test-Path -LiteralPath $bad)) 'Failed encoder exposed a final output.'
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $early = Join-Path $root 'early-zero-exit.mp4'
    $rec = New-Recorder $early
    try {
        $rec.Start($VerifierPath,'-nostdin -f lavfi -i color=c=blue:s=32x32:r=10 -t 0.1 -f null -')
        $proc = $recorderType.GetField('_proc',$flags).GetValue($rec)
        Assert-True ($proc.WaitForExit(10000) -and $proc.ExitCode -eq 0) 'Early-exit fixture did not exit cleanly.'
        # Simulate a late Exited callback and previous buffered staging data: exit 0
        # before host EOF must never be considered successful, even with nonzero bytes.
        $stage = $recorderType.GetField('_temporaryOutput',$flags).GetValue($rec)
        Copy-Item -LiteralPath $positive -Destination $stage
        $recorderType.GetField('_unexpectedExit',$flags).SetValue($rec,$false)
        $frameCounter.SetValue($rec,[int]2)
        Assert-FailedStop $rec
        Assert-True (!(Test-Path -LiteralPath $early)) 'Premature zero exit published staging data.'
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $empty = Join-Path $root 'empty.mp4'
    $rec = New-Recorder $empty
    try {
        $rec.Start($null,$null)
        Assert-FailedStop $rec
        Assert-True (!(Test-Path -LiteralPath $empty)) 'Zero-frame recording published as success.'
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $writeFailure = Join-Path $root 'partial-frame.mp4'
    $rec = New-Recorder $writeFailure
    try {
        $rec.Start($null,$null)
        $rec.UpdateLatestFrame($bitmap)
        Wait-Frames $rec 2
        $underlying = $inputField.GetValue($rec)
        $inputField.SetValue($rec,[PartialWriteFaultStream]::new($underlying))
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!$writerFailureField.GetValue($rec) -and $clock.Elapsed.TotalSeconds -lt 5) { Start-Sleep -Milliseconds 25 }
        Assert-True ($null -ne $writerFailureField.GetValue($rec)) 'Partial frame fault was not recognized.'
        Assert-FailedStop $rec
        Assert-True (!(Test-Path -LiteralPath $writeFailure)) 'Partial raw frame was published.'
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $stalled = Join-Path $root 'stalled.mp4'
    $rec = New-Recorder $stalled
    try {
        # A real child that does not consume stdin must not make stop hang or report success.
        $rec.Start($VerifierPath,'-nostdin -re -f lavfi -i color=c=blue:s=32x32:r=10 -t 30 -f null -')
        $rec.UpdateLatestFrame($bitmap)
        Start-Sleep -Milliseconds 700
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $failed = $false
        try { $rec.StopAsync(300).GetAwaiter().GetResult() | Out-Null } catch { $failed = $true }
        Assert-True ($failed -and $sw.Elapsed.TotalSeconds -lt 8) 'Stalled child did not stop with a bounded failure.'
        Assert-True (!(Test-Path -LiteralPath $stalled)) 'Stalled child published an incomplete file.'
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $flushStall = Join-Path $root 'flush-stalled.mp4'
    $rec = New-Recorder $flushStall
    try {
        $rec.Start($null,$null)
        $rec.UpdateLatestFrame($bitmap)
        Wait-Frames $rec 3
        $slowClose = [SlowCloseStream]::new($inputField.GetValue($rec))
        $inputField.SetValue($rec,$slowClose)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $failed = $false
        try { $rec.StopAsync(250).GetAwaiter().GetResult() | Out-Null } catch { $failed = $true }
        Assert-True ($failed -and $sw.Elapsed.TotalSeconds -lt 4.5) 'Buffered pipe close was not bounded.'
        Assert-True (!(Test-Path -LiteralPath $flushStall)) 'Timed-out pipe close published output.'
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!$slowClose.CloseFinished -and $clock.Elapsed.TotalSeconds -lt 7) { Start-Sleep -Milliseconds 25 }
        Assert-True $slowClose.CloseFinished 'Timed-out closer was not observed.'
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $existing = Join-Path $root 'existing.mp4'
    [IO.File]::WriteAllBytes($existing,[byte[]](1,2,3,4))
    $identity = (Get-FileHash -LiteralPath $existing).Hash
    $rec = New-Recorder $existing
    try {
        $rec.Start($null,$null)
        $rec.UpdateLatestFrame($bitmap)
        Wait-Frames $rec 3
        Assert-FailedStop $rec
        Assert-True ((Get-FileHash -LiteralPath $existing).Hash -ceq $identity) 'Existing recording was overwritten.'
        Assert-True ([string]::IsNullOrEmpty($rec.PublishedOutputPath)) 'Explicit conflict falsely reported requested output published.'
        Assert-True (![string]::IsNullOrEmpty($rec.RecoveryOutputPath) -and (Test-Path -LiteralPath $rec.RecoveryOutputPath)) 'Completed conflicting recording was lost.'
        Assert-FullDecode $rec.RecoveryOutputPath
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $rec = New-Recorder $existing $true
    try {
        $rec.Start($null,$null)
        $rec.UpdateLatestFrame($bitmap)
        Wait-Frames $rec 3
        $rec.StopAsync(10000).GetAwaiter().GetResult() | Out-Null
        Assert-True ((Get-FileHash -LiteralPath $existing).Hash -ceq $identity) 'Automatic collision overwrote original.'
        Assert-True ($rec.PublishedOutputPath -ne $existing -and (Test-Path -LiteralPath $rec.PublishedOutputPath)) 'Automatic collision lost the alternate path.'
        Assert-FullDecode $rec.PublishedOutputPath
        Assert-NoStaging
    } finally { $rec.Dispose() }
    $drain = Join-Path $root 'slow-progressing-drain.mp4'
    $rec = New-Recorder $drain
    try {
        $rec.Start($null,$null)
        $inputField.SetValue($rec,[SlowDrainStream]::new($inputField.GetValue($rec),(33*31*4)))
        $rec.UpdateLatestFrame($bitmap)
        Start-Sleep -Milliseconds 1400
        $clock=[Diagnostics.Stopwatch]::StartNew()
        $rec.StopAsync(10000).GetAwaiter().GetResult() | Out-Null
        Assert-True ($clock.Elapsed.TotalSeconds -gt 2 -and $clock.Elapsed.TotalSeconds -lt 10) 'Progressing drain fixture did not exercise the previous two-second cutoff.'
        Assert-True ((Test-Path -LiteralPath $drain) -and $frameCounter.GetValue($rec) -eq $recorderType.GetField('_stopTarget',$flags).GetValue($rec)) 'Progressing drain lost frozen frames.'
        Assert-FullDecode $drain
        Assert-NoStaging
    } finally { $rec.Dispose() }
    # A real WinForms preview schedules finalization, closes, and the application-level wait
    # still owns it beyond the previous four-second deadline.
    $shutdown = Join-Path $root 'shutdown.mp4'
    $rec = New-Recorder $shutdown
    $windowType = $assembly.GetType('Kiritori.Views.LiveCapture.LivePreviewWindow',$true)
    $window = [Activator]::CreateInstance($windowType)
    try {
        $rec.Start($null,$null)
        $rec.UpdateLatestFrame($bitmap)
        Wait-Frames $rec 3
        $inputField.SetValue($rec,[SlowCloseStream]::new($inputField.GetValue($rec)))
        $windowType.GetMethod('StopRecorderInBackground',$flags).Invoke($window,[object[]]@($rec,$false)) | Out-Null
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $window.Close()
        $window.Dispose()
        Assert-True ($sw.Elapsed.TotalSeconds -lt 4) 'Preview close blocked waiting for the background finalizer.'
        $windowType.GetMethod('WaitForAllRecorderStopsOnExit',[Reflection.BindingFlags]'Static,NonPublic').Invoke($null,[object[]]@([int]25000)) | Out-Null
        Assert-True ($sw.Elapsed.TotalSeconds -ge 4.5 -and (Test-Path -LiteralPath $shutdown)) 'Shutdown did not retain the delayed finalizer.'
        Assert-NoStaging
    } finally { $rec.Dispose(); $window.Dispose() }
    # Exercise the real recording menu on a hidden form. A deliberately slow probe
    # must return control immediately and be cancellable before any recorder starts.
    $slow = Join-Path $root 'slow-ffmpeg-probe.exe'
    $stubSource = 'using System; using System.Threading; public static class SlowFfmpegProbe { public static int Main(string[] args) { Thread.Sleep(2500); Console.WriteLine("ffmpeg version synthetic"); return 0; } }'
    Add-Type -TypeDefinition $stubSource -OutputAssembly $slow -OutputType ConsoleApplication
    $settingsType = $assembly.GetType('Kiritori.Properties.Settings',$true)
    $settings = $settingsType.GetProperty('Default',[Reflection.BindingFlags]'Static,Public,NonPublic').GetValue($null)
    $original = $settings.FfmpegPath
    $window = [Activator]::CreateInstance($windowType)
    try {
        $null = $window.Handle
        Assert-True (!$window.Visible) 'Recording probe unexpectedly showed a window.'
        $settings.FfmpegPath = $slow
        $menu = $windowType.GetField('_miRecording',$flags).GetValue($window)
        $pendingField = $windowType.GetField('_mp4StartCts',$flags)
        $recField = $windowType.GetField('_rec',$flags)
        $sw = [Diagnostics.Stopwatch]::StartNew()
        $menu.Checked = $true
        Assert-True ($sw.Elapsed.TotalSeconds -lt 1.5 -and $null -ne $pendingField.GetValue($window)) 'Recording menu blocked on validation.'
        Start-Sleep -Milliseconds 150
        $menu.Checked = $false
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ($null -ne $pendingField.GetValue($window) -and $clock.Elapsed.TotalSeconds -lt 6) {
            [Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 25
        }
        Assert-True ($null -eq $pendingField.GetValue($window) -and $null -eq $recField.GetValue($window) -and !$menu.Checked) 'Cancel during validation started a recorder or kept UI busy.'
    } finally {
        $settings.FfmpegPath = $original
        $window.Close()
        $window.Dispose()
    }
    Write-Output 'PASS: actual recorder odd-size H.264 decode, shared stop result, early encoder failure and zero-exit before EOF, zero frames, partial raw frame, stalled child and bounded pipe close, existing output preservation, delayed preview/shutdown completion, responsive cancelled menu validation, no partial cleanup leaks.'
} finally { $bitmap.Dispose() }
