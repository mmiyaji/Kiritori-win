using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;
using Kiritori.Helpers;
using Kiritori.Services.Logging;
using Kiritori.Services.Recording;
using System.Threading.Tasks;

namespace Kiritori.Views.LiveCapture
{
    public partial class LivePreviewWindow
    {
        private readonly object _captureControlSync = new object();
        private int _backendGeneration;
        private Action<LiveCaptureFrameEventArgs> _backendFrameHandler;
        private Action<Exception> _backendFailureHandler;
        private CaptureSourceIdentity _selectedSourceIdentity;
        private volatile bool _sourceChanged;
        private bool _captureUnavailable;
        private volatile bool _previewActive;
        private volatile bool _needsFreshPreviewFrame;
        private readonly FrameRateDeadline _previewDeadline = new FrameRateDeadline(Stopwatch.Frequency);
        private readonly FrameRateDeadline _mp4InputDeadline = new FrameRateDeadline(Stopwatch.Frequency);
        private readonly object _mp4InputSync = new object();
        private Bitmap _mp4TrailingBuffer;
        private FfmpegPipeRecorder _mp4TrailingRecorder;
        private LiveCaptureBackend _mp4TrailingBackend;
        private int _mp4TrailingGeneration, _mp4TrailingMosaic;
        private LiveFrameEffect _mp4TrailingEffect;
        private System.Threading.Timer _mp4TrailingTimer;
        private System.Windows.Forms.Timer _frameStatsTimer;
        private long _frameStatsTimestamp, _frameSequence, _paintedSequence, _validatedFrameSequence;
        private int _validatedBackendGeneration = -1;
        private long _validatedProducerSequence;
        private readonly object _previewPresentationSync = new object();
        private Bitmap _pendingPreviewFrame;
        private LiveCaptureBackend _pendingPreviewBackend;
        private int _pendingPreviewGeneration;
        private long _pendingPreviewSourceSequence;
        private System.Threading.Timer _pendingPreviewTimer;

        private void UpdatePreviewActivity()
        {
            // Called by UI events only; capture threads read this snapshot.
            bool active = !_paused && !_sourceChanged && Visible && WindowState != FormWindowState.Minimized;
            if (_previewActive != active)
            {
                if (!active) _needsFreshPreviewFrame = true;
                _previewActive = active;
                _previewDeadline?.Reset();
                Interlocked.Exchange(ref _adaptiveSkipStreak, 0);
                if (active)
                {
                    lock (_previewPresentationSync) SchedulePendingPreviewLocked();
                }
            }
            UpdateDirectPreviewActivity(active);
            ApplyEffectiveBackendFps();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_captureControlSync != null) UpdatePreviewActivity();
        }

        private bool ShouldIdleThrottle() => !_previewActive;

        private int GetProducerDemand()
        {
            var recorder = Interlocked.CompareExchange(ref _rec, null, null);
            int mp4 = recorder?.Options?.Fps ?? 0;
            int gif;
            lock (_gifSync)
                gif = _gifQueue != null && !_gifQueue.IsAddingCompleted ? (_gifOpt?.GifFps ?? 10) : 0;
            return LiveFrameDemand.ProducerFps(_maxFps, _previewActive,
                _policy == RenderPolicy.AdaptiveHashThrottle &&
                Volatile.Read(ref _adaptiveSkipStreak) >= AdaptiveThrottleAfterSkips, mp4, gif);
        }

        private void ApplyEffectiveBackendFps()
        {
            if (_captureControlSync == null || _gifSync == null) return;
            lock (_captureControlSync) SetBackendFps(GetProducerDemand());
        }

        private void SetBackendFps(int fps)
        {
            lock (_captureControlSync)
            {
                var backend = _backend;
                if (backend == null || _effectiveBackendFps == fps) return;
                backend.MaxFps = fps;
                _effectiveBackendFps = fps;
                _previewDeadline.Reset();
                _mp4InputDeadline.Reset();
                _gifInputDeadline.Reset();
                Log.Info($"BackendFpsChanged: Backend={_effectiveCaptureBackend}, BackendFps={fps}, IdleThrottle={ShouldIdleThrottle()}, Policy={_policy}, AdaptiveSkipStreak={_adaptiveSkipStreak}", "LivePreview");
            }
        }

