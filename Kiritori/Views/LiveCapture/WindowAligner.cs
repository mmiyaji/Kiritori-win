using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Kiritori.Views.LiveCapture
{
    internal static class WindowAligner
    {
        // In a PMv2 process both HWND and target coordinates are physical.
        // Moving to a monitor can change non-client insets; remeasure rather
        // than converting the absolute origin through a DPI ratio.
        public static void AlignClientTopLeftPhysical(Form form, Point target)
        {
            var handle = form.Handle;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var client = new POINT();
                if (!ClientToScreen(handle, ref client) || !GetWindowRect(handle, out RECT window)) return;
                int dx = target.X - client.X, dy = target.Y - client.Y;
                if (dx == 0 && dy == 0) return;
                if (!SetWindowPos(handle, IntPtr.Zero, window.Left + dx, window.Top + dy, 0, 0,
                    0x0001 | 0x0004 | 0x0010)) return; // NOSIZE | NOZORDER | NOACTIVATE
            }
        }

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref POINT point);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int w, int h, uint flags);
    }
}
