using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Kiritori.Services.Ocr
{
    internal static class GlmOcrInput
    {
        // Only detect exact uniform pixels, not near-empty or low contrast
        // images which can contain meaningful punctuation or faint text.
        internal static bool IsUniform(Bitmap flattened)
        {
            if (flattened == null) throw new ArgumentNullException(nameof(flattened));
            if (flattened.PixelFormat != PixelFormat.Format24bppRgb)
                throw new ArgumentException("Expected flattened 24-bit image.", nameof(flattened));
            BitmapData data = flattened.LockBits(new Rectangle(0, 0, flattened.Width, flattened.Height),
                ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                var row = new byte[checked(flattened.Width * 3)];
                Marshal.Copy(data.Scan0, row, 0, row.Length);
                byte b = row[0], g = row[1], r = row[2];
                for (int y = 0; y < flattened.Height; y++)
                {
                    if (y != 0) Marshal.Copy(IntPtr.Add(data.Scan0, checked(y * data.Stride)), row, 0, row.Length);
                    for (int x = 0; x < row.Length; x += 3)
                        if (row[x] != b || row[x + 1] != g || row[x + 2] != r) return false;
                }
                return true;
            }
            finally { flattened.UnlockBits(data); }
        }
    }
}
