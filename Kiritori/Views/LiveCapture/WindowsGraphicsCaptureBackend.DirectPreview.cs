using Kiritori.Services.Logging;
using SharpGen.Runtime;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using Vortice.Direct3D11;
using Vortice.Mathematics;
using Windows.Graphics.Capture;

namespace Kiritori.Views.LiveCapture
{
    internal sealed partial class WindowsGraphicsCaptureBackend
    {
        // Configuration is session-local. The default path never allocates a
        // DComp resource. The capture worker alone owns the presenter/context.
        private volatile bool _directEnabled;
        private IntPtr _directHwnd;
        private Size _directClient, _appliedDirectClient;
        private bool _directActive = true, _directDirty;
        private bool _directOverlayChanged;
        private Bitmap _directOverlay;
        private Point _directOverlayOrigin;
        private readonly List<DirectRequest> _directRequests = new List<DirectRequest>();
        private GpuPreviewPresenter _presenter;
        private long _lastDirectSequence, _notifiedDirectSequence, _directPresentedCount, _cpuBitmapFrameCount, _directReadbackCount, _lastDirectCpuDeliverySequence;
        private readonly FrameRateDeadline _directPresentDeadline = new FrameRateDeadline(Stopwatch.Frequency);
        private string _directFallbackReason;
        private Exception _directTerminalFailure;
        // Accessed under _pendingSync; 0 means no busy-present retry.
        private long _directRetryAt, _directOverlayRetryAt;
        private int _directOverlayRetries;

        internal bool DirectPreviewEnabled => _directEnabled;
        internal long LastDirectPresentedSequence => Interlocked.Read(ref _lastDirectSequence);
        internal long DirectPresentedCount => Interlocked.Read(ref _directPresentedCount);
        internal long CpuBitmapFrameCount => Interlocked.Read(ref _cpuBitmapFrameCount);
        internal long DirectReadbackCount => Interlocked.Read(ref _directReadbackCount);
        internal string DirectFallbackReason => Volatile.Read(ref _directFallbackReason);
        internal event Action<long> DirectFramePresented;
        internal event Action<Exception> DirectPreviewFailed;
        // Worker-owned retained bitmap from a previously verified source; ownership transfers.
        internal event Action<Bitmap, long> DirectPreviewRetiredSnapshot;

        internal void ConfigureDirectPreview(IntPtr hwnd, Size clientSize)
        {
            if (hwnd == IntPtr.Zero || clientSize.Width <= 0 || clientSize.Height <= 0)
                throw new ArgumentException("Invalid direct preview target.");
            lock (_pendingSync)
            {
                if (Volatile.Read(ref _startClaimed) != 0 || Volatile.Read(ref _stopRequested) != 0)
                    throw new InvalidOperationException("Configure direct preview before capture starts.");
                _directHwnd = hwnd;
                _directClient = clientSize;
                _directEnabled = true;
                _directActive = true;
            }
        }

        internal void UpdateDirectPreviewState(bool active, Size physicalClient)
        {
            lock (_pendingSync)
            {
                if (!_directEnabled || Volatile.Read(ref _stopRequested) != 0) return;
                // A minimized HWND may report 0x0. Retain the last valid layout.
                if (physicalClient.Width > 0 && physicalClient.Height > 0)
                    _directClient = physicalClient;
                _directActive = active;
                _directDirty = true;
                if (!active) { _directRetryAt = 0; _directPresentDeadline.Reset(); }
                Monitor.PulseAll(_pendingSync);
            }
        }

        // Ownership transfers on every call, including rejection after stop.
        internal void UpdateDirectOverlay(Bitmap ownedPArgb, Point physicalOrigin)
        {
            if (ownedPArgb == null) throw new ArgumentNullException(nameof(ownedPArgb));
            Bitmap retired;
            lock (_pendingSync)
            {
                if (!_directEnabled || Volatile.Read(ref _stopRequested) != 0)
                {
                    retired = ownedPArgb;
                }
                else
                {
                    retired = _directOverlay;
                    _directOverlay = ownedPArgb;
                    _directOverlayOrigin = physicalOrigin;
                    _directOverlayChanged = _directDirty = true;
                    _directOverlayRetryAt = 0;
                    Monitor.PulseAll(_pendingSync);
                }
            }
            retired?.Dispose();
        }

