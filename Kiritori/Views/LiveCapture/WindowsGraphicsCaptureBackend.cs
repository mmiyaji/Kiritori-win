using Kiritori.Helpers;
using Kiritori.Services.Logging;
using SharpGen.Runtime;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;

namespace Kiritori.Views.LiveCapture
{
    /// <summary>
    /// Captures the monitor containing the selected region through Windows
    /// Graphics Capture, crops on the GPU, and reads back only that crop.
    /// The existing WinForms presentation pipeline continues to own Bitmap
    /// frames, which keeps recording/OCR/snapshot behavior compatible.
    /// </summary>
    internal sealed partial class WindowsGraphicsCaptureBackend : LiveCaptureBackend
    {
        private const uint MonitorDefaultToNearest = 2;
        private static readonly Guid GraphicsCaptureItemGuid =
            new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
        private static readonly Guid Texture2DGuid =
            new Guid("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

        private readonly object _sync = new object();
        private readonly object _lifecycleSync = new object();
        private readonly object _rectSync = new object();
        private readonly object _pendingSync = new object();
        private readonly FrameRateDeadline _frameDeadline = new FrameRateDeadline(Stopwatch.Frequency);
        private volatile bool _running;
        private volatile int _maxFps = 15;
        private Direct3D11CaptureFrame _pendingFrame;
        private bool _processingFrame; // guarded by _pendingSync
        private int _arrivalsInFlight;
        private long _lastOfferedTimestamp = long.MinValue;
        private long _latestOfferedSequence, _pendingFrameSequence;
        private Thread _worker;
        private int _startClaimed, _cleanupClaimed, _stopRequested;
        private bool _workerOwnsCleanup; // guarded by _pendingSync; never reset after a successful start
        private int _failureSignaled;
        private CaptureSourceIdentity _sourceIdentity;
        internal CaptureSourceIdentity SourceIdentity { set => _sourceIdentity = value; }
        internal bool SourceStillMatches()
        {
            return _sourceIdentity != null && _sourceIdentity.Matches(ResolvePhysical());
        }

        internal bool IsCaptureRunning => _running && Volatile.Read(ref _failureSignaled) == 0;
        internal long LatestOfferedSequence { get { lock (_pendingSync) return _latestOfferedSequence; } }
        internal bool SourceFramePending
        {
            get { lock (_pendingSync) return _pendingFrame != null || _processingFrame || Volatile.Read(ref _arrivalsInFlight) != 0; }
        }

        private Rectangle ResolvePhysical()
        {
            lock (_rectSync) return !_captureRectPhysical.IsEmpty ? _captureRectPhysical : _captureRect;
        }

        private Rectangle _captureRect;
        private Rectangle _captureRectPhysical;
        private Rectangle _monitorRect;
        private IntPtr _monitor;
        private int _frameWidth;
        private int _frameHeight;
        private ID3D11Device _device;
        private ID3D11DeviceContext _context;
        private IDirect3DDevice _winRtDevice;
        private ID3D11Texture2D _stagingTexture;
        private Direct3D11CaptureFramePool _framePool;
        private GraphicsCaptureSession _session;
        private GraphicsCaptureItem _item;

        public event Action<LiveCaptureFrameEventArgs> FrameArrived;
        public event Action<Exception> CaptureFailed;

        public Rectangle CaptureRect
        {
            get { lock (_rectSync) return _captureRect; }
            set { lock (_rectSync) _captureRect = value; }
        }

        public Rectangle CaptureRectPhysical
        {
            get { lock (_rectSync) return _captureRectPhysical; }
            set { lock (_rectSync) _captureRectPhysical = value; }
        }

        public int MaxFps
        {
            get => _maxFps;
            set
            {
                int fps = LiveFrameDemand.NormalizePreviewFps(value);
                lock (_pendingSync)
                {
                    if (fps == _maxFps) return;
                    _maxFps = fps;
                    _frameDeadline.Reset();
                    Monitor.PulseAll(_pendingSync);
                }
            }
        }

        public static bool IsSupported()
        {
            try
            {
                return GraphicsCaptureSession.IsSupported();
            }
            catch
            {
                return false;
            }
        }

        public static bool CanCapture(Rectangle physicalRect, out string reason)
        {
            reason = null;
            if (!IsSupported())
            {
                reason = "Windows Graphics Capture is unavailable.";
                return false;
            }
            if (physicalRect.Width <= 0 || physicalRect.Height <= 0)
            {
                reason = "The capture rectangle is empty.";
                return false;
            }

            NativeRect nativeRect = ToNativeRect(physicalRect);
            IntPtr monitor = MonitorFromRect(ref nativeRect, MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero || !TryGetMonitorRect(monitor, out Rectangle monitorRect))
            {
                reason = "The source monitor could not be resolved.";
                return false;
            }
            if (!monitorRect.Contains(physicalRect))
            {
                reason = "GPU capture currently requires a region contained by one monitor.";
                return false;
            }
            return true;
        }

        public void Start()
        {
            lock (_lifecycleSync)
            lock (_sync)
            {
                if (_running) return;
                // Instances are one-shot; a retired worker can never tear down
                // resources belonging to a subsequent capture session.
                if (Interlocked.CompareExchange(ref _startClaimed, 1, 0) != 0 ||
                    Volatile.Read(ref _stopRequested) != 0)
                    throw new InvalidOperationException("GPU capture backend has already been retired.");
                Rectangle physical = ResolvePhysical();
                if (!CanCapture(physical, out string reason))
                    throw new NotSupportedException(reason);

                NativeRect nativeRect = ToNativeRect(physical);
                _monitor = MonitorFromRect(ref nativeRect, MonitorDefaultToNearest);
                if (!TryGetMonitorRect(_monitor, out _monitorRect))
                    throw new InvalidOperationException("Failed to read monitor bounds.");

                if (_sourceIdentity == null) _sourceIdentity = CaptureSourceIdentity.Capture(physical);
                if (!_sourceIdentity.Matches(physical)) throw new CaptureSourceChangedException();
                CreateDevice();
                _item = CreateItemForMonitor(_monitor);
                _item.Closed += OnCaptureItemClosed;
                _frameWidth = _item.Size.Width;
                _frameHeight = _item.Size.Height;
                _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    _winRtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    3, // worker + latest pending + next arriving frame
                    _item.Size);
                _framePool.FrameArrived += OnFrameArrived;
                _session = _framePool.CreateCaptureSession(_item);
                try { _session.IsCursorCaptureEnabled = false; } catch { }
                try
                {
                    lock (_pendingSync)
                    {
                        if (Volatile.Read(ref _stopRequested) != 0)
                            throw new InvalidOperationException("GPU capture was stopped during setup.");
                        _running = true;
                        _frameDeadline.Reset();
                        _lastOfferedTimestamp = long.MinValue;
                        Interlocked.Exchange(ref _failureSignaled, 0);
                        _worker = new Thread(CaptureWorker) { IsBackground = true, Name = "WgcCaptureBackend" };
                        _workerOwnsCleanup = true;
                        try { _worker.Start(); }
                        catch { _workerOwnsCleanup = false; throw; }
                    }
                    if (Volatile.Read(ref _stopRequested) != 0)
                        throw new InvalidOperationException("GPU capture was stopped during setup.");
                    _session.StartCapture();
                }
                catch
                {
                    Stop();
                    throw;
                }
            }
        }

