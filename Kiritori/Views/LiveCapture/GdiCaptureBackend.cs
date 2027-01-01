using Kiritori.Services.Logging;
using Kiritori.Helpers;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Kiritori.Views.LiveCapture
{
    internal class GdiCaptureBackend : LiveCaptureBackend, IDisposable
    {
        public event Action<LiveCaptureFrameEventArgs> FrameArrived;
        public event Action<Exception> CaptureFailed;
        private CaptureSourceIdentity _sourceIdentity;
        internal CaptureSourceIdentity SourceIdentity { set => _sourceIdentity = value; }
        internal bool SourceStillMatches() => _sourceIdentity != null && _sourceIdentity.Matches(ResolvePhysical());
        private volatile int _maxFps = 15;
        private readonly object _paceSync = new object();
        private readonly FrameRateDeadline _deadline = new FrameRateDeadline(Stopwatch.Frequency);
        public int MaxFps
        {
            get => _maxFps;
            set
            {
                lock (_paceSync)
                {
                    int fps = LiveFrameDemand.NormalizePreviewFps(value);
                    if (_maxFps == fps) return;
                    _maxFps = fps;
                    _deadline.Reset();
                    Monitor.PulseAll(_paceSync);
                }
            }
        }
        public bool TransferFrameOwnership { get; set; } = false;

        public IntPtr ExcludeWindow { get; set; } // 使わないなら未設定でOK

        // CaptureRect is in physical virtual-desktop pixels.
        private readonly object _rectLock = new object();
        private Rectangle _captureRect;
        public Rectangle CaptureRect
        {
            get { lock (_rectLock) return _captureRect; }
            set { lock (_rectLock) _captureRect = value; }
        }
        private Rectangle _captureRectPhysical;
        public Rectangle CaptureRectPhysical
        {
            get { lock (_rectLock) return _captureRectPhysical; }
            set { lock (_rectLock) _captureRectPhysical = value; }
        }

        private volatile bool _running;
        internal bool IsCaptureRunning => _running;
        private Thread _thread;

        // バッファまわり（破棄と生成を同じロックで保護）
        private readonly object _bufLock = new object();
        private Bitmap _buffer;
        private Graphics _g;

        public void Start()
        {
            lock (_paceSync)
            {
                if (_running) return;
                if (_thread != null && _thread.IsAlive)
                    throw new InvalidOperationException("Previous GDI capture has not stopped.");
                if (_sourceIdentity == null) _sourceIdentity = CaptureSourceIdentity.Capture(ResolvePhysical());
                if (!_sourceIdentity.Matches(ResolvePhysical())) throw new CaptureSourceChangedException();
                _deadline.Reset();
                _running = true;
                _thread = new Thread(CaptureLoop) { IsBackground = true, Name = "GdiCaptureBackend" };
                _thread.Start();
            }
        }

        public void Stop()
        {
            Thread t;
            lock (_paceSync)
            {
                _running = false;
                Monitor.PulseAll(_paceSync);
                t = _thread;
            }
            if (t != null && t.IsAlive && !ReferenceEquals(t, Thread.CurrentThread))
            {
                try { t.Join(500); } catch { /* ignore */ }
            }
            lock (_paceSync)
            {
                if (ReferenceEquals(t, _thread) && (t == null || !t.IsAlive))
                    _thread = null;
            }
        }

        private bool WaitForFrameSlot()
        {
            lock (_paceSync)
            {
                while (_running)
                {
                    int fps = _maxFps;
                    long now = Stopwatch.GetTimestamp();
                    if (_deadline.TryTake(now, fps)) return true;
                    Monitor.Wait(_paceSync, Math.Max(1, _deadline.DelayMilliseconds(now, fps)));
                }
                return false;
            }
        }

        private void WaitForRetry(int ms)
        {
            lock (_paceSync)
                if (_running) Monitor.Wait(_paceSync, ms);
        }

        private void CaptureLoop()
        {
            long lastWarning = long.MinValue;
            long unavailableSince = -1;
            try
            {
                while (WaitForFrameSlot())
                {
                    Bitmap frame = null;
                    try
                    {
                        var physical = ResolvePhysical();
                        if (physical.Width <= 0 || physical.Height <= 0) throw new CaptureSourceChangedException();
                        // Do not publish a previous buffer when a desktop DC
                        // or BitBlt fails (e.g. during a topology change).
                        if (!_sourceIdentity.Matches(physical)) throw new CaptureSourceChangedException();
                        frame = CaptureFrame(physical);
                        if (!_sourceIdentity.Matches(physical)) throw new CaptureSourceChangedException();
                        if (frame == null)
                        {
                            // Unlike event-based WGC, a GDI attempt is explicit:
                            // an unchanged screen still returns a valid bitmap.
                            if (CaptureFailureExpired(ref unavailableSince))
                                throw new CaptureUnavailableException("GDI could not acquire a frame.");
                            WaitForRetry(50);
                            continue;
                        }
                        unavailableSince = -1;
                        if (!_running) continue;
                        var handler = FrameArrived;
                        if (handler != null)
                        {
                            bool transfer = TransferFrameOwnership;
                            var published = frame;
                            if (transfer) frame = null;
                            handler.Invoke(new LiveCaptureFrameEventArgs(published, transfer));
                        }
                    }
                    catch (Exception ex) when (ex is CaptureSourceChangedException || ex is CaptureUnavailableException)
                    {
                        Log.Warn(ex.Message, "LivePreview");
                        try { CaptureFailed?.Invoke(ex); }
                        catch (Exception callbackError) { Log.Warn("GDI capture failure notification: " + callbackError.Message, "LivePreview"); }
                        break;
                    }
                    catch (Exception ex)
                    {
                        if (CaptureFailureExpired(ref unavailableSince))
                        {
                            try { CaptureFailed?.Invoke(new CaptureUnavailableException("GDI capture failed repeatedly: " + ex.Message)); }
                            catch (Exception callbackError) { Log.Warn("GDI capture failure notification: " + callbackError.Message, "LivePreview"); }
                            break;
                        }
                        long now = Stopwatch.GetTimestamp();
                        if (lastWarning == long.MinValue || now - lastWarning >= Stopwatch.Frequency * 2L)
                        {
                            Log.Warn("GDI capture failed: " + ex.Message, "LivePreview");
                            lastWarning = now;
                        }
                        WaitForRetry(50);
                    }
                    finally { frame?.Dispose(); }

                    // Unlimited means no application FPS cap, but yield rather
                    // than monopolizing a core while the source is unchanged.
                    if (_maxFps == 0) WaitForRetry(1);
                }
            }
            finally
            {
                try { DisposeBuffers(); }
                finally { lock (_paceSync) _running = false; }
            }
        }

        internal static bool CaptureFailureExpired(ref long firstFailedTick)
        {
            long now = Stopwatch.GetTimestamp();
            if (firstFailedTick < 0) firstFailedTick = now;
            return now - firstFailedTick >= 2L * Stopwatch.Frequency;
        }

        private Bitmap CaptureFrame(Rectangle physical)
        {
            var handler = FrameArrived;
            if (handler == null) return null;
            IntPtr desktop = NativeMethods.GetDesktopWindow();
            IntPtr source = NativeMethods.GetWindowDC(desktop);
            if (source == IntPtr.Zero) return null;
            try
            {
                // Serialize buffer/HDC lifetime with DisposeBuffers. Never
                // allow disposal while the HDC is still in use.
                lock (_bufLock)
                {
                    if (!_running) return null;
                    EnsureBuffers(physical.Size);
                    IntPtr target = _g.GetHdc();
                    bool success;
                    try
                    {
                        success = NativeMethods.BitBlt(target, 0, 0, physical.Width, physical.Height,
                            source, physical.X, physical.Y, NativeMethods.SRCCOPY);
                    }
                    finally { _g.ReleaseHdc(target); }
                    if (!success) return null;
                    return (Bitmap)_buffer.Clone();
                }
            }
            finally { NativeMethods.ReleaseDC(desktop, source); }
        }

        private Rectangle ResolvePhysical()
        {
            lock (_rectLock) return !_captureRectPhysical.IsEmpty ? _captureRectPhysical : _captureRect;
        }

        private void EnsureBuffers(Size size)
        {
            lock (_bufLock)
            {
                if (_buffer != null && _buffer.Size == size && _g != null) return;

                DisposeBuffers_NoLock();
                _buffer = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                _g = Graphics.FromImage(_buffer);
                _g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                _g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                _g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            }
        }

        private void DisposeBuffers_NoLock()
        {
            if (_g != null) { _g.Dispose(); _g = null; }
            if (_buffer != null) { _buffer.Dispose(); _buffer = null; }
        }

        private void DisposeBuffers()
        {
            lock (_bufLock) DisposeBuffers_NoLock();
        }

        public void Dispose()
        {
            // The capture worker owns the native buffer through final cleanup.
            // If a native call stalls, the UI does not wait for its buffer lock.
            Stop();
        }

        private static class NativeMethods
        {
            public const int SRCCOPY = 0x00CC0020;

            [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
            [DllImport("user32.dll")] public static extern IntPtr GetWindowDC(IntPtr hWnd);
            [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
            [DllImport("gdi32.dll", SetLastError = true)]
            public static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
                                            IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);
        }

    }
}