        private void RestoreBackendFps()
        {
            Interlocked.Exchange(ref _adaptiveSkipStreak, 0);
            _previewDeadline.Reset();
            ApplyEffectiveBackendFps();
        }

        private void UpdateAdaptiveThrottle(bool skipped)
        {
            if (_policy != RenderPolicy.AdaptiveHashThrottle || !skipped)
                Interlocked.Exchange(ref _adaptiveSkipStreak, 0);
            else
            {
                // Saturate at the only meaningful threshold.
                int old;
                do
                {
                    old = Volatile.Read(ref _adaptiveSkipStreak);
                    if (old >= AdaptiveThrottleAfterSkips) break;
                } while (Interlocked.CompareExchange(ref _adaptiveSkipStreak, old + 1, old) != old);
            }
            ApplyEffectiveBackendFps();
        }

        private bool IsCurrentBackend(LiveCaptureBackend backend, int generation)
            => !_privacyFailure && !_sourceChanged && Volatile.Read(ref _closing) == 0 &&
                generation == Volatile.Read(ref _backendGeneration) &&
                ReferenceEquals(backend, _backend);

        private void AttachBackend(LiveCaptureBackend backend, string name)
        {
            if (_selectedSourceIdentity == null || !_selectedSourceIdentity.Matches(PhysicalCaptureRect))
                throw new CaptureSourceChangedException();
            lock (_captureControlSync)
            {
                int demand = GetProducerDemand();
                int generation = Interlocked.Increment(ref _backendGeneration);
                _backend = backend;
                _effectiveCaptureBackend = name;
                _effectiveBackendFps = demand;
                backend.MaxFps = demand;
                _backendFrameHandler = frame => OnFrameArrivedCore(frame, backend, generation);
                _backendFailureHandler = error => QueueBackendFailure(backend, generation, error);
                backend.FrameArrived += _backendFrameHandler;
                if (backend is WindowsGraphicsCaptureBackend gpu)
                {
                    gpu.CaptureFailed += _backendFailureHandler;
                    SubscribeDirectPreview(gpu, generation);
                }
                if (backend is GdiCaptureBackend gdi) gdi.CaptureFailed += _backendFailureHandler;
            }
            _previewDeadline.Reset();
            try
            {
                backend.Start();
                // Protect the transition from a changed source between the
                // original selection and backend initialization.
                if (!_selectedSourceIdentity.Matches(PhysicalCaptureRect))
                    throw new CaptureSourceChangedException();
                Log.Info("LivePreview capture backend started: " + name, "LivePreview");
            }
            catch
            {
                StopCaptureBackend();
                throw;
            }
        }

        // One trailing preview frame is retained when a faster producer is
        // sampled. In event-driven WGC a final changed source frame may be
        // followed by no event at all, so its paint needs its own deadline.
        private void OfferPreviewFrame(Bitmap frame, bool ownsIncoming, LiveCaptureBackend backend, int generation,
            long sourceSequence, ref bool consumed)
        {
            lock (_previewPresentationSync)
            {
                if (_privacyFailure || Volatile.Read(ref _closing) != 0 || _sourceChanged ||
                    (backend != null && !IsCurrentBackend(backend, generation))) return;
                bool startup = !_shownOnce && !_firstFrameReady && !_paused;
                if (_paused || (backend != null && !_previewActive && !startup))
                {
                    // Remember last observed WGC pixels while paused/hidden,
                    // but never modify the frozen displayed preview.
                    if (backend is WindowsGraphicsCaptureBackend)
                        StorePendingPreviewLocked(frame, ownsIncoming, backend, generation, sourceSequence, ref consumed);
                    return;
                }
                if (backend != null && NeedsPreviewSlot() &&
                    !_previewDeadline.TryTake(Stopwatch.GetTimestamp(), _maxFps))
                {
                    StorePendingPreviewLocked(frame, ownsIncoming, backend, generation, sourceSequence, ref consumed);
                    SchedulePendingPreviewLocked();
                    return;
                }
                ClearPendingPreviewLocked();
                PresentPreviewFrameLocked(frame, ownsIncoming, backend, generation, sourceSequence, startup, ref consumed);
            }
        }