        public void Stop()
        {
            // Detach delivery immediately. The capture worker owns teardown;
            // UI close/switch must not wait on a GPU Map or WinRT Dispose.
            bool workerOwnsCleanup;
            lock (_pendingSync)
            {
                Interlocked.Exchange(ref _stopRequested, 1);
                _running = false;
                workerOwnsCleanup = _workerOwnsCleanup;
                Monitor.PulseAll(_pendingSync);
            }
            // Start may have failed before its worker was launched.
            if (!workerOwnsCleanup && Interlocked.CompareExchange(ref _cleanupClaimed, 1, 0) == 0)
                ThreadPool.QueueUserWorkItem(_ => CleanupNativeResources());
        }

        private void CleanupNativeResources()
        {
            lock (_lifecycleSync)
            {
                Direct3D11CaptureFrame pending;
                lock (_pendingSync)
                {
                    _running = false;
                    pending = _pendingFrame; _pendingFrame = null;
                }
                SafeDispose(ref pending);
                CompleteDirectRequestsOnStop();
                GraphicsCaptureSession session;
                Direct3D11CaptureFramePool pool;
                lock (_sync)
                {
                    session = _session; _session = null;
                    pool = _framePool; _framePool = null;
                    try { if (pool != null) pool.FrameArrived -= OnFrameArrived; } catch { }
                    try { if (_item != null) _item.Closed -= OnCaptureItemClosed; } catch { }
                    _item = null;
                }
                // No callback waits on the native-resource lock while closing.
                SafeDispose(ref session);
                SafeDispose(ref pool);
                lock (_sync)
                {
                    SafeDispose(ref _stagingTexture);
                    SafeDispose(ref _winRtDevice);
                    SafeDispose(ref _context);
                    SafeDispose(ref _device);
                    _monitorRect = Rectangle.Empty;
                    _monitor = IntPtr.Zero;
                    _frameWidth = _frameHeight = 0;
                }
                _worker = null;
            }
        }

