using System;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Kiritori
{
    // Set interpolation BEFORE PictureBox draws its image, not in a Paint
    // handler (which runs after the image). Keep overlays in their existing
    // Paint handlers and never change the original/export bitmap.
    internal sealed class SnapViewportPictureBox : PictureBox
    {
        private bool _interactiveScaling;
        private const long ResponsiveBilinearPixelLimit = 256L * 1024;
        private const long HighQualityPixelLimit = 16L * 1024 * 1024;

        internal SnapViewportPictureBox()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);
        }

        internal bool SetInteractiveScaling(bool interactive)
        {
            if (_interactiveScaling == interactive) return false;
            _interactiveScaling = interactive;
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var image = Image;
            bool scaled = image != null && SizeMode != PictureBoxSizeMode.Normal &&
                SizeMode != PictureBoxSizeMode.CenterImage && SizeMode != PictureBoxSizeMode.AutoSize &&
                (image.Width != ClientSize.Width || image.Height != ClientSize.Height);
            long pixels = Math.Max(1L, (long)ClientSize.Width * ClientSize.Height);
            // Large motion uses fast nearest-neighbor sampling to keep the UI
            // queue responsive; small motions can afford bilinear. At rest
            // bounded viewports use high-quality bicubic, without a second
            // full-size bitmap allocation on each keyboard zoom.
            var mode = !scaled ? InterpolationMode.NearestNeighbor :
                _interactiveScaling ? (pixels <= ResponsiveBilinearPixelLimit
                    ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor) :
                pixels <= HighQualityPixelLimit ? InterpolationMode.HighQualityBicubic : InterpolationMode.Bilinear;
            e.Graphics.InterpolationMode = mode;
            e.Graphics.PixelOffsetMode = scaled ? PixelOffsetMode.Half : PixelOffsetMode.None;
            e.Graphics.CompositingQuality = _interactiveScaling ? CompositingQuality.HighSpeed : CompositingQuality.Default;
            base.OnPaint(e);
        }
    }
}