        private bool NeedsPreviewSlot() => LiveFrameDemand.NeedsPreviewSampling(_maxFps, _effectiveBackendFps);

        private void StorePendingPreviewLocked(Bitmap frame, bool ownsIncoming, LiveCaptureBackend backend,
            int generation, long sourceSequence, ref bool consumed)
        {
            Bitmap replacement = ownsIncoming ? frame : (Bitmap)frame.Clone();
            ClearPendingPreviewLocked();
            _pendingPreviewFrame = replacement;
            _pendingPreviewBackend = backend;
            _pendingPreviewGeneration = generation;
            _pendingPreviewSourceSequence = sourceSequence;
            if (ownsIncoming) consumed = true;
        }

        private void ClearPendingPreviewLocked()
        {
            _pendingPreviewFrame?.Dispose();
            _pendingPreviewFrame = null;
            _pendingPreviewBackend = null;
            _pendingPreviewTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void SchedulePendingPreviewLocked()
        {
            if (_privacyFailure || _pendingPreviewFrame == null || !_previewActive || _paused || _sourceChanged ||
                Volatile.Read(ref _closing) != 0) return;
            int delay = NeedsPreviewSlot() ?
                _previewDeadline.DelayMilliseconds(Stopwatch.GetTimestamp(), _maxFps) : 0;
            if (_pendingPreviewTimer == null)
                _pendingPreviewTimer = new System.Threading.Timer(_ => FlushPendingPreview(), null,
                    Timeout.Infinite, Timeout.Infinite);
            _pendingPreviewTimer.Change(Math.Max(1, delay), Timeout.Infinite);
        }

        private void FlushPendingPreview()
        {
            try
            {
                lock (_previewPresentationSync)
                {
                    if (_pendingPreviewFrame == null || !_previewActive || _paused ||
                        Volatile.Read(ref _closing) != 0) return;
                    var backend = _pendingPreviewBackend;
                    int generation = _pendingPreviewGeneration;
                    long sourceSequence = _pendingPreviewSourceSequence;
                    if (!IsCurrentBackend(backend, generation))
                    {
                        ClearPendingPreviewLocked();
                        return;
                    }
                    if (NeedsPreviewSlot() && !_previewDeadline.TryTake(Stopwatch.GetTimestamp(), _maxFps))
                    {
                        SchedulePendingPreviewLocked();
                        return;
                    }
                    if (_selectedSourceIdentity == null || !_selectedSourceIdentity.Matches(PhysicalCaptureRect))
                    {
                        ClearPendingPreviewLocked();
                        QueueBackendFailure(backend, generation, new CaptureSourceChangedException());
                        return;
                    }
                    var frame = _pendingPreviewFrame;
                    _pendingPreviewFrame = null;
                    _pendingPreviewBackend = null;
                    bool consumed = false;
                    try { PresentPreviewFrameLocked(frame, true, backend, generation, sourceSequence, false, ref consumed); }
                    finally { if (!consumed) frame.Dispose(); }
                }
            }
            catch (Exception ex) { Log.Warn("Trailing preview failed: " + ex.Message, "LivePreview"); }
        }

        // Serialized with the pending slot so an earlier delayed frame cannot
        // overwrite a newer frame already published by the producer.
        private void PresentPreviewFrameLocked(Bitmap bmp, bool ownsIncoming, LiveCaptureBackend backend,
            int generation, long sourceSequence, bool startupFrame, ref bool consumed)
        {
            bool usesHashComparison = UsesHashComparison();
            int hash = 0;
            bool shouldDraw = true;
            if (usesHashComparison)
            {
                var sw = Stopwatch.StartNew();
                hash = ComputeFastHash(bmp, step: 8);
                sw.Stop();
                Interlocked.Add(ref _hashTimeTicksTotal, sw.ElapsedTicks);
                Interlocked.Increment(ref _hashCount);
                lock (_frameSync)
                    shouldDraw = _lastFrameSize != bmp.Size || hash != _lastFrameHash ||
                        !LiveFrameEquality.SamePixels(_latest, bmp);
            }
            var swDraw = Stopwatch.StartNew();
            Bitmap old = null;
            lock (_frameSync)
            {
                if (_privacyFailure || Volatile.Read(ref _closing) != 0 || _sourceChanged || _paused ||
                    (backend != null && (!IsCurrentBackend(backend, generation) ||
                        (!_previewActive && !startupFrame)))) return;
                if (backend != null)
                {
                    _validatedBackendGeneration = generation;
                    _validatedProducerSequence = sourceSequence;
                }
                _validatedFrameSequence++;
                _needsFreshPreviewFrame = false;
                if (shouldDraw)
                {
                    var replacement = ownsIncoming ? bmp : (Bitmap)bmp.Clone();
                    old = _latest;
                    _latest = replacement;
                    if (ownsIncoming) consumed = true;
                    if (usesHashComparison) _lastFrameHash = hash;
                    _lastFrameSize = bmp.Size;
                    _frameSequence++;
                }
            }
            UpdateAdaptiveThrottle(!shouldDraw);
            if (!shouldDraw)
            {
                Interlocked.Increment(ref _skipCount);
                return;
            }
            old?.Dispose();
            RequestFrameInvalidate();
            swDraw.Stop();
            Interlocked.Add(ref _drawTimeTicksTotal, swDraw.ElapsedTicks);
            Interlocked.Increment(ref _drawCount);
        }

        // A faster event-driven WGC producer can finish on a sample which
        // misses the MP4 input deadline. Keep exactly one reusable raw slot;
        // do not allocate/transform a frame on every rejected high-rate event.
        private void OfferMp4InputFrame(Bitmap frame, FfmpegPipeRecorder recorder,
            LiveCaptureBackend backend, int generation, LiveFrameEffect effect, int mosaic,
            ref Bitmap processed)
        {
            if (recorder == null) return;
            lock (_mp4InputSync)
            {
                if (!IsMp4InputCurrent(recorder, backend, generation)) return;
                if (LiveFrameDemand.NeedsPreviewSampling(recorder.Options.Fps, _effectiveBackendFps) &&
                    !_mp4InputDeadline.TryTake(Stopwatch.GetTimestamp(), recorder.Options.Fps))
                {
                    // Polling GDI delivers the persistent source again. Only
                    // WGC needs a trailing flush in the absence of more events.
                    if (backend is WindowsGraphicsCaptureBackend)
                    {
                        if (_mp4TrailingBuffer == null || _mp4TrailingBuffer.Size != frame.Size)
                        {
                            _mp4TrailingBuffer?.Dispose();
                            _mp4TrailingBuffer = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppPArgb);
                        }
                        CopyRawMp4Frame(frame, _mp4TrailingBuffer);
                        _mp4TrailingRecorder = recorder;
                        _mp4TrailingBackend = backend;
                        _mp4TrailingGeneration = generation;
                        _mp4TrailingEffect = effect;
                        _mp4TrailingMosaic = mosaic;
                        ScheduleMp4TrailingLocked();
                    }
                    return;
                }
                CancelMp4TrailingLocked(false);
                if (effect != LiveFrameEffect.None)
                    processed = LiveFrameEffects.Apply(frame, effect, mosaic);
                if (IsMp4InputCurrent(recorder, backend, generation))
                    recorder.UpdateLatestFrame(processed ?? frame);
            }
        }

