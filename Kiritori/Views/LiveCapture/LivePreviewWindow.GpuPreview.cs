using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Kiritori.Helpers;
using Kiritori.Services.Logging;

namespace Kiritori.Views.LiveCapture
{
    public partial class LivePreviewWindow
    {
        private volatile WindowsGraphicsCaptureBackend _directGpuBackend;
        private bool _directPreviewAbandoned;
        private Task<bool> _directDisableTask;
        private Action<long> _directPresentedHandler;
        private Action<Exception> _directFailedHandler;
        private Action<Bitmap, long> _directRetiredHandler;
        private int _directFirstPresented, _directOverlayUploads, _directCpuTransfers;
        private long _directPresentedCount;
        private string _directOverlayStamp;
        private string _directFallbackReason;

        internal bool DirectGpuPreviewActive => _directGpuBackend?.DirectPreviewEnabled == true;
        internal long DirectGpuPresentedFrames => Interlocked.Read(ref _directPresentedCount);
        internal int DirectGpuCpuTransfers => Volatile.Read(ref _directCpuTransfers);
        internal int DirectGpuOverlayUploads => Volatile.Read(ref _directOverlayUploads);
        internal string DirectGpuFallbackReason => _directFallbackReason;

        internal static bool DirectPreviewAllowed
            => !string.Equals(Environment.GetEnvironmentVariable("KIRITORI_EXPERIMENTAL_GPU_PREVIEW"), "0", StringComparison.Ordinal);

        private bool CanConfigureDirectPreview()
            => !_privacyFailure && !_directPreviewAbandoned && DirectPreviewAllowed &&
                _policy == RenderPolicy.AlwaysDraw && _frameEffect == LiveFrameEffect.None &&
                !IsRecordingActive() && (Opacity == 1.0 || _deferReveal) && IsHandleCreated;

        private Size DirectPhysicalClientSize()
        {
            if (IsHandleCreated && GetClientRect(Handle, out var rect))
                return new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
            return Size.Empty;
        }

        private void TryConfigureDirectPreview(WindowsGraphicsCaptureBackend backend)
        {
            if (!CanConfigureDirectPreview()) return;
            var size = DirectPhysicalClientSize();
            if (size.Width <= 0 || size.Height <= 0 || size != ClientSize) return;
            try
            {
                // DComp's target is an ordinary opaque HWND. The existing
                // synchronous validated first image covers the reveal.
                if (_deferReveal && _firstFrameReady && !SetPrivacyCheckedOpacity(1.0)) return;
                if (Opacity != 1.0) return;
                backend.ConfigureDirectPreview(Handle, size);
                _directGpuBackend = backend;
                _directOverlayStamp = null;
                Interlocked.Exchange(ref _directFirstPresented, 0);
                Log.Info("Direct WGC preview requested", "LivePreview");
            }
            catch (Exception ex)
            {
                _directPreviewAbandoned = true;
                _directFallbackReason = "configure";
                Log.Warn("Direct preview configuration rejected: " + ex.Message, "LivePreview");
            }
        }