        internal void ClearDirectOverlay()
        {
            Bitmap retired;
            lock (_pendingSync)
            {
                retired = _directOverlay;
                _directOverlay = null;
                if (_directEnabled)
                {
                    _directOverlayChanged = _directDirty = true;
                    _directOverlayRetryAt = 0;
                    Monitor.PulseAll(_pendingSync);
                }
            }
            retired?.Dispose();
        }

        private sealed class DirectRequest
        {
            internal readonly bool Disable;
            internal readonly TaskCompletionSource<Bitmap> Completion =
                new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal DirectRequest(bool disable) { Disable = disable; }
        }

        internal Task<Bitmap> CopyDirectSnapshotAsync() => QueueDirectRequest(false);
        internal Task<Bitmap> DisableDirectPreviewAsync() => QueueDirectRequest(true);

        private Task<Bitmap> QueueDirectRequest(bool disable)
        {
            DirectRequest request;
            lock (_pendingSync)
            {
                if (!_directEnabled) return Task.FromResult<Bitmap>(null);
                if (Volatile.Read(ref _stopRequested) != 0 || !IsCaptureRunning)
                    return Task.FromException<Bitmap>(new InvalidOperationException("Capture has stopped."));
                if (_directRequests.Count >= 8)
                    return Task.FromException<Bitmap>(new InvalidOperationException("Too many pending GPU snapshot requests."));
                request = new DirectRequest(disable);
                _directRequests.Add(request);
                Monitor.PulseAll(_pendingSync);
            }
            // A device hang must not indefinitely block an action on the UI.
            // Late results are disposed by the worker if the task timed out.
            _ = Task.Delay(3000).ContinueWith(_ => request.Completion.TrySetException(
                new TimeoutException("GPU preview request timed out.")), TaskScheduler.Default);
            return request.Completion.Task;
        }

        private bool DirectCommandsReadyLocked() =>
            _directDirty || _directRequests.Count != 0 ||
            (_directOverlayRetryAt != 0 && Stopwatch.GetTimestamp() >= _directOverlayRetryAt);

        private bool DirectRetryReadyLocked() =>
            _directRetryAt != 0 && Stopwatch.GetTimestamp() >= _directRetryAt;

        private int DirectRetryWaitLocked(int wait, bool rawPending = false)
        {
            long retry = rawPending ? 0 : _directRetryAt;
            long due = retry == 0 ? _directOverlayRetryAt : _directOverlayRetryAt == 0 ? retry : Math.Min(retry, _directOverlayRetryAt);
            if (due == 0) return wait;
            int delay = Math.Max(1, (int)Math.Ceiling((due - Stopwatch.GetTimestamp()) *
                1000d / Stopwatch.Frequency));
            return wait == Timeout.Infinite ? delay : Math.Min(delay, wait);
        }

        private void ScheduleDirectRetry(bool enabled, int delayMs = 8)
        {
            lock (_pendingSync)
            {
                _directRetryAt = enabled && _directEnabled && _directActive
                    ? Stopwatch.GetTimestamp() + Math.Max(1, Stopwatch.Frequency * (long)Math.Max(1, delayMs) / 1000)
                    : 0;
                Monitor.PulseAll(_pendingSync);
            }
        }

        private bool TryProcessDirectFrame(Direct3D11CaptureFrame frame, Rectangle physical, long sequence)
        {
            try
            {
                Size client;
                lock (_pendingSync) client = _directClient;
                if (_presenter == null)
                {
                    _presenter = new GpuPreviewPresenter(_device, _context, _directHwnd, physical.Size, client);
                    _appliedDirectClient = client;
                    lock (_pendingSync) _directDirty = true;
                    Log.Info("Experimental DirectComposition preview initialized.", "LivePreview");
                }

                var crop = new Rectangle(physical.Left - _monitorRect.Left, physical.Top - _monitorRect.Top,
                    physical.Width, physical.Height);
                if (crop.Left < 0 || crop.Top < 0 || crop.Right > frame.ContentSize.Width ||
                    crop.Bottom > frame.ContentSize.Height) throw new CaptureSourceChangedException();
                using (var source = MarshallingHelpers.FromPointer<ID3D11Texture2D>(
                    GetDXGIInterface(frame.Surface, Texture2DGuid)))
                {
                    _presenter.OfferFrame(source, new Box(crop.Left, crop.Top, 0, crop.Right, crop.Bottom, 1), sequence);
                }
                if (!_sourceIdentity.Matches(physical)) throw new CaptureSourceChangedException();
                TryPresentDirectPending(true);
                return true;
            }
            catch (CaptureSourceChangedException) { throw; }
            catch (Exception ex)
            {
                return FallbackDirectPreview(ex) >= sequence;
            }
        }