        private void CreateDevice()
        {
            Result result = D3D11.D3D11CreateDevice(
                null,
                DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                null,
                out _device,
                out _context);
            result.CheckError();

            using (IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>())
            {
                int hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out IntPtr inspectable);
                Marshal.ThrowExceptionForHR(hr);
                try
                {
                    _winRtDevice = (IDirect3DDevice)Marshal.GetObjectForIUnknown(inspectable);
                }
                finally
                {
                    Marshal.Release(inspectable);
                }
            }
        }

        private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            if (!IsCaptureRunning) return;
            Interlocked.Increment(ref _arrivalsInFlight);
            Direct3D11CaptureFrame acquired = null;
            Direct3D11CaptureFrame retired = null;
            try
            {
                acquired = sender.TryGetNextFrame();
                if (acquired == null) return;
                long timestamp = acquired.SystemRelativeTime.Ticks;
                lock (_pendingSync)
                {
                    if (!IsCaptureRunning || !ReferenceEquals(sender, _framePool) ||
                        timestamp < _lastOfferedTimestamp) return;
                    // Latest-slot replacement, not event-time dropping: retain
                    // one final changed frame even if WGC emits no further event.
                    _lastOfferedTimestamp = timestamp;
                    _pendingFrameSequence = ++_latestOfferedSequence;
                    retired = _pendingFrame;
                    _pendingFrame = acquired;
                    acquired = null;
                    Monitor.PulseAll(_pendingSync);
                }
            }
            catch (Exception ex) { ReportCaptureFailure(ex); }
            finally
            {
                SafeDispose(ref acquired);
                SafeDispose(ref retired);
                Interlocked.Decrement(ref _arrivalsInFlight);
            }
        }

        private Direct3D11CaptureFrame WaitForPendingFrame(out long sequence)
        {
            sequence = 0;
            lock (_pendingSync)
            {
                while (IsCaptureRunning)
                {
                    if (DirectCommandsReadyLocked()) return null;
                    if (_pendingFrame != null)
                    {
                        int fps = _maxFps;
                        long now = Stopwatch.GetTimestamp();
                        if (_frameDeadline.TryTake(now, fps))
                        {
                            var result = _pendingFrame;
                            sequence = _pendingFrameSequence;
                            _pendingFrame = null;
                            _processingFrame = true;
                            return result;
                        }
                        Monitor.Wait(_pendingSync, DirectRetryWaitLocked(Math.Max(1, _frameDeadline.DelayMilliseconds(now, fps)), rawPending: true));
                    }
                    else
                    {
                        if (DirectRetryReadyLocked()) return null;
                        Monitor.Wait(_pendingSync, DirectRetryWaitLocked(Timeout.Infinite));
                    }
                }
                return null;
            }
        }

        private void CaptureWorker()
        {
            try
            {
                while (IsCaptureRunning)
                {
                    using (var frame = WaitForPendingFrame(out long sequence))
                    {
                        if (frame == null) { if (!IsCaptureRunning) break; ProcessDirectCommands(); continue; }
                        try { ProcessFrame(frame, sequence); }
                        finally { lock (_pendingSync) _processingFrame = false; }
                    }
                }
            }
            catch (Exception ex) { ReportCaptureFailure(ex); }
            finally
            {
                ReleaseDirectWorkerResources();
                if (Interlocked.CompareExchange(ref _cleanupClaimed, 1, 0) == 0)
                    CleanupNativeResources();
            }
        }

        private void ProcessFrame(Direct3D11CaptureFrame frame, long sourceSequence)
        {
            Bitmap bitmap = null;
            bool directHandled = false;
            lock (_sync)
            {
                if (!IsCaptureRunning) return;
                var physical = ResolvePhysical();
                NativeRect nativeRect = ToNativeRect(physical);
                IntPtr monitor = MonitorFromRect(ref nativeRect, MonitorDefaultToNearest);
                if (monitor != _monitor || !TryGetMonitorRect(monitor, out Rectangle currentRect) ||
                    currentRect != _monitorRect || !currentRect.Contains(physical))
                    throw new CaptureSourceChangedException();
                // A monitor crop needs the same physical coordinate space as
                // its selection. A different-sized surface is not proof that
                // resizing the pool changes those coordinates safely.
                if (frame.ContentSize.Width != _frameWidth || frame.ContentSize.Height != _frameHeight ||
                    frame.ContentSize.Width != _monitorRect.Width || frame.ContentSize.Height != _monitorRect.Height)
                    throw new CaptureUnavailableException("GPU capture returned a changed surface size.");
                if (_directEnabled) directHandled = TryProcessDirectFrame(frame, physical, sourceSequence);
                if (!directHandled) { bitmap = CopyCropToBitmap(frame); if (bitmap != null) Interlocked.Increment(ref _cpuBitmapFrameCount); }
                if (!directHandled && !_sourceIdentity.Matches(physical))
                {
                    bitmap?.Dispose();
                    throw new CaptureSourceChangedException();
                }
            }
            if (directHandled) { NotifyDirectPresented(); return; }
            if (bitmap == null) throw new CaptureUnavailableException("GPU capture returned an invalid crop.");
            try
            {
                var handler = FrameArrived;
                if (!IsCaptureRunning || handler == null) return;
                var published = bitmap;
                bitmap = null;
                handler(new LiveCaptureFrameEventArgs(published, true, sourceSequence));
            }
            finally { bitmap?.Dispose(); }
        }

        private void OnCaptureItemClosed(GraphicsCaptureItem sender, object args)
            => ReportCaptureFailure(new CaptureSourceChangedException());

        private void ReportCaptureFailure(Exception error)
        {
            bool deferToDirectWorker;
            lock (_pendingSync)
            {
                if (!_running || Interlocked.Exchange(ref _failureSignaled, 1) != 0) return;
                // Preserve the last accepted surface before handing a direct
                // terminal failure to the UI. No new source pixels are read.
                deferToDirectWorker = _directEnabled && _workerOwnsCleanup;
                if (deferToDirectWorker) _directTerminalFailure = error;
                Monitor.PulseAll(_pendingSync);
            }
            if (!deferToDirectWorker) NotifyCaptureFailure(error);
        }

        private void NotifyCaptureFailure(Exception error)
        {
            if (!(error is CaptureSourceChangedException) && !SourceStillMatches())
                error = new CaptureSourceChangedException();
            Log.Warn("GPU capture frame failed: " + error.Message, "LivePreview");
            try { CaptureFailed?.Invoke(error); }
            catch (Exception ex) { Log.Warn("GPU capture fallback notification failed: " + ex.Message, "LivePreview"); }
        }

        private Bitmap CopyCropToBitmap(Direct3D11CaptureFrame frame)
        {
            Rectangle physical = ResolvePhysical();
            Rectangle crop = new Rectangle(
                physical.Left - _monitorRect.Left,
                physical.Top - _monitorRect.Top,
                physical.Width,
                physical.Height);
            if (crop.Left < 0 || crop.Top < 0 || crop.Right > frame.ContentSize.Width || crop.Bottom > frame.ContentSize.Height)
                return null;

            IntPtr texturePointer = GetDXGIInterface(frame.Surface, Texture2DGuid);
            using (ID3D11Texture2D source = MarshallingHelpers.FromPointer<ID3D11Texture2D>(texturePointer))
            {
                EnsureStagingTexture(crop.Size);
                var sourceBox = new Box(crop.Left, crop.Top, 0, crop.Right, crop.Bottom, 1);
                _context.CopySubresourceRegion(_stagingTexture, 0, 0, 0, 0, source, 0, sourceBox);
                MappedSubresource mapped = _context.Map(
                    _stagingTexture,
                    0,
                    MapMode.Read,
                    Vortice.Direct3D11.MapFlags.None);
                try
                {
                    return CopyMappedBitmap(mapped, crop.Width, crop.Height);
                }
                finally
                {
                    _context.Unmap(_stagingTexture, 0);
                }
            }
        }

        private void EnsureStagingTexture(Size size)
        {
            if (_stagingTexture != null)
            {
                Texture2DDescription current = _stagingTexture.Description;
                if (current.Width == size.Width && current.Height == size.Height) return;
                _stagingTexture.Dispose();
                _stagingTexture = null;
            }

            var description = new Texture2DDescription(
                Format.B8G8R8A8_UNorm,
                size.Width,
                size.Height,
                bindFlags: BindFlags.None,
                usage: ResourceUsage.Staging,
                cpuAccessFlags: CpuAccessFlags.Read);
            _stagingTexture = _device.CreateTexture2D(description);
        }

        private static unsafe Bitmap CopyMappedBitmap(MappedSubresource mapped, int width, int height)
        {
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            try
            {
                BitmapData data = null;
                try
                {
                    data = bitmap.LockBits(
                        new Rectangle(0, 0, width, height),
                        ImageLockMode.WriteOnly,
                        PixelFormat.Format32bppPArgb);
                    int bytesPerRow = checked(width * 4);
                    for (int y = 0; y < height; y++)
                    {
                        byte* source = (byte*)mapped.DataPointer + y * mapped.RowPitch;
                        byte* destination = (byte*)data.Scan0 + y * data.Stride;
                        Buffer.MemoryCopy(source, destination, Math.Abs(data.Stride), bytesPerRow);
                    }
                }
                finally
                {
                    if (data != null) bitmap.UnlockBits(data);
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static NativeRect ToNativeRect(Rectangle rect)
        {
            return new NativeRect
            {
                Left = rect.Left,
                Top = rect.Top,
                Right = rect.Right,
                Bottom = rect.Bottom,
            };
        }

        private static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitor)
        {
            object factory = WindowsRuntimeMarshal.GetActivationFactory(typeof(GraphicsCaptureItem));
            var interop = (IGraphicsCaptureItemInterop)factory;
            Guid iid = GraphicsCaptureItemGuid;
            IntPtr pointer = interop.CreateForMonitor(monitor, ref iid);
            try
            {
                return (GraphicsCaptureItem)Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }

        private static IntPtr GetDXGIInterface(IDirect3DSurface surface, Guid iid)
        {
            var access = (IDirect3DDxgiInterfaceAccess)(object)surface;
            int hr = access.GetInterface(ref iid, out IntPtr result);
            Marshal.ThrowExceptionForHR(hr);
            return result;
        }

        private static bool TryGetMonitorRect(IntPtr monitor, out Rectangle rect)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(monitor, ref info))
            {
                rect = Rectangle.Empty;
                return false;
            }
            rect = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
            return true;
        }

        private static void SafeDispose<T>(ref T value) where T : class, IDisposable
        {
            T current = value;
            value = null;
            try { current?.Dispose(); } catch { }
        }

        public void Dispose()
        {
            Stop();
        }

        [ComImport]
        [Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IGraphicsCaptureItemInterop
        {
            IntPtr CreateForWindow(IntPtr window, ref Guid iid);
            IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
        }

        [ComImport]
        [Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDirect3DDxgiInterfaceAccess
        {
            [PreserveSig]
            int GetInterface(ref Guid iid, out IntPtr result);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRect rect, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice")]
        private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    }
}