        private bool IsMp4InputCurrent(FfmpegPipeRecorder recorder, LiveCaptureBackend backend, int generation)
            => Volatile.Read(ref _closing) == 0 && !_privacyFailure && !_sourceChanged &&
                ReferenceEquals(Interlocked.CompareExchange(ref _rec, null, null), recorder) &&
                (backend == null || IsCurrentBackend(backend, generation));

        private static unsafe void CopyRawMp4Frame(Bitmap source, Bitmap destination)
        {
            var rect = new Rectangle(Point.Empty, source.Size);
            BitmapData src = null, dst = null;
            try
            {
                src = source.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                dst = destination.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                int rowBytes = checked(rect.Width * 4);
                if (src.Stride == rowBytes && dst.Stride == rowBytes)
                {
                    long bytes = (long)rowBytes * rect.Height;
                    Buffer.MemoryCopy(src.Scan0.ToPointer(), dst.Scan0.ToPointer(), bytes, bytes);
                }
                else
                    for (int y = 0; y < rect.Height; y++)
                        Buffer.MemoryCopy((byte*)src.Scan0 + (long)y * src.Stride,
                            (byte*)dst.Scan0 + (long)y * dst.Stride, rowBytes, rowBytes);
            }
            finally
            {
                if (dst != null) destination.UnlockBits(dst);
                if (src != null) source.UnlockBits(src);
            }
        }

