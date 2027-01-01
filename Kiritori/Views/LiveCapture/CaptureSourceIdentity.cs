using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using Kiritori.Views.Capture;

namespace Kiritori.Views.LiveCapture
{
    internal sealed class CaptureSourceChangedException : InvalidOperationException
    {
        internal CaptureSourceChangedException() : base("The capture display changed; select the capture area again.") { }
    }

    internal sealed class CaptureUnavailableException : InvalidOperationException
    {
        internal CaptureUnavailableException(string message) : base(message) { }
    }

    // Snapshot all physical displays intersecting the selected region. Do not
    // assume a physical rectangle still identifies the same display after a
    // display topology transition (including a same-size relocation).
    internal sealed class CaptureSourceIdentity
    {
        private readonly Rectangle _region;
        private readonly List<Display> _displays;
        private readonly Func<Rectangle, List<Display>> _read;
        private CaptureSourceIdentity(Rectangle region, List<Display> displays, Func<Rectangle, List<Display>> read)
        { _region = region; _displays = displays; _read = read; }

        internal static CaptureSourceIdentity Capture(Rectangle physical) => Capture(physical, ReadDisplays);

        // Use the immutable topology which produced the selection image. A
        // fresh enumeration in OnLoad alone would bless a monitor replacement
        // that happened after the user completed that selection.
        internal static CaptureSourceIdentity FromSelection(Rectangle physical, DisplayCaptureTopology topology)
        {
            if (topology == null) throw new CaptureSourceChangedException();
            var selected = new List<Display>();
            foreach (var m in topology.Monitors)
                selected.Add(new Display { Handle = m.Handle, Name = m.Device, Bounds = m.Bounds });
            var relevant = Relevant(selected, physical);
            if (physical.Width <= 0 || physical.Height <= 0 || relevant.Count == 0)
                throw new CaptureSourceChangedException();
            return new CaptureSourceIdentity(physical, relevant, ReadDisplays);
        }

        internal static CaptureSourceIdentity Capture(Rectangle physical, Func<Rectangle, List<Display>> read)
        {
            if (physical.Width <= 0 || physical.Height <= 0) throw new CaptureSourceChangedException();
            var displays = Relevant(read(physical), physical);
            if (displays.Count == 0) throw new CaptureSourceChangedException();
            return new CaptureSourceIdentity(physical, displays, read);
        }

        internal bool Matches(Rectangle physical)
        {
            if (physical != _region) return false;
            try
            {
                var current = Relevant(_read(physical), physical);
                if (current.Count != _displays.Count) return false;
                for (int i = 0; i < current.Count; i++)
                    if (!current[i].Equals(_displays[i])) return false;
                return true;
            }
            catch { return false; } // unable to verify is not safe fallback
        }

        internal struct Display : IEquatable<Display>
        {
            internal IntPtr Handle;
            internal string Name;
            internal Rectangle Bounds;
            public bool Equals(Display other)
                => Handle == other.Handle && Bounds == other.Bounds && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static List<Display> Relevant(List<Display> displays, Rectangle region)
        {
            if (displays == null) throw new CaptureSourceChangedException();
            var relevant = displays.FindAll(x => x.Bounds.IntersectsWith(region));
            relevant.Sort((a,b) => a.Handle.ToInt64().CompareTo(b.Handle.ToInt64()));
            return relevant;
        }

        private static List<Display> ReadDisplays(Rectangle region)
        {
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (previous == IntPtr.Zero) throw new CaptureSourceChangedException();
            try { return ReadPhysicalDisplays(region); }
            finally { SetThreadDpiAwarenessContext(previous); }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        private static List<Display> ReadPhysicalDisplays(Rectangle region)
        {
            var displays = new List<Display>();
            bool infoFailed = false;
            MonitorEnumProc callback = (IntPtr h, IntPtr dc, ref NativeRect rc, IntPtr data) =>
            {
                Rectangle bounds = Rectangle.FromLTRB(rc.Left, rc.Top, rc.Right, rc.Bottom);
                if (!bounds.IntersectsWith(region)) return true;
                var info = new MonitorInfoEx { Size = Marshal.SizeOf(typeof(MonitorInfoEx)) };
                if (!GetMonitorInfo(h, ref info)) { infoFailed = true; return false; }
                displays.Add(new Display
                {
                    Handle = h, Name = info.Device,
                    Bounds = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom)
                });
                return true;
            };
            if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero) || infoFailed)
                throw new CaptureSourceChangedException();
            return displays;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            internal int Size;
            internal NativeRect Monitor, Work;
            internal uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)]
            internal string Device;
        }
        private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref NativeRect bounds, IntPtr data);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    }
}