        private void TryPresentDirectPending(bool sourceAlreadyVerified = false)
        {
            if (_presenter == null || !_directEnabled || !IsCaptureRunning) return;
            bool active;
            lock (_pendingSync) active = _directActive;
            if (!active || !_presenter.HasPending) { ScheduleDirectRetry(false); return; }
            if (!sourceAlreadyVerified && !SourceStillMatches()) throw new CaptureSourceChangedException();
            long now = Stopwatch.GetTimestamp();
            int fps = _maxFps;
            int delay = _directPresentDeadline.DelayMilliseconds(now, fps);
            if (delay > 0) { ScheduleDirectRetry(true, delay); return; }
            if (_presenter.TryPresentPending())
            {
                _directPresentDeadline.TryTake(now, fps);
                Interlocked.Exchange(ref _lastDirectSequence, _presenter.PresentedSequence);
                Interlocked.Increment(ref _directPresentedCount);
                ScheduleDirectRetry(false);
            }
            else ScheduleDirectRetry(true);
        }

        private void NotifyDirectPresented()
        {
            long sequence = LastDirectPresentedSequence;
            if (!_directEnabled || sequence <= _notifiedDirectSequence || !IsCaptureRunning) return;
            if (_notifiedDirectSequence == 0)
            {
                // Bootstrap existing window validation/reveal with one real
                // accepted frame. The hot path never maps a texture afterward.
                try
                {
                    PublishDirectSnapshot(ReadDirectSnapshot(), sequence);
                }
                catch (Exception ex)
                {
                    FallbackDirectPreview(ex);
                    return;
                }
            }
            _notifiedDirectSequence = sequence;
            try { DirectFramePresented?.Invoke(sequence); }
            catch (Exception ex) { Log.Warn("Direct preview presentation notification failed: " + ex.Message, "LivePreview"); }
        }

        private Bitmap ReadDirectSnapshot()
        {
            if (_presenter == null || _presenter.PresentedSequence == 0) return null;
            // Retained texture was source-validated when presented; safe after topology change.
            Interlocked.Increment(ref _directReadbackCount);
            return _presenter.CopyLastPresentedBitmap();
        }

        private Bitmap ReadDirectPendingSnapshot(out long sequence)
        {
            sequence = 0;
            if (_presenter == null || !_presenter.HasPending) return null;
            // This is a retained offered crop, not an acquired raw WGC frame.
            // It was validated when offered and will be checked again before
            // delivery; the displayed texture remains unchanged.
            Interlocked.Increment(ref _directReadbackCount);
            return _presenter.CopyPendingBitmap(out sequence);
        }

        private bool PublishDirectSnapshot(Bitmap bitmap, long sequence)
        {
            if (bitmap == null) return false;
            try
            {
                var handler = FrameArrived;
                if (sequence <= _lastDirectCpuDeliverySequence || !IsCaptureRunning || handler == null || !SourceStillMatches())
                    return false;
                Bitmap owned = bitmap; bitmap = null;
                // A delivered sequence has exactly one ordinary CPU callback.
                // Keep the independent UI frozen snapshot transfer separate.
                _lastDirectCpuDeliverySequence = sequence;
                handler(new LiveCaptureFrameEventArgs(owned, true, sequence));
                return true;
            }
            finally { bitmap?.Dispose(); }
        }