        private void ScheduleMp4TrailingLocked()
        {
            var recorder = _mp4TrailingRecorder;
            if (recorder == null) return;
            int delay = LiveFrameDemand.NeedsPreviewSampling(recorder.Options.Fps, _effectiveBackendFps)
                ? _mp4InputDeadline.DelayMilliseconds(Stopwatch.GetTimestamp(), recorder.Options.Fps) : 0;
            if (_mp4TrailingTimer == null)
                _mp4TrailingTimer = new System.Threading.Timer(_ => FlushMp4Trailing(), null,
                    Timeout.Infinite, Timeout.Infinite);
            _mp4TrailingTimer.Change(Math.Max(1, delay), Timeout.Infinite);
        }

        private void FlushMp4Trailing()
        {
            lock (_mp4InputSync)
            {
                try
                {
                    var recorder = _mp4TrailingRecorder;
                    var backend = _mp4TrailingBackend;
                    int generation = _mp4TrailingGeneration;
                    if (recorder == null) return;
                    if (!IsMp4InputCurrent(recorder, backend, generation))
                    {
                        CancelMp4TrailingLocked(true);
                        return;
                    }
                    if (LiveFrameDemand.NeedsPreviewSampling(recorder.Options.Fps, _effectiveBackendFps) &&
                        !_mp4InputDeadline.TryTake(Stopwatch.GetTimestamp(), recorder.Options.Fps))
                    {
                        ScheduleMp4TrailingLocked();
                        return;
                    }
                    if (_selectedSourceIdentity == null || !_selectedSourceIdentity.Matches(PhysicalCaptureRect))
                    {
                        CancelMp4TrailingLocked(true);
                        QueueBackendFailure(backend, generation, new CaptureSourceChangedException());
                        return;
                    }
                    var raw = _mp4TrailingBuffer;
                    using (var transformed = _mp4TrailingEffect != LiveFrameEffect.None
                        ? LiveFrameEffects.Apply(raw, _mp4TrailingEffect, _mp4TrailingMosaic) : null)
                    {
                        if (IsMp4InputCurrent(recorder, backend, generation))
                            recorder.UpdateLatestFrame(transformed ?? raw);
                    }
                    CancelMp4TrailingLocked(false);
                }
                catch (Exception ex)
                {
                    CancelMp4TrailingLocked(true);
                    Log.Warn("Trailing MP4 input failed: " + ex.Message, "LivePreview");
                }
            }
        }

        private void CancelMp4TrailingLocked(bool release)
        {
            _mp4TrailingRecorder = null;
            _mp4TrailingBackend = null;
            _mp4TrailingTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            if (!release) return;
            _mp4TrailingTimer?.Dispose(); _mp4TrailingTimer = null;
            _mp4TrailingBuffer?.Dispose(); _mp4TrailingBuffer = null;
        }

        private void ClearMp4Trailing()
        {
            lock (_mp4InputSync) CancelMp4TrailingLocked(true);
        }

        private void StopCaptureBackend()
        {
            LiveCaptureBackend backend;
            lock (_captureControlSync)
            {
                // Retire callbacks before stopping; Stop/Dispose may wait for
                // the worker, so never hold the control lock during that wait.
                Interlocked.Increment(ref _backendGeneration);
                backend = _backend;
                _backend = null;
                _effectiveBackendFps = -1;
                if (backend == null) return;
                backend.FrameArrived -= _backendFrameHandler;
                if (backend is WindowsGraphicsCaptureBackend gpu)
                {
                    gpu.CaptureFailed -= _backendFailureHandler;
                    UnsubscribeDirectPreview(gpu);
                }
                if (backend is GdiCaptureBackend gdi) gdi.CaptureFailed -= _backendFailureHandler;
                _backendFrameHandler = null;
                _backendFailureHandler = null;
            }
            lock (_previewPresentationSync)
            {
                ClearPendingPreviewLocked();
                _pendingPreviewTimer?.Dispose();
                _pendingPreviewTimer = null;
            }
            ClearMp4Trailing();
            if (backend is WindowsGraphicsCaptureBackend direct && ReferenceEquals(direct, _directGpuBackend))
            {
                // Native source loss/close does not permit an old startup
                // image to masquerade as the last direct preview.
                lock (_frameSync)
                {
                    if (_validatedProducerSequence < direct.LastDirectPresentedSequence)
                    {
                        _latest?.Dispose(); _latest = null;
                        _effectFrame?.Dispose(); _effectFrame = null; _effectSource = null;
                    }
                }
                RetireDirectUi(direct, "backend stopped");
            }
            try { backend.Dispose(); } catch { }
            _previewDeadline.Reset();
        }

