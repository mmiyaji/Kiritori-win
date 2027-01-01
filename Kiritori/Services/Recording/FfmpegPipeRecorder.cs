using Kiritori.Helpers;
using Kiritori.Services.Logging;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Kiritori.Services.Recording
{
    internal sealed class FfmpegPipeOptions
    {
        public string OutputPath;    // 例: @"C:\temp\out.mp4"
        public bool AllowAlternateOutputPath; // only automatic filenames may be changed to avoid a collision
        public int Width;
        public int Height;
        public int Fps = 30;
        public OutputKind Kind = OutputKind.Mp4;
        public string FfmpegPath = "ffmpeg"; // PATH or 同梱相対パス
    }

    internal sealed class FfmpegPipeRecorder : IDisposable
    {
        public FfmpegPipeOptions Options { get; }
        public string PublishedOutputPath { get; private set; }
        public string RecoveryOutputPath { get; private set; }
        private Process _proc;
        private Stream _stdin;
        private byte[] _lineBuf; // 1ラインぶん (Width * 4)
        private volatile bool _started;
        private readonly object _sync = new object();
        private Task _stderrTask;
        private Task _stopTask;
        private string _temporaryOutput;
        private string _finalOutput;
        private volatile bool _unexpectedExit;
        private volatile bool _inputEofIssued;
        private Exception _writerFailure;
        private int _faultRaised;
        public event Action<FfmpegPipeRecorder> Faulted;
        private volatile bool _disposed;
        private volatile int _state; // 0=Stopped,1=Starting,2=Running,3=Stopping
        private EventHandler _onExited; // 解除のため保持

        // CFR ワーカー（あなたの環境に既にあればそのまま使われます）
        private volatile bool _run;
        private Thread _worker;          // 既存実装があればそのまま
        private Bitmap _latest;          // 既存実装があればそのまま
        private readonly object _frameLock = new object();
        // The CFR timeline begins at the first accepted frame, not process startup.
        // Keep that seed even if a faster producer updates the replaceable latest slot.
        private Bitmap _seed;
        private long _seedTimestamp = -1;
        private long _latestTimestamp = -1;
        private Bitmap _pending; // oldest pending slot, guarded against continuous producer replacement
        private long _pendingTimestamp = -1;
        private long _stopTarget = -1; // under _frameLock, immutable once stop starts
        private long _writeStarted = -1;
        private System.Threading.Timer _writeWatchdog;
        private const int MaxLagSeconds = 2;
        private readonly System.Text.StringBuilder _stderrBuf = new System.Text.StringBuilder(8192);
        private const int _stderrMax = 32768;
        public int GracefulExitTimeoutMs = 15000;

        // 進捗ログ用
        private int _writtenFrames;
        private readonly Stopwatch _sinceStart = new Stopwatch();
        

        public FfmpegPipeRecorder(FfmpegPipeOptions opt)
        {
            Options = opt ?? throw new ArgumentNullException(nameof(opt));
            if (Options.Width <= 0 || Options.Height <= 0) throw new ArgumentException("invalid size");
            if (Options.Fps <= 0 || Options.Fps > 240) throw new ArgumentException("invalid fps");
            _lineBuf = new byte[Options.Width * 4];
        }

        // -----------------------------------------
        // Start: プロセス起動＋CFRワーカー開始＋Exitedハンドラ登録
        // -----------------------------------------
        public void Start(string ffmpegPath = null, string arguments = null)
        {
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(FfmpegPipeRecorder));
                if (_state == 2 || _state == 1) return;
                if (_state == 3 || _stopTask != null) throw new InvalidOperationException("Recorder has already stopped.");
                _state = 1;
                Process proc = null;
                try
                {
                    var exe = ResolveFfmpegPath(string.IsNullOrWhiteSpace(ffmpegPath) ? Options.FfmpegPath : ffmpegPath);
                    if (string.IsNullOrWhiteSpace(exe) || !Path.IsPathRooted(exe) || !File.Exists(exe))
                        throw new FileNotFoundException("ffmpeg.exe not found.", exe);

                    _finalOutput = Path.GetFullPath(Options.OutputPath);
                    var dir = Path.GetDirectoryName(_finalOutput);
                    Directory.CreateDirectory(dir);
                    // Never expose an incomplete stream under the final name or overwrite an existing recording.
                    _temporaryOutput = Path.Combine(dir, ".kiritori-recording-" + Guid.NewGuid().ToString("N") + Path.GetExtension(_finalOutput));
                    var args = string.IsNullOrWhiteSpace(arguments) ? BuildArgs(Options, _temporaryOutput) : arguments;
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardError = true,
                        RedirectStandardOutput = false,
                        WorkingDirectory = Path.GetDirectoryName(exe)
                    };
                    psi.EnvironmentVariables["PATH"] = Path.GetDirectoryName(exe) + ";" + psi.EnvironmentVariables["PATH"];
                    proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    _onExited = OnProcessExited;
                    proc.Exited += _onExited;
                    if (!BinaryProcessInput.Start(proc)) throw new InvalidOperationException("Failed to start ffmpeg.");
                    _proc = proc;
                    _stdin = proc.StandardInput.BaseStream;
                    _stderrTask = Task.Run(() => DrainStderr(proc));
                    _writtenFrames = 0;
                    _seedTimestamp = -1;
                    _latestTimestamp = -1;
                    _pendingTimestamp = -1;
                    _stopTarget = -1;
                    Interlocked.Exchange(ref _writeStarted, -1);
                    _sinceStart.Restart();
                    _unexpectedExit = false;
                    _inputEofIssued = false;
                    _started = true;
                    _run = true;
                    _state = 2;
                    _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "FfmpegPipeRecorder.Worker" };
                    _worker.Start();
                    _writeWatchdog = new System.Threading.Timer(CheckWriteWatchdog, null, 250, 250);
                    Log.Debug($"REC Start: {exe} {args}", "REC");
                }
                catch
                {
                    _run = false;
                    _started = false;
                    _writeWatchdog?.Dispose(); _writeWatchdog = null;
                    if (proc != null && _onExited != null) proc.Exited -= _onExited;
                    SafeKillAndDispose(proc);
                    _onExited = null;
                    _stdin = null;
                    _proc = null;
                    _state = 0;
                    DeleteTemporaryOutput();
                    throw;
                }
            }
        }

        private static string ResolveFfmpegPath(string hint)
        {
            // Production callers pass the path validated by FfmpegLocator; probes may supply a verified executable.
            if (!string.IsNullOrWhiteSpace(hint) && Path.IsPathRooted(hint) && File.Exists(hint))
                return Path.GetFullPath(hint);
            return FfmpegLocator.Resolve(autoInstall: false);
        }

        // -----------------------------------------
        // Stop: 正常停止（CFRワーカー停止 → EOF → 待機）
        // -----------------------------------------
        public Task StopAsync(int waitExitMs = 2000)
        {
            lock (_sync)
            {
                // Concurrent stop/dispose callers observe the same outcome.
                if (_stopTask != null) return _stopTask;
                if (_state == 0) return Task.CompletedTask;
                lock (_frameLock)
                {
                    _state = 3;
                    _started = false;
                    _stopTarget = _seedTimestamp < 0 ? 0 : TargetFrameCount(
                        Stopwatch.GetTimestamp() - _seedTimestamp, Options.Fps, Stopwatch.Frequency);
                    _run = false;
                    Monitor.PulseAll(_frameLock);
                }
                return _stopTask = Task.Run(() => StopCore(Math.Max(1, waitExitMs)));
            }
        }

        private void StopCore(int waitExitMs)
        {
            var proc = _proc;
            var stdin = _stdin;
            Task inputClose = null;
            bool success = false;
            bool completeMedia = false;
            try
            {
                if (proc == null) throw new IOException("FFmpeg process did not start.");
                // The writer watchdog rejects any stalled individual write. A progressing
                // worker may need more than its running two-second lag allowance to
                // drain a frozen backlog, so give finalization a separate bound.
                var worker = _worker;
                if (worker != null)
                {
                    var drain = Stopwatch.StartNew();
                    while (!worker.Join(50))
                    {
                        // A timed-out write or premature exit is terminal;
                        // do not spend the remaining healthy-drain allowance
                        // waiting on an already failed native pipe.
                        if (_writerFailure == null && !_unexpectedExit && drain.ElapsedMilliseconds < 5000)
                            continue;
                        try { proc.Kill(); } catch { }
                        worker.Join(500);
                        throw new IOException("FFmpeg stopped consuming video frames.", _writerFailure);
                    }
                }
                // The stop target is frozen before joining. No partial timeline
                // is a successful recording, even if FFmpeg can finalize it.
                if (_writerFailure != null) throw new IOException("Could not complete the recording timeline.", _writerFailure);
                if (_stopTarget <= 0 || _writtenFrames != _stopTarget)
                    throw new IOException($"Incomplete recording timeline ({_writtenFrames}/{_stopTarget} frames).");
                // The buffered pipe's close can block while flushing. Bound EOF and child exit
                // under the same deadline, killing a non-reading child to release the pipe.
                var deadline = Stopwatch.StartNew();
                inputClose = Task.Factory.StartNew(() =>
                {
                    try
                    {
                        if (proc.HasExited) throw new IOException("FFmpeg exited before the recording was finalized.");
                        _inputEofIssued = true;
                        if (proc.HasExited) throw new IOException("FFmpeg exited before the recording was finalized.");
                    }
                    finally { stdin?.Dispose(); }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                if (!inputClose.Wait(waitExitMs))
                {
                    try { proc.Kill(); } catch { }
                    throw new IOException("FFmpeg did not finish consuming the input pipe in time.");
                }
                var remaining = Math.Max(1, waitExitMs - (int)Math.Min(int.MaxValue, deadline.ElapsedMilliseconds));
                if (!proc.WaitForExit(remaining))
                {
                    try { proc.Kill(); } catch { }
                    proc.WaitForExit(1000);
                    throw new IOException("FFmpeg did not finish the recording in time.");
                }
                if (_stderrTask != null && !_stderrTask.Wait(1000))
                    throw new IOException("FFmpeg output did not finish.");
                if (_writerFailure != null) throw new IOException("Could not write a complete video frame.", _writerFailure);
                if (_unexpectedExit || proc.ExitCode != 0 || _writtenFrames == 0 ||
                    !File.Exists(_temporaryOutput) || new FileInfo(_temporaryOutput).Length == 0)
                    throw new IOException("FFmpeg did not complete the recording (exit " + proc.ExitCode + ").");

                // A competing recording or pre-existing file must never be clobbered.
                completeMedia = true;
                PublishedOutputPath = PublishCompletedOutput(_temporaryOutput, _finalOutput, Options.AllowAlternateOutputPath);
                success = true;
            }
            catch (Exception ex)
            {
                string diagnostics;
                lock (_stderrBuf) diagnostics = _stderrBuf.ToString();
                Log.Error("REC failed: " + ex.Message + " " + diagnostics, "REC");
                throw;
            }
            finally
            {
                _writeWatchdog?.Dispose(); _writeWatchdog = null;
                if (proc != null && _onExited != null) proc.Exited -= _onExited;
                SafeKillAndDispose(proc);
                _worker?.Join(1000);
                // Never close the same stream twice concurrently. A timed-out closer is
                // observed after the child is killed; do not let cleanup hold shutdown forever.
                if (inputClose == null && stdin != null)
                    inputClose = Task.Factory.StartNew(() => stdin.Dispose(), CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default);
                if (inputClose != null)
                {
                    try { inputClose.Wait(1000); }
                    catch (AggregateException ex) { Log.Warn("REC input cleanup: " + ex.GetBaseException().Message, "REC"); }
                    if (!inputClose.IsCompleted)
                        inputClose.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                }
                if (!success && completeMedia)
                {
                    // An encoder-successful asset must never be destroyed simply
                    // because its final name could not be published.
                    RecoveryOutputPath = RecoverCompletedOutput(_temporaryOutput, _finalOutput);
                    Log.Warn("REC complete media recovered at: " + RecoveryOutputPath, "REC");
                }
                else if (!success) DeleteTemporaryOutput();
                lock (_sync)
                {
                    _worker = null;
                    _stdin = null;
                    _proc = null;
                    _onExited = null;
                    Faulted = null;
                    _state = 0;
                }
                Log.Debug($"REC Stopped: success={success}, frames={_writtenFrames}, elapsed={_sinceStart.Elapsed.TotalSeconds:F1}s", "REC");
            }
        }

        private void OnProcessExited(object sender, EventArgs e)
        {
            // Do not discard the Process/exit code. StopCore owns cleanup and finalization.
            lock (_sync)
            {
                if (_state == 3)
                {
                    if (!_inputEofIssued) _unexpectedExit = true;
                    return;
                }
                if (_state != 2) return;
                _unexpectedExit = true;
                _run = false;
                _started = false;
            }
            RaiseFault();
        }

        private void RecordWriterFault(Exception failure)
        {
            Interlocked.CompareExchange(ref _writerFailure, failure, null);
            _run = false;
            _started = false;
            if (_state == 2) RaiseFault();
        }

        private void RaiseFault()
        {
            if (Interlocked.Exchange(ref _faultRaised, 1) != 0) return;
            try { Faulted?.Invoke(this); }
            catch (Exception ex) { Log.Warn("REC failure notification: " + ex.Message, "REC"); }
        }

        private void DrainStderr(Process p)
        {
            try
            {
                var r = p.StandardError;
                var buf = new char[1024];
                int n;
                while ((n = r.Read(buf, 0, buf.Length)) > 0)
                {
                    lock (_stderrBuf)
                    {
                        _stderrBuf.Append(buf, 0, n);
                        if (_stderrBuf.Length > _stderrMax) _stderrBuf.Remove(0, _stderrBuf.Length - _stderrMax);
                    }
                }
            }
            catch { /* process may have been cancelled or terminated */ }
        }

        internal static string PublishCompletedOutput(string completed, string requested, bool allowAlternate)
        {
            string dir = Path.GetDirectoryName(requested);
            string stem = Path.GetFileNameWithoutExtension(requested);
            string extension = Path.GetExtension(requested);
            for (int i = 1; i <= (allowAlternate ? 1000 : 1); i++)
            {
                string candidate = i == 1 ? requested : Path.Combine(dir, $"{stem}_{i}{extension}");
                try { File.Move(completed, candidate); return candidate; }
                catch (IOException) when (allowAlternate && File.Exists(candidate)) { }
            }
            throw new IOException("Could not reserve a recording filename.");
        }

        private static string RecoverCompletedOutput(string completed, string requested)
        {
            // A visible unique sibling is useful when explicit destination
            // collision / publication failure prevented the original rename.
            // If even this move fails, retain the original staging file.
            try
            {
                if (!File.Exists(completed)) return null;
                string candidate = Path.Combine(Path.GetDirectoryName(requested),
                    Path.GetFileNameWithoutExtension(requested) + ".recovered-" + Guid.NewGuid().ToString("N") + Path.GetExtension(requested));
                File.Move(completed, candidate);
                return candidate;
            }
            catch { return File.Exists(completed) ? completed : null; }
        }

        private void DeleteTemporaryOutput()
        {
            try { if (_temporaryOutput != null && File.Exists(_temporaryOutput)) File.Delete(_temporaryOutput); }
            catch (Exception ex) { Log.Warn("REC temporary output cleanup: " + ex.Message, "REC"); }
        }

        // -----------------------------------------
        // 補助: 安全に破棄
        // -----------------------------------------
        private static void SafeKillAndDispose(Process p)
        {
            if (p == null) return;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(1000); } } catch { /* ignore */ }
            try { p.Dispose(); } catch { /* ignore */ }
        }

        // A frame covers one CFR slot. The first seed always has one slot;
        // exact boundary times do not invent an additional trailing frame.
        internal static long TargetFrameCount(long elapsedTicks, int fps, long frequency)
        {
            if (fps <= 0 || frequency <= 0) throw new ArgumentOutOfRangeException();
            return Math.Max(1L, checked((long)Math.Ceiling((decimal)Math.Max(0, elapsedTicks) * fps / frequency)));
        }

        private static long SlotOffsetTicks(long slot, int fps, long frequency) =>
            checked((long)Math.Floor((decimal)slot * frequency / fps));

        private void CheckWriteWatchdog(object ignored)
        {
            // Only an active recorder's own child is eligible for cancellation.
            Process child = null;
            bool notifyRunning = false;
            lock (_sync)
            {
                long began = Interlocked.Read(ref _writeStarted);
                // Stop freezes the timeline but can still drain accepted CFR
                // slots. Keep the per-write watchdog armed during that drain.
                if ((_state != 2 && _state != 3) || began < 0 ||
                    Stopwatch.GetTimestamp() - began < MaxLagSeconds * Stopwatch.Frequency) return;
                // Claim this very write. A completed or newer write must not
                // be killed on the basis of a stale timer observation.
                if (Interlocked.CompareExchange(ref _writeStarted, -2L, began) != began) return;
                notifyRunning = _state == 2;
                Interlocked.CompareExchange(ref _writerFailure,
                    new IOException("FFmpeg stopped consuming video frames."), null);
                _run = false;
                _started = false;
                child = _proc;
            }
            try { if (child != null && !child.HasExited) child.Kill(); } catch { }
            if (notifyRunning) RaiseFault();
        }

        private void WorkerLoop()
        {
            Bitmap lastSent = null;
            try
            {
                for (;;)
                {
                    lock (_frameLock)
                    {
                        if (_writerFailure != null || _unexpectedExit) break;
                        bool stopping = _stopTarget >= 0;
                        if (!_run && !stopping) break;
                        if (_seedTimestamp < 0)
                        {
                            if (stopping) break;
                            Monitor.Wait(_frameLock, 100);
                            continue;
                        }
                        long elapsed = Math.Max(0, Stopwatch.GetTimestamp() - _seedTimestamp);
                        long target = stopping ? _stopTarget : TargetFrameCount(elapsed, Options.Fps, Stopwatch.Frequency);
                        if (target > int.MaxValue)
                            throw new IOException("Recording exceeded the supported frame count.");
                        long missing = target - _writtenFrames;
                        if (missing <= 0)
                        {
                            if (stopping) break;
                            long waitTicks = Math.Max(0, SlotOffsetTicks(_writtenFrames, Options.Fps, Stopwatch.Frequency) - elapsed);
                            int waitMs = Math.Max(1, (int)Math.Min(100, Math.Ceiling(waitTicks * 1000.0 / Stopwatch.Frequency)));
                            Monitor.Wait(_frameLock, waitMs);
                            continue;
                        }
                        if (missing > Math.Max(4L, MaxLagSeconds * (long)Options.Fps))
                            throw new IOException("FFmpeg cannot keep up with the selected recording FPS.");

                        long due = _seedTimestamp + SlotOffsetTicks(_writtenFrames, Options.Fps, Stopwatch.Frequency);
                        if (lastSent == null)
                        {
                            lastSent = _seed;
                            _seed = null;
                        }
                        else if (_latest != null && _latestTimestamp <= due)
                        {
                            var previous = lastSent;
                            lastSent = _latest;
                            _latest = null;
                            _pending?.Dispose(); _pending = null;
                            previous.Dispose();
                        }
                        else if (_pending != null && _pendingTimestamp <= due)
                        {
                            var previous = lastSent;
                            lastSent = _pending;
                            _pending = _latest;
                            _pendingTimestamp = _latestTimestamp;
                            _latest = null;
                            previous.Dispose();
                        }
                    }

                    // Hold the last visible sample for missing slots. A newer
                    // sample can only replace it at or after its own timestamp.
                    if (lastSent == null)
                        throw new IOException("Recording seed was not available.");
                    Interlocked.Exchange(ref _writeStarted, Stopwatch.GetTimestamp());
                    try
                    {
                        if (!TryWriteFrame(lastSent))
                            throw new IOException("FFmpeg frame write failed.");
                    }
                    finally { Interlocked.Exchange(ref _writeStarted, -1); }
                }
            }
            catch (Exception ex) { RecordWriterFault(ex); }
            finally
            {
                lastSent?.Dispose();
                lock (_frameLock)
                {
                    _seed?.Dispose(); _seed = null;
                    _pending?.Dispose(); _pending = null;
                    _latest?.Dispose(); _latest = null;
                }
            }
        }

        private static string BuildArgs(FfmpegPipeOptions o, string outputPath)
        {
            // 受け：raw BGRA、サイズ＆フレームレート固定
            var commonIn = $"-nostdin -xerror -protocol_whitelist file,pipe -f rawvideo -pix_fmt bgra -s {o.Width}x{o.Height} -r {o.Fps} -i pipe:0 -an";

            if (o.Kind == OutputKind.Mp4)
            {
                // 低レイテンシ寄り、再生互換性の高い yuv420p、FastStart
                // yuv420p requires even dimensions. Keep the raw input size identical to the captured bitmap.
                string pad = (o.Width % 2 != 0 || o.Height % 2 != 0)
                    ? " -vf pad=ceil(iw/2)*2:ceil(ih/2)*2"
                    : "";
                return $"{commonIn}{pad} -r {o.Fps} -c:v libx264 -preset veryfast -tune zerolatency -pix_fmt yuv420p -movflags +faststart -y \"{outputPath}\"";
            }
            else // GIF
            {
                // パレット生成＋適用。入力は固定FPS想定
                // 注意: GIFは重いのでFPSは15程度を推奨（出力側でfpsフィルタ）
                // 例: 入力r=30のまま受けて、出力で fps=15 に落とす
                return $"{commonIn} -vf \"fps={Math.Min(15, o.Fps)},split[s0][s1];[s0]palettegen=stats_mode=diff[p];[s1][p]paletteuse=new=1\" -y \"{outputPath}\"";
            }
        }

        /// <summary>到着フレームを差し替える（CFR ワーカー使用時）。</summary>
        public void UpdateLatestFrame(Bitmap src)
        {
            if (!_started || src == null) return;
            if (src.Width != Options.Width || src.Height != Options.Height)
            {
                Log.Debug($"UpdateLatestFrame: size mismatch src={src.Width}x{src.Height} != rec={Options.Width}x{Options.Height}", "REC");
                return;
            }
            var clone = new Bitmap(src);
            lock (_frameLock)
            {
                // Stop may have completed while the producer was copying this frame.
                // Never publish a bitmap after the worker's final cleanup.
                if (!_started || !_run || _disposed || _state != 2)
                {
                    clone.Dispose();
                    return;
                }
                long timestamp = Stopwatch.GetTimestamp();
                if (_seedTimestamp < 0)
                {
                    _seed = clone;
                    _seedTimestamp = timestamp;
                    Monitor.PulseAll(_frameLock);
                }
                else
                {
                    // Preserve one oldest pending slot and one newest sample.
                    if (_pending == null ||
                        TargetFrameCount(_pendingTimestamp - _seedTimestamp, Options.Fps, Stopwatch.Frequency) ==
                        TargetFrameCount(timestamp - _seedTimestamp, Options.Fps, Stopwatch.Frequency))
                    {
                        _pending?.Dispose();
                        _pending = clone;
                        _pendingTimestamp = timestamp;
                    }
                    else
                    {
                        _latest?.Dispose();
                        _latest = clone;
                        _latestTimestamp = timestamp;
                    }
                }
            }
        }

        /// <summary>1フレーム書き込み（ワーカー未使用時に直接呼ぶ）。失敗時は false を返す。</summary>
        private bool TryWriteFrame(Bitmap src)
        {
            // _started かつ _stdin が有効であること
            var stdin = _stdin; // ローカルスナップショットで競合回避
            // Stop drains the already frozen timeline; producers are stopped but stdin stays valid.
            if (stdin == null || _writerFailure != null || _unexpectedExit) return false;

            try { if (_proc?.HasExited == true) return false; } catch (InvalidOperationException ex) { if (_run) RecordWriterFault(ex); return false; }
            if (src == null) return false;
            if (src.Width != Options.Width || src.Height != Options.Height) return false;

            BitmapData bd = null;
            bool written = false;
            try
            {
                bd = src.LockBits(new Rectangle(0, 0, src.Width, src.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);

                int lineBytes = Options.Width * 4;
                int stride = bd.Stride;
                IntPtr scan0 = bd.Scan0;

                unsafe
                {
                    byte* pBase = (byte*)scan0.ToPointer();
                    if (stride > 0)
                    {
                        for (int y = 0; y < Options.Height; y++)
                        {
                            Marshal.Copy(new IntPtr(pBase + y * stride), _lineBuf, 0, lineBytes);
                            stdin.Write(_lineBuf, 0, lineBytes);
                        }
                    }
                    else
                    {
                        byte* pRow0 = pBase + (Options.Height - 1) * (-stride);
                        for (int y = 0; y < Options.Height; y++)
                        {
                            Marshal.Copy(new IntPtr(pRow0 + y * (-stride)), _lineBuf, 0, lineBytes);
                            stdin.Write(_lineBuf, 0, lineBytes);
                        }
                    }
                }

                _writtenFrames++;
                if ((_writtenFrames % 120) == 0)
                    Log.Debug($"wrote {_writtenFrames} frames, elapsed={_sinceStart.Elapsed.TotalSeconds:F1}s", "REC");

                written = true;
            }
            catch (Exception ex) { RecordWriterFault(ex); }
            finally
            {
                try { if (bd != null) src.UnlockBits(bd); }
                catch (Exception ex) { RecordWriterFault(ex); written = false; }
            }
            return written;
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (_state == 0) return;
            }

            try
            {
                if (SynchronizationContext.Current != null)
                {
                    Task.Run(async () =>
                    {
                        try { await StopAsync(GracefulExitTimeoutMs).ConfigureAwait(false); } catch { /* ignore */ }
                    });
                    return;
                }

                StopAsync(GracefulExitTimeoutMs).GetAwaiter().GetResult();
            }
            catch { /* ignore */ }
        }
    }
}