        private void ProcessDirectCommands()
        {
            if (!_directEnabled && _presenter == null) return;
            Size client; bool dirty, overlayChanged;
            Bitmap overlay = null; Point origin;
            List<DirectRequest> requests;
            lock (_pendingSync)
            {
                dirty = _directDirty;
                _directDirty = false;
                client = _directClient;
                origin = _directOverlayOrigin;
                overlayChanged = _presenter != null && _directOverlayChanged &&
                    (_directOverlayRetryAt == 0 || Stopwatch.GetTimestamp() >= _directOverlayRetryAt);
                if (overlayChanged)
                {
                    overlay = _directOverlay;
                    _directOverlay = null;
                    _directOverlayChanged = false;
                    _directOverlayRetryAt = 0;
                }
                requests = _directRequests.Count == 0 ? null : new List<DirectRequest>(_directRequests);
                _directRequests.Clear();
            }
            try
            {
                if (requests != null && requests.Exists(request => request.Disable))
                {
                    // Snapshot is from the last accepted source texture, not
                    // an in-flight/latest offered frame or composited HUD.
                    Volatile.Write(ref _directFallbackReason, "Direct preview disabled for compatible Bitmap feature.");
                    Bitmap snapshot = null;
                    Bitmap pending = null;
                    long pendingSequence = 0;
                    try
                    {
                        try
                        {
                            snapshot = ReadDirectSnapshot();
                            pending = ReadDirectPendingSnapshot(out pendingSequence);
                        }
                        finally
                        {
                            DetachDirectPresenter();
                            if (snapshot != null)
                                PublishDirectSnapshot((Bitmap)snapshot.Clone(), LastDirectPresentedSequence);
                            if (pending != null && pendingSequence > LastDirectPresentedSequence)
                            {
                                // Publish after the frozen snapshot. Paused UI
                                // retains this as its trailing CPU source; an
                                // active UI validates it as a newer frame.
                                Bitmap owned = pending; pending = null;
                                PublishDirectSnapshot(owned, pendingSequence);
                            }
                        }
                        foreach (var request in requests)
                            CompleteRequest(request, snapshot == null ? null : (Bitmap)snapshot.Clone());
                    }
                    finally { snapshot?.Dispose(); pending?.Dispose(); }
                    return;
                }

                if (_presenter != null && _directEnabled)
                {
                    if (dirty && client != _appliedDirectClient)
                    {
                        _presenter.SetLayout(client);
                        _appliedDirectClient = client;
                    }
                    if (overlayChanged)
                    {
                        if (overlay == null) { _presenter.HideOverlay(); _directOverlayRetries = 0; }
                        else if (_presenter.TryUpdateOverlay(overlay, origin)) _directOverlayRetries = 0;
                        else
                        {
                            if (++_directOverlayRetries > 10)
                                throw new InvalidOperationException("GPU HUD presentation unavailable after bounded retry.");
                            lock (_pendingSync)
                            {
                                // Prefer a newer UI state if the user moved
                                // again while this upload was in flight.
                                if (!_directOverlayChanged && _directEnabled)
                                {
                                    _directOverlay = overlay; overlay = null;
                                    _directOverlayOrigin = origin;
                                    _directOverlayChanged = true;
                                    _directOverlayRetryAt = Stopwatch.GetTimestamp() + Math.Max(1, Stopwatch.Frequency / 125);
                                }
                                Monitor.PulseAll(_pendingSync);
                            }
                        }
                    }
                    bool rawPending;
                    lock (_pendingSync) rawPending = _pendingFrame != null;
                    if (!rawPending) TryPresentDirectPending();
                    NotifyDirectPresented();
                }
                if (requests != null) foreach (var request in requests)
                    CompleteRequest(request, ReadDirectSnapshot());
            }
            catch (CaptureSourceChangedException ex)
            {
                if (requests != null) foreach (var request in requests) request.Completion.TrySetException(ex);
                throw;
            }
            catch (Exception ex)
            {
                if (requests != null) foreach (var request in requests) request.Completion.TrySetException(ex);
                FallbackDirectPreview(ex);
            }
            finally { overlay?.Dispose(); }
        }

        private static void CompleteRequest(DirectRequest request, Bitmap result)
        {
            if (!request.Completion.TrySetResult(result)) result?.Dispose();
        }