        private void QueueBackendFailure(LiveCaptureBackend backend, int generation, Exception error)
        {
            if (!IsCurrentBackend(backend, generation)) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || Disposing || !IsCurrentBackend(backend, generation)) return;
                    // A GPU technical failure may fall back only while the
                    // original physical source is still positively verified.
                    if (!(error is CaptureSourceChangedException) &&
                        backend is WindowsGraphicsCaptureBackend gpu &&
                        gpu.SourceStillMatches() &&
                        _selectedSourceIdentity != null && _selectedSourceIdentity.Matches(PhysicalCaptureRect))
                    {
                        Log.Warn("GPU capture stopped; switching to GDI: " + error.Message, "LivePreview");
                        StopCaptureBackend();
                        try
                        {
                            StartGdiBackend(PhysicalCaptureRect);
                            ResetFpsWindow();
                            ShowOverlay(SR.T("Overlay.GpuError", "GPU ERROR - USING GDI"));
                            SyncBackendMenuChecks();
                            return;
                        }
                        catch (Exception fallbackError)
                        {
                            Log.Warn("GDI fallback rejected: " + fallbackError.Message, "LivePreview");
                        }
                    }
                    HandleSourceChanged(!(error is CaptureSourceChangedException) &&
                        _selectedSourceIdentity != null && _selectedSourceIdentity.Matches(PhysicalCaptureRect));
                }));
            }
            catch (InvalidOperationException) { /* window closing */ }
        }

        private void HandleSourceChanged(bool unavailable = false)
        {
            if (_sourceChanged) return;
            _sourceChanged = true;
            _captureUnavailable = unavailable;
            _paused = true;
            UpdatePreviewActivity();
            // Existing checked-change handlers cancel pending MP4 setup and
            // finalize active MP4/GIF outputs, rather than discarding them.
            if (_miRecording?.Checked == true) _miRecording.Checked = false;
            else StopRecording();
            CancelPendingGifStart();
            if (_miRecordingGif?.Checked == true) _miRecordingGif.Checked = false;
            StopCaptureBackend();
            ResetFpsWindow();
            if (_miRecording != null) _miRecording.Enabled = false;
            if (_miRecordingGif != null) _miRecordingGif.Enabled = false;
            if (_miPauseResume != null)
            {
                _miPauseResume.Text = CaptureStoppedText();
                _miPauseResume.Enabled = false;
            }
            if (_miBackendRoot != null) _miBackendRoot.Enabled = false;
            RefreshLiveBadgeState();
            ShowOverlay(CaptureStoppedText());
            Invalidate();
        }

        private string CaptureStoppedText() => _captureUnavailable
            ? SR.T("Overlay.CaptureUnavailable", "Capture unavailable. Select the capture area again.")
            : SR.T("Overlay.CaptureSourceChanged", "Display changed. Select capture area again.");

        private void StartFrameStatsTimer()
        {
            if (_frameStatsTimer != null) return;
            ResetFpsWindow();
            _frameStatsTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _frameStatsTimer.Tick += FrameStatsTick;
            _frameStatsTimer.Start();
        }

        private void ResetFpsWindow()
        {
            Interlocked.Exchange(ref _srcCount, 0);
            Interlocked.Exchange(ref _dispCount, 0);
            _srcFps = _dispFps = _fps = 0;
            _frameStatsTimestamp = Stopwatch.GetTimestamp();
            Interlocked.Exchange(ref _adaptiveSkipStreak, 0);
            _previewDeadline.Reset();
        }

        private void FrameStatsTick(object sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            double seconds = Math.Max(1d / Stopwatch.Frequency,
                (now - _frameStatsTimestamp) / (double)Stopwatch.Frequency);
            _frameStatsTimestamp = now;
            _srcFps = (int)Math.Round(Interlocked.Exchange(ref _srcCount, 0) / seconds);
            _dispFps = (int)Math.Round(Interlocked.Exchange(ref _dispCount, 0) / seconds);
            _fps = _dispFps;
            LogPerfStats();
            if (_showStats && Visible) Invalidate();
        }

        private async Task<bool> PrepareRecordingFrameAsync(CancellationToken cancellationToken)
        {
            if (_privacyFailure || _sourceChanged || Volatile.Read(ref _closing) != 0) return false;
            if (_directGpuBackend != null && !await EnsureCpuPreviewAsync("recording")) return false;
            cancellationToken.ThrowIfCancellationRequested();
            if (_selectedSourceIdentity == null || !_selectedSourceIdentity.Matches(PhysicalCaptureRect))
            {
                HandleSourceChanged();
                return false;
            }
            var backend = _backend;
            int generation = Volatile.Read(ref _backendGeneration);
            if (backend == null) return false;
            bool gdi = backend is GdiCaptureBackend;
            var gpu = backend as WindowsGraphicsCaptureBackend;
            long requiredProducerSequence = gpu?.LatestOfferedSequence ?? 0;
            bool wasPaused = _paused;
            bool needsFresh;
            long sequence;
            lock (_frameSync)
            {
                // GDI has explicit sampling attempts even on a static screen.
                // A stale GDI image is never sufficient to start recording.
                needsFresh = gdi || wasPaused || _needsFreshPreviewFrame ||
                    _validatedBackendGeneration != generation || _validatedProducerSequence < requiredProducerSequence;
                sequence = _validatedFrameSequence;
            }
            if (wasPaused) TogglePause();
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsCurrentBackend(backend, generation) || _paused || !_previewActive) return false;
                if (gdi && !((GdiCaptureBackend)backend).IsCaptureRunning) return false;
                if (gpu != null && !gpu.IsCaptureRunning) return false;
                bool ready, fresh;
                lock (_frameSync)
                {
                    fresh = !_needsFreshPreviewFrame && _validatedFrameSequence != sequence;
                    ready = _latest != null && _validatedBackendGeneration == generation &&
                        _validatedProducerSequence >= requiredProducerSequence && (!needsFresh || fresh);
                }
                // A moving source may never have empty queues. Once this
                // request's source watermark is presented, later frames are
                // ordinary recording updates rather than a reason to starve.
                if (ready && !gdi && !fresh)
                {
                    lock (_previewPresentationSync) ready = _pendingPreviewFrame == null;
                    if (gpu != null && gpu.SourceFramePending) ready = false;
                }
                if (ready) break;

                // WGC may stop emitting on a genuinely unchanged monitor.
                // After a short grace for the retained trailing source frame,
                // a previously validated frame in this very session is valid.
                // Never use this exception for GDI or for an uninitialized WGC session.
                if (!gdi && elapsed.ElapsedMilliseconds >= 250)
                {
                    bool noPending;
                    lock (_previewPresentationSync) noPending = _pendingPreviewFrame == null;
                    if (gpu != null && gpu.SourceFramePending) noPending = false;
                    lock (_frameSync)
                        ready = noPending && _latest != null && _validatedBackendGeneration == generation &&
                            _validatedProducerSequence >= requiredProducerSequence;
                    if (ready) break;
                }
                if (elapsed.ElapsedMilliseconds >= 2000) return false;
                await Task.Delay(25, cancellationToken);
            }
            if (!IsCurrentBackend(backend, generation) || _paused ||
                (gdi && !((GdiCaptureBackend)backend).IsCaptureRunning) ||
                (gpu != null && !gpu.IsCaptureRunning)) return false;
            if (!_selectedSourceIdentity.Matches(PhysicalCaptureRect))
            {
                HandleSourceChanged();
                return false;
            }
            return true;
        }
    }
}
