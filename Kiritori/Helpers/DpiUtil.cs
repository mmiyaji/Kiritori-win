using System;
using System.Drawing;

namespace Kiritori.Helpers
{
    internal static class DpiUtil
    {
        // A PMv2 window, native capture API and the virtual desktop all use
        // physical pixels. Never scale the absolute desktop origin or crop
        // by one monitor's DPI; mixed-monitor layouts have no single scale.
        internal static Rectangle ResolvePhysicalCapture(Rectangle explicitPhysical, Rectangle captureRectPhysical)
            => !explicitPhysical.IsEmpty ? explicitPhysical : captureRectPhysical;

        // 100% zoom means one displayed pixel per captured pixel regardless
        // of the display's Windows UI scaling setting.
        internal static Size ZoomPhysicalSize(Rectangle source, float zoom)
            => new Size(Math.Max(1, (int)Math.Round(source.Width * (double)zoom)),
                        Math.Max(1, (int)Math.Round(source.Height * (double)zoom)));
    }
}
