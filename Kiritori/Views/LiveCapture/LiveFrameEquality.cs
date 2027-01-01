using System;
using System.Drawing;
using System.Drawing.Imaging;

namespace Kiritori.Views.LiveCapture
{
    internal static class LiveFrameEquality
    {
        // Approximate hash can avoid this scan when a sampled pixel changed,
        // but cannot prove identity. Compare the full pixel rows otherwise.
        internal static unsafe bool SamePixels(Bitmap first, Bitmap second)
        {
            if (ReferenceEquals(first, second)) return true;
            if (first == null || second == null || first.Size != second.Size) return false;
            BitmapData a = null, b = null;
            try
            {
                Rectangle rect = new Rectangle(Point.Empty, first.Size);
                a = first.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                b = second.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                int bytes = checked(rect.Width * 4);
                for (int y = 0; y < rect.Height; y++)
                {
                    byte* ap = ((byte*)a.Scan0) + (long)y * a.Stride;
                    byte* bp = ((byte*)b.Scan0) + (long)y * b.Stride;
                    int x = 0;
                    for (; x <= bytes-8; x += 8)
                        if (*(ulong*)(ap+x) != *(ulong*)(bp+x)) return false;
                    for (; x < bytes; x++)
                        if (ap[x] != bp[x]) return false;
                }
                return true;
            }
            catch { return false; } // render when equality cannot be proved
            finally
            {
                if (b != null) second.UnlockBits(b);
                if (a != null) first.UnlockBits(a);
            }
        }
    }
}