        private long FallbackDirectPreview(Exception error)
        {
            if (!_directEnabled && _presenter == null) return _lastDirectCpuDeliverySequence;
            Bitmap snapshot = null, pending = null;
            long pendingSequence = 0;
            try
            {
                if (SourceStillMatches())
                {
                    try { snapshot = ReadDirectSnapshot(); }
                    catch (Exception ex) { Log.Warn("GPU preview fallback snapshot unavailable: " + ex.Message, "LivePreview"); }
                    try { pending = ReadDirectPendingSnapshot(out pendingSequence); }
                    catch (Exception ex) { Log.Warn("GPU preview fallback pending crop unavailable: " + ex.Message, "LivePreview"); }
                }
            }
            finally { DetachDirectPresenter(); }
            try
            {
                // Preserve the frozen visible image independently of the
                // newer CPU pending slot, even if the preview was paused.
                if (snapshot != null)
                {
                    var owned = snapshot; snapshot = null;
                    PublishRetiredDirectSnapshot(owned);
                }
                if (pending != null && pendingSequence > LastDirectPresentedSequence)
                {
                    var owned = pending; pending = null;
                    PublishDirectSnapshot(owned, pendingSequence);
                }
            }
            finally { snapshot?.Dispose(); pending?.Dispose(); }
            Volatile.Write(ref _directFallbackReason, error.Message);
            Log.Warn("Direct preview disabled; retaining WGC Bitmap path: " + error.Message, "LivePreview");
            try { DirectPreviewFailed?.Invoke(error); }
            catch (Exception ex) { Log.Warn("Direct preview fallback notification failed: " + ex.Message, "LivePreview"); }
            return _lastDirectCpuDeliverySequence;
        }

        private void PublishRetiredDirectSnapshot(Bitmap retained)
        {
            try
            {
                var callback = DirectPreviewRetiredSnapshot;
                if (callback != null)
                {
                    var owned = retained; retained = null;
                    callback(owned, LastDirectPresentedSequence);
                }
                else
                {
                    // Non-window consumers may only subscribe FrameArrived.
                    var owned = retained; retained = null;
                    PublishDirectSnapshot(owned, LastDirectPresentedSequence);
                }
            }
            catch (Exception ex) { Log.Warn("Direct retained snapshot notification failed: " + ex.Message, "LivePreview"); }
            finally { retained?.Dispose(); }
        }

        private void DetachDirectPresenter()
        {
            Bitmap overlay;
            lock (_pendingSync)
            {
                _directEnabled = false;
                _directRetryAt = _directOverlayRetryAt = 0;
                _directDirty = false;
                _directOverlayChanged = false;
                overlay = _directOverlay;
                _directOverlay = null;
            }
            overlay?.Dispose();
            var presenter = _presenter;
            _presenter = null;
            try { presenter?.Dispose(); }
            catch (Exception ex) { Log.Warn("Direct preview cleanup failed: " + ex.Message, "LivePreview"); }
            CompleteDirectRequestsOnStop();
        }

        private void ReleaseDirectWorkerResources()
        {
            Exception terminal;
            lock (_pendingSync) { terminal = _directTerminalFailure; _directTerminalFailure = null; }
            Bitmap retained = null;
            if (terminal != null)
            {
                try { retained = ReadDirectSnapshot(); }
                catch (Exception ex) { Log.Warn("Direct terminal snapshot unavailable: " + ex.Message, "LivePreview"); }
            }
            DetachDirectPresenter();
            if (retained != null) PublishRetiredDirectSnapshot(retained);
            if (terminal != null) NotifyCaptureFailure(terminal);
        }

        private void CompleteDirectRequestsOnStop()
        {
            List<DirectRequest> requests;
            Bitmap overlay;
            lock (_pendingSync)
            {
                _directEnabled = false;
                _directRetryAt = _directOverlayRetryAt = 0;
                _directDirty = _directOverlayChanged = false;
                overlay = _directOverlay;
                _directOverlay = null;
                requests = _directRequests.Count == 0 ? null : new List<DirectRequest>(_directRequests);
                _directRequests.Clear();
            }
            overlay?.Dispose();
            if (requests != null) foreach (var request in requests)
                request.Completion.TrySetException(new InvalidOperationException("Capture stopped before the GPU preview request completed."));
        }
    }
}