        private void SubscribeDirectPreview(WindowsGraphicsCaptureBackend backend, int generation)
        {
            if (!ReferenceEquals(backend, _directGpuBackend)) return;
            _directPresentedHandler = sequence =>
            {
                if (!IsCurrentBackend(backend, generation) || !ReferenceEquals(_directGpuBackend, backend)) return;
                Interlocked.Increment(ref _directPresentedCount);
                Interlocked.Increment(ref _srcCount);
                Interlocked.Increment(ref _dispCount);
                Interlocked.Increment(ref _frameSequence);
                if (Interlocked.Exchange(ref _directFirstPresented, 1) != 0) return;
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsCurrentBackend(backend, generation) ||
                            !ReferenceEquals(_directGpuBackend, backend)) return;
                        DoubleBuffered = false;
                        _directOverlayStamp = null;
                        _firstFrameReady = _firstFrameShown = true;
                        CompleteTemporaryCaptureExclusion();
                        RevealIfReady();
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }
            };
            _directFailedHandler = error =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!IsCurrentBackend(backend, generation) ||
                            !ReferenceEquals(_directGpuBackend, backend)) return;
                        if (_directDisableTask != null && !_directDisableTask.IsCompleted) return;
                        if (!ValidateDirectHandoffOrStop(backend, generation)) return;
                        RestoreDirectCpuFrame(backend, generation, null);
                        if (!ValidateDirectHandoffOrStop(backend, generation)) return;
                        RetireDirectUi(backend, "presenter failure");
                        Log.Warn("Direct preview reverted to bitmap WGC: " + error.Message, "LivePreview");
                        Invalidate();
                    }));
                }
                catch (InvalidOperationException) { }
            };
            _directRetiredHandler = (snapshot, sequence) => InstallRetiredGpuSnapshot(backend, generation, snapshot, sequence);
            backend.DirectFramePresented += _directPresentedHandler;
            backend.DirectPreviewFailed += _directFailedHandler;
            backend.DirectPreviewRetiredSnapshot += _directRetiredHandler;
        }

        private void UnsubscribeDirectPreview(WindowsGraphicsCaptureBackend backend)
        {
            if (_directPresentedHandler != null) backend.DirectFramePresented -= _directPresentedHandler;
            if (_directFailedHandler != null) backend.DirectPreviewFailed -= _directFailedHandler;
            if (_directRetiredHandler != null) backend.DirectPreviewRetiredSnapshot -= _directRetiredHandler;
            _directPresentedHandler = null;
            _directFailedHandler = null;
            _directRetiredHandler = null;
        }

        // Terminal capture failure may already invalidate source identity.
        // This owned snapshot is the last *previously accepted* direct texture,
        // not a new frame from the changed monitor. Preserve the frozen image
        // without blessing any new source or overwriting a newer CPU frame.
        private void InstallRetiredGpuSnapshot(WindowsGraphicsCaptureBackend backend, int generation, Bitmap snapshot, long sequence)
        {
            Bitmap old = null;
            try
            {
                if (snapshot == null || sequence <= 0 || sequence != backend.LastDirectPresentedSequence ||
                    !ReferenceEquals(backend, _directGpuBackend) || !IsCurrentBackend(backend, generation)) return;
                lock (_frameSync)
                {
                    if (!IsCurrentBackend(backend, generation) || sequence < _validatedProducerSequence ||
                        snapshot.Size != PhysicalCaptureRect.Size) return;
                    old = _latest;
                    _latest = snapshot;
                    snapshot = null;
                    _validatedBackendGeneration = generation;
                    _validatedProducerSequence = sequence;
                    _validatedFrameSequence++;
                    _frameSequence++;
                    _lastFrameSize = _latest.Size;
                    Interlocked.Increment(ref _directCpuTransfers);
                }
            }
            finally { snapshot?.Dispose(); old?.Dispose(); }
        }

        private void RetireDirectUi(WindowsGraphicsCaptureBackend backend, string reason)
        {
            if (!ReferenceEquals(backend, _directGpuBackend)) return;
            _directGpuBackend = null;
            _directPreviewAbandoned = true;
            _directFallbackReason = reason;
            _directOverlayStamp = null;
            if (!IsDisposed && !Disposing) DoubleBuffered = true;
            Interlocked.Exchange(ref _directFirstPresented, 0);
            Log.Info("Direct preview CPU fallback: " + reason, "LivePreview");
        }

        private void UpdateDirectPreviewActivity(bool active)
        {
            var gpu = _directGpuBackend;
            if (gpu == null) return;
            if (!gpu.DirectPreviewEnabled && (_directDisableTask == null || _directDisableTask.IsCompleted))
            {
                RequestCpuFallback("presenter detached");
                return;
            }
            var size = DirectPhysicalClientSize();
            if (size.Width > 0 && size.Height > 0 && size != ClientSize)
            {
                RequestCpuFallback("client DPI geometry");
                return;
            }
            gpu.UpdateDirectPreviewState(active || (!_shownOnce && !_paused && !_sourceChanged), size);
        }

        private async void RequestCpuFallback(string reason)
        {
            if (InvokeRequired)
            {
                try { BeginInvoke((Action)(() => RequestCpuFallback(reason))); }
                catch (InvalidOperationException) { }
                return;
            }
            if (Volatile.Read(ref _closing) != 0 || IsDisposed || Disposing) return;
            await EnsureCpuPreviewAsync(reason);
        }

        private Task<bool> EnsureCpuPreviewAsync(string reason)
        {
            var gpu = _directGpuBackend;
            if (gpu == null) return Task.FromResult(true);
            if (_directDisableTask != null && !_directDisableTask.IsCompleted) return _directDisableTask;
            _directDisableTask = DisableDirectPreviewCoreAsync(gpu, Volatile.Read(ref _backendGeneration), reason);
            return _directDisableTask;
        }

        private async Task<bool> DisableDirectPreviewCoreAsync(WindowsGraphicsCaptureBackend gpu, int generation, string reason)
        {
            Bitmap snapshot = null;
            try
            {
                snapshot = await gpu.DisableDirectPreviewAsync();
                if (!ValidateDirectHandoffOrStop(gpu, generation)) return false;
                if (snapshot != null) Interlocked.Increment(ref _directCpuTransfers);
                RestoreDirectCpuFrame(gpu, generation, snapshot);
                if (!ValidateDirectHandoffOrStop(gpu, generation)) return false;
                RetireDirectUi(gpu, reason);
                Invalidate();
                // No startup snapshot is possible before the first GPU presentation.
                // CPU consumers must then use the existing fresh-frame gate.
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Direct preview CPU handoff failed: " + ex.Message, "LivePreview");
                if (!ValidateDirectHandoffOrStop(gpu, generation)) return false;
                if (!gpu.DirectPreviewEnabled)
                {
                    RestoreDirectCpuFrame(gpu, generation, null);
                    if (!ValidateDirectHandoffOrStop(gpu, generation)) return false;
                    RetireDirectUi(gpu, reason);
                    Invalidate();
                    return true;
                }
                return false;
            }
            finally { snapshot?.Dispose(); }
        }

        private bool DirectHandoffSourceMatches(WindowsGraphicsCaptureBackend gpu, int generation)
            => IsCurrentBackend(gpu, generation) && _selectedSourceIdentity != null &&
                _selectedSourceIdentity.Matches(PhysicalCaptureRect);

        private bool ValidateDirectHandoffOrStop(WindowsGraphicsCaptureBackend gpu, int generation)
        {
            if (!IsCurrentBackend(gpu, generation) || IsDisposed || Disposing) return false;
            if (DirectHandoffSourceMatches(gpu, generation)) return true;
            DiscardUnsafeDirectStartup(gpu, generation);
            HandleSourceChanged();
            return false;
        }

        // Identity loss can race a successful async GPU detach. Keep only a
        // CPU snapshot authenticated as the last accepted original texture,
        // never the initial GDI/older CPU sample or a newer unrelated source.
        private void DiscardUnsafeDirectStartup(WindowsGraphicsCaptureBackend gpu, int generation)
        {
            Bitmap retired = null;
            lock (_frameSync)
            {
                long last = gpu.LastDirectPresentedSequence;
                if (last > 0 && _validatedBackendGeneration == generation &&
                    _validatedProducerSequence == last) return;
                retired = _latest;
                _latest = null;
                _effectFrame?.Dispose(); _effectFrame = null; _effectSource = null;
                _validatedBackendGeneration = -1;
                _validatedProducerSequence = 0;
                _needsFreshPreviewFrame = true;
            }
            retired?.Dispose();
        }

        private bool RestoreDirectCpuFrame(WindowsGraphicsCaptureBackend gpu, int generation, Bitmap snapshot)
        {
            if (!IsCurrentBackend(gpu, generation) || _selectedSourceIdentity == null ||
                !_selectedSourceIdentity.Matches(PhysicalCaptureRect)) return false;
            long sequence = gpu.LastDirectPresentedSequence;
            Bitmap old = null;
            Bitmap pausedSnapshot = null;
            try
            {
                // Failure detach emits an ordinary CPU callback. If paused it
                // is in the preview pending slot and not yet the displayed image.
                if (snapshot == null && _paused)
                {
                    lock (_previewPresentationSync)
                    {
                        if (_pendingPreviewFrame != null && _pendingPreviewGeneration == generation &&
                            _pendingPreviewSourceSequence == sequence)
                            pausedSnapshot = (Bitmap)_pendingPreviewFrame.Clone();
                    }
                }
                var image = snapshot ?? pausedSnapshot;
                lock (_frameSync)
                {
                    if (_validatedBackendGeneration == generation && _latest != null &&
                        _validatedProducerSequence >= sequence) return true;
                    old = _latest;
                    _latest = image == null ? null : (Bitmap)image.Clone();
                    if (_latest == null)
                    {
                        _validatedBackendGeneration = -1;
                        _needsFreshPreviewFrame = true;
                        return false;
                    }
                    _validatedBackendGeneration = generation;
                    _validatedProducerSequence = sequence;
                    _validatedFrameSequence++;
                    _frameSequence++;
                    _lastFrameSize = _latest.Size;
                    _needsFreshPreviewFrame = false;
                    return true;
                }
            }
            finally { old?.Dispose(); pausedSnapshot?.Dispose(); }
        }

        private async Task<Bitmap> AcquireOutputFrameAsync()
        {
            var gpu = _directGpuBackend;
            if (gpu == null) return CloneCurrentFrame();
            int generation = Volatile.Read(ref _backendGeneration);
            Bitmap snapshot = null;
            try
            {
                if (_directDisableTask != null && !_directDisableTask.IsCompleted)
                {
                    if (!await _directDisableTask || !ValidateDirectHandoffOrStop(gpu, generation)) return null;
                    return CloneCurrentFrame();
                }
                snapshot = await gpu.CopyDirectSnapshotAsync();
                if (snapshot != null && ValidateDirectHandoffOrStop(gpu, generation))
                {
                    Interlocked.Increment(ref _directCpuTransfers);
                    var result = snapshot;
                    snapshot = null;
                    return result;
                }
            }
            catch (Exception ex) { Log.Warn("Direct snapshot failed: " + ex.Message, "LivePreview"); }
            finally { snapshot?.Dispose(); }
            if (!ValidateDirectHandoffOrStop(gpu, generation) ||
                !await EnsureCpuPreviewAsync("snapshot fallback") ||
                !ValidateDirectHandoffOrStop(gpu, generation)) return null;
            var elapsed = Stopwatch.StartNew();
            while (ValidateDirectHandoffOrStop(gpu, generation) && !_paused)
            {
                var current = CloneCurrentFrame();
                if (current != null) return current;
                if (elapsed.ElapsedMilliseconds >= 2000) return null;
                await Task.Delay(25);
            }
            return ValidateDirectHandoffOrStop(gpu, generation) ? CloneCurrentFrame() : null;
        }

        private string DirectOverlayStamp(int toastAlpha)
        {
            return string.Join("|", new object[] {
                ClientSize, DeviceDpi, _paintFontCulture, _captionHidden, _inSizingLoop,
                _hudRect, _hudAlpha, _hudHot, _hudDown, _paused, _sourceChanged,
                _hoverAlpha, _hoverColor.ToArgb(), _hoverAlphaPercent, _hoverThicknessPx,
                _windowHot, _hoverClose, _closeDown, SystemInformation.HighContrast,
                _showStats, _showStats ? _dispFps : 0, _showStats ? _srcFps : 0,
                _showStats ? Math.Round(_cpuUsage, 1) : 0, _showStats ? _memUsage / 1024 / 1024 : 0,
                toastAlpha > 0 ? _overlayText : "", toastAlpha,
                IsRecordingActive(), GetRenderPolicyLabel()
            });
        }

        private bool TryPaintDirectOverlay(Graphics measuringGraphics)
        {
            var gpu = _directGpuBackend;
            if (gpu == null) return false;
            if (!gpu.DirectPreviewEnabled)
            {
                if (_directDisableTask == null || _directDisableTask.IsCompleted)
                    RequestCpuFallback("presenter detached");
                // A worker may detach before the UI handoff callback. Do
                // not briefly repaint the old startup CPU image in that gap.
                lock (_frameSync)
                    return _validatedProducerSequence < gpu.LastDirectPresentedSequence;
            }
            if (Volatile.Read(ref _directFirstPresented) == 0) return false;
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return true;
            int toastAlpha = 0;
            if (!string.IsNullOrEmpty(_overlayText))
            {
                double remain = _overlayDurationMs - (DateTime.Now - _overlayStart).TotalMilliseconds;
                toastAlpha = remain < _overlayFadeMs
                    ? (int)Math.Round(200 * Math.Max(0, remain / _overlayFadeMs)) : 200;
            }
            string stamp = DirectOverlayStamp(toastAlpha);
            if (stamp == _directOverlayStamp) return true;
            Bitmap overlay = null;
            try
            {
                var bounds = Rectangle.Empty;
                if (_hoverAlpha > 0) bounds = ClientRectangle;
                else
                {
                    if (_showStats || _sourceChanged)
                        bounds = new Rectangle(0, 0, ClientSize.Width, Math.Max(DpiScale(48), _pausedFont.Height * 2 + DpiScale(20)));
                    if (_hudAlpha > 0 && !_hudRect.IsEmpty && !_inSizingLoop)
                        bounds = UnionNonEmpty(bounds, GetHudInvalidateRect());
                    if (ShouldShowInlineClose())
                        bounds = UnionNonEmpty(bounds, Rectangle.Inflate(GetCloseRect(), 3, 3));
                    if (toastAlpha > 0)
                        bounds = UnionNonEmpty(bounds, Rectangle.Inflate(ComputeOverlayRect(measuringGraphics, _overlayText), 3, 3));
                }
                bounds.Intersect(ClientRectangle);
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                    gpu.ClearDirectOverlay();
                else
                {
                    overlay = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                    overlay.SetResolution(DeviceDpi, DeviceDpi);
                    using (var graphics = Graphics.FromImage(overlay))
                    {
                        graphics.Clear(Color.Transparent);
                        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        graphics.TranslateTransform(-bounds.X, -bounds.Y);
                        DrawLiveDecorations(graphics, true);
                    }
                    gpu.UpdateDirectOverlay(overlay, bounds.Location);
                    overlay = null; // ownership transferred to backend
                }
                _directOverlayStamp = stamp;
                Interlocked.Increment(ref _directOverlayUploads);
            }
            catch (Exception ex)
            {
                Log.Warn("Direct overlay failed: " + ex.Message, "LivePreview");
                RequestCpuFallback("overlay failure");
            }
            finally { overlay?.Dispose(); }
            return true;
        }

        private static Rectangle UnionNonEmpty(Rectangle a, Rectangle b)
            => a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);
    }
}
