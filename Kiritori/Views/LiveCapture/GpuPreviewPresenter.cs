using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Kiritori.Views.LiveCapture
{
    /// <summary>
    /// Experimental GPU-only preview surface. Every method touching native GPU
    /// resources is capture-worker-affine, including construction and disposal.
    /// The caller owns the shared D3D device/context and HWND. UI requests must
    /// be immutable/coalesced worker commands; this object never reads controls.
    /// No user-facing feature decides a fallback inside this helper.
    /// </summary>
    internal sealed class GpuPreviewPresenter : IDisposable
    {
        private const Format Bgra = Format.B8G8R8A8_UNorm;
        private const int DxgiStillDrawing = unchecked((int)0x887A000A);
        private const int DxgiOccluded = 0x087A0001;
        private const long MaxSourcePixels = 16L * 1024 * 1024;
        private const long MaxOverlayPixels = 16L * 1024 * 1024;
        private readonly int _ownerThread = Thread.CurrentThread.ManagedThreadId;
        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly Size _sourceSize;
        private IDXGIFactory2 _factory;
        private IDXGISwapChain1 _previewChain, _overlayChain;
        private ID3D11Texture2D _pendingCrop, _displayedCrop, _snapshotStage;
        private CompositionDevice _composition;
        private CompositionTarget _target;
        private CompositionVisual _root, _preview, _overlay;
        private Size _layoutSize, _overlaySize;
        private Point _overlayOrigin;
        private bool _overlayAttached, _hasPending, _hasDisplayed, _disposed;
        private long _pendingSequence, _presentedSequence;

        internal long PresentedSequence => Interlocked.Read(ref _presentedSequence);
        internal bool HasPending { get { CheckWorker(); return _hasPending; } }
        internal Size SourceSize => _sourceSize;

        internal GpuPreviewPresenter(ID3D11Device device, ID3D11DeviceContext context,
            IntPtr hwnd, Size sourceSize, Size clientSize)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _context = context ?? throw new ArgumentNullException(nameof(context));
            if (hwnd == IntPtr.Zero) throw new ArgumentException("A live preview HWND is required.", nameof(hwnd));
            ValidateSize(sourceSize, nameof(sourceSize));
            if ((long)sourceSize.Width * sourceSize.Height > MaxSourcePixels)
                throw new NotSupportedException("GPU preview source exceeds experimental texture budget.");
            ValidateSize(clientSize, nameof(clientSize));
            _sourceSize = sourceSize;
            try
            {
                using (var dxgi = device.QueryInterface<IDXGIDevice>())
                using (var adapter = dxgi.GetAdapter())
                {
                    _factory = adapter.GetParent<IDXGIFactory2>();
                    _previewChain = CreateChain(sourceSize, AlphaMode.Ignore);
                    _pendingCrop = CreateTexture(sourceSize, false);
                    _displayedCrop = CreateTexture(sourceSize, false);
                    var iid = typeof(CompositionDevice).GUID;
                    CheckHr(DCompositionCreateDevice(dxgi.NativePointer, ref iid, out IntPtr native));
                    try { _composition = (CompositionDevice)Marshal.GetObjectForIUnknown(native); }
                    finally { Marshal.Release(native); }
                }
                CheckHr(_composition.CreateTargetForHwnd(hwnd, true, out _target));
                CheckHr(_composition.CreateVisual(out _root));
                CheckHr(_composition.CreateVisual(out _preview));
                CheckHr(_composition.CreateVisual(out _overlay));
                CheckHr(_preview.SetContent(_previewChain.NativePointer));
                // Keep low-load legacy bilinear quality on GPU, with exact
                // edges hard-clipped, including tiny and fractional-size crops.
                CheckHr(_preview.SetBitmapInterpolationMode(1));
                CheckHr(_preview.SetBorderMode(1));
                CheckHr(_overlay.SetBitmapInterpolationMode(0));
                CheckHr(_overlay.SetBorderMode(1));
                CheckHr(_root.AddVisual(_preview, true, null));
                CheckHr(_root.AddVisual(_overlay, true, _preview));
                CheckHr(_target.SetRoot(_root));
                SetLayout(clientSize);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static void ValidateSize(Size size, string name)
        {
            // D3D11 maximum 2D texture extent. Fail closed and let the caller
            // retain the already-supported bitmap/GDI path for other sizes.
            if (size.Width <= 0 || size.Height <= 0 || size.Width > 16384 || size.Height > 16384)
                throw new ArgumentOutOfRangeException(name);
        }
        private void CheckWorker()
        {
            if (Thread.CurrentThread.ManagedThreadId != _ownerThread)
                throw new InvalidOperationException("GpuPreviewPresenter can only be used by its capture worker.");
            if (_disposed) throw new ObjectDisposedException(nameof(GpuPreviewPresenter));
        }
        private IDXGISwapChain1 CreateChain(Size size, AlphaMode alpha)
        {
            // CreateSwapChainForComposition requires Stretch + FlipSequential.
            var description = new SwapChainDescription1
            {
                Width = size.Width, Height = size.Height, Format = Bgra,
                Stereo = false, BufferCount = 2, SampleDescription = new SampleDescription(1, 0),
                Usage = Usage.RenderTargetOutput, Scaling = Scaling.Stretch,
                SwapEffect = SwapEffect.FlipSequential, AlphaMode = alpha, Flags = SwapChainFlags.None
            };
            return _factory.CreateSwapChainForComposition(_device, description);
        }
        private ID3D11Texture2D CreateTexture(Size size, bool staging)
        {
            // Vortice 1.9.143 defaults mipLevels=0 (full chain). DXGI backbuffer
            // has one mip; CopyResource requires identical subresource topology.
            return _device.CreateTexture2D(new Texture2DDescription(Bgra, size.Width, size.Height,
                mipLevels: 1, arraySize: 1, bindFlags: BindFlags.None,
                usage: staging ? ResourceUsage.Staging : ResourceUsage.Default,
                cpuAccessFlags: staging ? CpuAccessFlags.Read : CpuAccessFlags.None));
        }

        // Physical client dimensions only. No texture allocation or CPU readback
        // on resize: DirectComposition scales the fixed source resolution visual.
        internal void SetLayout(Size clientSize)
        {
            CheckWorker(); ValidateSize(clientSize, nameof(clientSize));
            if (_layoutSize == clientSize) return;
            var matrix = new Matrix3x2Data
            {
                M11 = (float)clientSize.Width / _sourceSize.Width,
                M22 = (float)clientSize.Height / _sourceSize.Height
            };
            var clip = new FloatRect { Right = clientSize.Width, Bottom = clientSize.Height };
            CheckHr(_preview.SetTransform(ref matrix));
            CheckHr(_root.SetClip(ref clip));
            CheckHr(_composition.Commit());
            _layoutSize = clientSize;
        }

        /// <summary>Copy a source crop owned by the active WGC frame while valid.
        /// The caller must already validate capture identity and generation.</summary>
        internal bool OfferFrame(ID3D11Texture2D source, Box crop, long sequence)
        {
            CheckWorker();
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (sequence <= 0) throw new ArgumentOutOfRangeException(nameof(sequence));
            if (sequence <= _presentedSequence || (_hasPending && sequence <= _pendingSequence)) return false;
            var desc = source.Description;
            if (desc.Format != Bgra || desc.SampleDescription.Count != 1 || crop.Left < 0 || crop.Top < 0 ||
                crop.Right > desc.Width || crop.Bottom > desc.Height || crop.Front != 0 || crop.Back != 1 ||
                crop.Right - crop.Left != _sourceSize.Width || crop.Bottom - crop.Top != _sourceSize.Height)
                throw new ArgumentException("Source crop no longer matches GPU preview allocation.", nameof(crop));
            _context.CopySubresourceRegion(_pendingCrop, 0, 0, 0, 0, source, 0, crop);
            _hasPending = true;
            _pendingSequence = sequence;
            return true;
        }

        /// <summary>Try once, no wait / no UI-thread blocking. A busy/occluded
        /// chain retains the newest pending crop for a paced worker retry even
        /// if WGC emits no further event. Newer offers replace it in-place.</summary>
        internal bool TryPresentPending()
        {
            CheckWorker();
            if (!_hasPending) return false;
            using (var backBuffer = _previewChain.GetBuffer<ID3D11Texture2D>(0))
                _context.CopyResource(backBuffer, _pendingCrop);
            if (!TryPresent(_previewChain)) return false;
            var previous = _displayedCrop;
            _displayedCrop = _pendingCrop;
            _pendingCrop = previous;
            _hasDisplayed = true;
            Interlocked.Exchange(ref _presentedSequence, _pendingSequence);
            _hasPending = false;
            return true;
        }
        private static bool TryPresent(IDXGISwapChain1 chain)
        {
            var result = chain.Present(0, PresentFlags.DoNotWait);
            int hr = result.Code;
            if (hr == 0) return true;
            if (hr == DxgiStillDrawing || hr == DxgiOccluded) return false;
            result.CheckError();
            throw new InvalidOperationException("Unexpected DXGI present status 0x" + hr.ToString("X8"));
        }

        /// <summary>Drop any not-yet-presented crop on pause/retire. The last
        /// accepted preview and source-sized snapshot stay frozen.</summary>
        internal void DiscardPending() { CheckWorker(); _hasPending = false; }

        // Demand-driven export only. A bitmap is never created for ordinary
        // preview frames. Call on worker and transfer result ownership to UI.
        internal Bitmap CopyLastPresentedBitmap()
        {
            CheckWorker();
            return !_hasDisplayed ? null : CopyTextureBitmap(_displayedCrop);
        }

        // CPU handoff only: an offered texture may be newer than the frozen
        // displayed texture (pause / pacing / busy swapchain). Preserve both
        // identities and never present this newer crop just to export it.
        internal Bitmap CopyPendingBitmap(out long sequence)
        {
            CheckWorker();
            sequence = _hasPending ? _pendingSequence : 0;
            return _hasPending ? CopyTextureBitmap(_pendingCrop) : null;
        }

        private unsafe Bitmap CopyTextureBitmap(ID3D11Texture2D texture)
        {
            if (_snapshotStage == null) _snapshotStage = CreateTexture(_sourceSize, true);
            _context.CopyResource(_snapshotStage, texture);
            var mapped = _context.Map(_snapshotStage, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            Bitmap bitmap = null;
            try
            {
                bitmap = new Bitmap(_sourceSize.Width, _sourceSize.Height, PixelFormat.Format32bppPArgb);
                var data = bitmap.LockBits(new Rectangle(Point.Empty, _sourceSize), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    int bytes = checked(_sourceSize.Width * 4);
                    for (int y = 0; y < _sourceSize.Height; y++)
                        Buffer.MemoryCopy((byte*)mapped.DataPointer + y * mapped.RowPitch,
                            (byte*)data.Scan0 + y * data.Stride, Math.Abs(data.Stride), bytes);
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap?.Dispose(); throw; }
            finally { _context.Unmap(_snapshotStage, 0); }
        }

        /// <summary>Update a device-pixel, premultiplied alpha HUD patch only
        /// when its state/layout changed. Caller transfers a stable bitmap to
        /// worker and owns/disposes it after call; no WinForms access here.
        /// Returning false means retry newest HUD state or explicitly fallback,
        /// never silently claim that a missed overlay became visible.</summary>
        internal bool TryUpdateOverlay(Bitmap overlay, Point clientOrigin)
        {
            CheckWorker();
            if (overlay == null) { HideOverlay(); return true; }
            ValidateSize(overlay.Size, nameof(overlay));
            if ((long)overlay.Width * overlay.Height > MaxOverlayPixels ||
                overlay.PixelFormat != PixelFormat.Format32bppPArgb)
                throw new NotSupportedException("GPU HUD requires a bounded premultiplied BGRA bitmap.");
            bool replacement = _overlayChain == null || _overlaySize != overlay.Size;
            IDXGISwapChain1 chain = replacement ? CreateChain(overlay.Size, AlphaMode.Premultiplied) : _overlayChain;
            try
            {
                using (var buffer = chain.GetBuffer<ID3D11Texture2D>(0))
                {
                    var data = overlay.LockBits(new Rectangle(Point.Empty, overlay.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        if (data.Stride <= 0) throw new NotSupportedException("GPU HUD requires positive-stride premultiplied BGRA.");
                        _context.UpdateSubresource(buffer, 0, null, data.Scan0, data.Stride, 0);
                    }
                    finally { overlay.UnlockBits(data); }
                }
                if (!TryPresent(chain)) return false;
                if (replacement || !_overlayAttached || _overlayOrigin != clientOrigin)
                {
                    CheckHr(_overlay.SetOffsetX(clientOrigin.X));
                    CheckHr(_overlay.SetOffsetY(clientOrigin.Y));
                    CheckHr(_overlay.SetContent(chain.NativePointer));
                    CheckHr(_composition.Commit());
                }
                if (replacement)
                {
                    var old = _overlayChain;
                    _overlayChain = chain;
                    _overlaySize = overlay.Size;
                    old?.Dispose();
                }
                _overlayAttached = true;
                _overlayOrigin = clientOrigin;
                return true;
            }
            finally
            {
                if (replacement && !ReferenceEquals(chain, _overlayChain)) chain.Dispose();
            }
        }
        internal void HideOverlay()
        {
            CheckWorker();
            if (!_overlayAttached) return;
            CheckHr(_overlay.SetContent(IntPtr.Zero));
            CheckHr(_composition.Commit());
            _overlayAttached = false; // reuse one bounded chain if the HUD returns
        }

        public void Dispose()
        {
            if (Thread.CurrentThread.ManagedThreadId != _ownerThread)
                throw new InvalidOperationException("Dispose GPU preview on its capture worker after retiring delivery.");
            if (_disposed) return;
            _disposed = true;
            // Best-effort native detach even after device removal/TDR. Do not
            // synchronously wait for DWM/compositor teardown on the UI thread.
            try { _target?.SetRoot(null); } catch { }
            try { _overlay?.SetContent(IntPtr.Zero); } catch { }
            try { _preview?.SetContent(IntPtr.Zero); } catch { }
            try { _root?.RemoveAllVisuals(); } catch { }
            try { _composition?.Commit(); } catch { }
            ReleaseCom(ref _overlay); ReleaseCom(ref _preview); ReleaseCom(ref _root);
            ReleaseCom(ref _target); ReleaseCom(ref _composition);
            Release(ref _overlayChain); Release(ref _previewChain);
            Release(ref _snapshotStage); Release(ref _displayedCrop); Release(ref _pendingCrop); Release(ref _factory);
        }
        private static void Release<T>(ref T value) where T : class, IDisposable
        { T old = value; value = null; try { old?.Dispose(); } catch { } }
        private static void ReleaseCom<T>(ref T value) where T : class
        { T old = value; value = null; try { if (old != null) Marshal.FinalReleaseComObject(old); } catch { } }
        private static void CheckHr(int hr) { Marshal.ThrowExceptionForHR(hr); }

        // Windows SDK 10.0.26100.0 dcomp.h, native MSVC x64 virtual-call
        // disassembly confirms reversed overload order (not textual header order).
        [StructLayout(LayoutKind.Sequential)] private struct Matrix3x2Data { public float M11, M12, M21, M22, M31, M32; }
        [StructLayout(LayoutKind.Sequential)] private struct FloatRect { public float Left, Top, Right, Bottom; }
        [ComImport, Guid("C37EA93A-E7AA-450D-B16F-9746CB0407F3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface CompositionDevice
        {
            [PreserveSig] int Commit();
            [PreserveSig] int WaitForCommitCompletion();
            [PreserveSig] int GetFrameStatistics(IntPtr statistics);
            [PreserveSig] int CreateTargetForHwnd(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool topmost, out CompositionTarget target);
            [PreserveSig] int CreateVisual(out CompositionVisual visual);
        }
        [ComImport, Guid("eacdd04c-117e-4e17-88f4-d1b12b0e3d89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface CompositionTarget { [PreserveSig] int SetRoot(CompositionVisual visual); }
        [ComImport, Guid("4d93059d-097b-4651-9a60-f0f25116e2f3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface CompositionVisual
        {
            [PreserveSig] int SetOffsetXAnimation(IntPtr animation); // 3
            [PreserveSig] int SetOffsetX(float x);                    // 4
            [PreserveSig] int SetOffsetYAnimation(IntPtr animation); // 5
            [PreserveSig] int SetOffsetY(float y);                    // 6
            [PreserveSig] int SetTransformObject(IntPtr transform);  // 7
            [PreserveSig] int SetTransform(ref Matrix3x2Data matrix);// 8
            [PreserveSig] int SetTransformParent(CompositionVisual visual);
            [PreserveSig] int SetEffect(IntPtr effect);
            [PreserveSig] int SetBitmapInterpolationMode(int mode);
            [PreserveSig] int SetBorderMode(int mode);
            [PreserveSig] int SetClipObject(IntPtr clip);             // 13
            [PreserveSig] int SetClip(ref FloatRect rect);           // 14
            [PreserveSig] int SetContent(IntPtr content);            // 15
            [PreserveSig] int AddVisual(CompositionVisual visual, [MarshalAs(UnmanagedType.Bool)] bool above, CompositionVisual reference);
            [PreserveSig] int RemoveVisual(CompositionVisual visual);
            [PreserveSig] int RemoveAllVisuals();
            [PreserveSig] int SetCompositeMode(int mode);
        }
        [DllImport("dcomp.dll")]
        private static extern int DCompositionCreateDevice(IntPtr dxgiDevice, ref Guid iid, out IntPtr compositionDevice);
    }
}
