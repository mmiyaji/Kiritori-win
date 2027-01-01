using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace Kiritori.Views.Capture
{
    // The capture surface and input coordinates share one immutable physical
    // desktop topology. A monitor device is identified independently of its
    // enumeration order or the HWND's current DPI.
    internal sealed class DisplayCaptureTopology
    {
        internal sealed class Monitor
        {
            public readonly string Device;
            public readonly Rectangle Bounds;
            public readonly IntPtr Handle;
            public readonly bool Primary;
            public readonly int ScalePercent;
            public Monitor(string device, Rectangle bounds, IntPtr handle, bool primary, int scalePercent = 0)
            {
                Device = device; Bounds = bounds; Handle = handle; Primary = primary; ScalePercent = scalePercent;
            }
        }

        public readonly Rectangle Bounds;
        internal readonly Monitor[] Monitors;

        internal DisplayCaptureTopology(IEnumerable<Monitor> monitors)
        {
            Monitors = monitors.OrderByDescending(m => m.Primary)
                .ThenBy(m => m.Device, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Bounds.X).ThenBy(m => m.Bounds.Y).ToArray();
            if (Monitors.Length == 0 || Monitors.Any(m => string.IsNullOrEmpty(m.Device) ||
                m.Bounds.Width <= 0 || m.Bounds.Height <= 0))
                throw new InvalidOperationException("No valid display topology.");
            Bounds = Monitors.Select(m => m.Bounds).Aggregate(Rectangle.Union);
        }

        public bool SameAs(DisplayCaptureTopology other)
        {
            if (other == null || Bounds != other.Bounds || Monitors.Length != other.Monitors.Length) return false;
            for (int i = 0; i < Monitors.Length; i++)
            {
                var a = Monitors[i]; var b = other.Monitors[i];
                if (a.Handle != b.Handle || a.Primary != b.Primary || a.Bounds != b.Bounds || a.ScalePercent != b.ScalePercent ||
                    !StringComparer.OrdinalIgnoreCase.Equals(a.Device, b.Device)) return false;
            }
            return true;
        }

        internal Point BitmapOffset(Monitor monitor) =>
            new Point(monitor.Bounds.Left - Bounds.Left, monitor.Bounds.Top - Bounds.Top);

        public static DisplayCaptureTopology Read()
        {
            var old = Native.SetThreadDpiAwarenessContext(new IntPtr(-4)); // PMv2
            if (old == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var monitors = new List<Monitor>();
                bool failed = false;
                Native.MonitorEnum callback = (IntPtr handle, IntPtr dc, ref Native.RECT rect, IntPtr data) =>
                {
                    var info = new Native.MONITORINFOEX { Size = Marshal.SizeOf(typeof(Native.MONITORINFOEX)) };
                    if (!Native.GetMonitorInfo(handle, ref info)) { failed = true; return false; }
                    // The current monitor's display-device DC uses local (0,0).
                    // Screen coordinates come from this same enumeration.
                    var bounds = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
                    int scale = 0;
                    try
                    {
                        if (Native.GetScaleFactorForMonitor(handle, out int value) == 0) scale = value;
                    }
                    catch (EntryPointNotFoundException) { }
                    catch (DllNotFoundException) { }
                    monitors.Add(new Monitor(info.Device, bounds, handle, (info.Flags & 1) != 0, scale));
                    return true;
                };
                if (!Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero) || failed)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return new DisplayCaptureTopology(monitors);
            }
            finally { Native.SetThreadDpiAwarenessContext(old); }
        }

        // One fresh device context per monitor, placed by physical desktop
        // coordinates. Never use a cached screen/desktop DC or assume that
        // DISPLAY1 is the primary/leftmost monitor.
        public Bitmap Capture()
        {
            var old = Native.SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (old == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return Compose(CopyMonitor); }
            finally { Native.SetThreadDpiAwarenessContext(old); }
        }

        internal Bitmap Compose(Action<Graphics, Monitor, Point> copy)
        {
            var bitmap = new Bitmap(Bounds.Width, Bounds.Height, PixelFormat.Format32bppRgb);
            try
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Black);
                    // Mirroring can expose the same desktop rectangle twice.
                    // Capture it once, preferring the primary logical display.
                    var seen = new HashSet<Rectangle>();
                    foreach (var monitor in Monitors)
                    {
                        if (!seen.Add(monitor.Bounds)) continue;
                        copy(g, monitor, BitmapOffset(monitor));
                    }
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        private static void CopyMonitor(Graphics graphics, Monitor monitor, Point offset)
        {
            IntPtr source = Native.CreateDC("DISPLAY", monitor.Device, null, IntPtr.Zero);
            if (source == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Display device changed or unavailable.");
            try
            {
                // Detect a resolution/orientation change between enumeration and
                // the fresh DC. Never publish a partially captured bitmap.
                if (Native.GetDeviceCaps(source, 8) != monitor.Bounds.Width ||
                    Native.GetDeviceCaps(source, 10) != monitor.Bounds.Height)
                    throw new InvalidOperationException("Display size changed during capture.");
                IntPtr dest = graphics.GetHdc();
                bool copied;
                try
                {
                    copied = Native.BitBlt(dest, offset.X, offset.Y, monitor.Bounds.Width, monitor.Bounds.Height,
                        source, 0, 0, 0x00CC0020);
                }
                finally { graphics.ReleaseHdc(dest); }
                // A cross-adapter BitBlt may fail. Use a memory DC compatible
                // with this exact display, not another display's desktop DC.
                if (!copied) CopyThroughDeviceDib(graphics, source, monitor.Bounds.Size, offset);
            }
            finally { Native.DeleteDC(source); }
        }

        private static void CopyThroughDeviceDib(Graphics dest, IntPtr source, Size size, Point offset)
        {
            var info = new Native.BITMAPINFOHEADER
            {
                Size = (uint)Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER)),
                Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32
            };
            IntPtr memory = Native.CreateCompatibleDC(source);
            if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr dib = IntPtr.Zero, previous = IntPtr.Zero;
            try
            {
                dib = Native.CreateDIBSection(source, ref info, 0, out IntPtr pixels, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || pixels == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                previous = Native.SelectObject(memory, dib);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!Native.BitBlt(memory, 0, 0, size.Width, size.Height, source, 0, 0, 0x00CC0020))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!Native.GdiFlush()) throw new Win32Exception(Marshal.GetLastWin32Error());
                using (var image = new Bitmap(size.Width, size.Height, checked(size.Width * 4), PixelFormat.Format32bppRgb, pixels))
                    dest.DrawImageUnscaled(image, offset);
            }
            finally
            {
                if (previous != IntPtr.Zero && previous != new IntPtr(-1)) Native.SelectObject(memory, previous);
                if (dib != IntPtr.Zero) Native.DeleteObject(dib);
                Native.DeleteDC(memory);
            }
        }

        private static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct RECT { public int Left, Top, Right, Bottom; }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct MONITORINFOEX
            {
                public int Size;
                public RECT Monitor, Work;
                public uint Flags;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
            }
            public delegate bool MonitorEnum(IntPtr monitor, IntPtr dc, ref RECT rect, IntPtr data);
            [DllImport("user32.dll", SetLastError = true)]
            public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr rect, MonitorEnum fn, IntPtr data);
            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
            [DllImport("shcore.dll")] public static extern int GetScaleFactorForMonitor(IntPtr monitor, out int scale);
            [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr CreateDC(string driver, string device, string output, IntPtr mode);
            [DllImport("gdi32.dll")] public static extern int GetDeviceCaps(IntPtr dc, int index);
            [DllImport("gdi32.dll", SetLastError = true)]
            public static extern bool BitBlt(IntPtr dest, int x, int y, int w, int h, IntPtr source, int sx, int sy, uint operation);
            [StructLayout(LayoutKind.Sequential)]
            public struct BITMAPINFOHEADER
            {
                public uint Size;
                public int Width, Height;
                public ushort Planes, BitCount;
                public uint Compression, SizeImage;
                public int XPelsPerMeter, YPelsPerMeter;
                public uint ClrUsed, ClrImportant;
            }
            [DllImport("gdi32.dll", SetLastError = true)]
            public static extern IntPtr CreateCompatibleDC(IntPtr source);
            [DllImport("gdi32.dll", SetLastError = true)]
            public static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
            [DllImport("gdi32.dll", SetLastError = true)]
            public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
            [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
            [DllImport("gdi32.dll")] public static extern bool GdiFlush();
            [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        }
    }
}
