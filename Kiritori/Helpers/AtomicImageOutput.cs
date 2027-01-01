using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;

namespace Kiritori.Helpers
{
    internal enum ImageOutputFormat { Png, Jpeg, Bmp }
    internal enum ImageOutputFormatError { None, UnsupportedFilter, UnsupportedExtension, ExtensionMismatch }

    internal static class AtomicImageOutput
    {
        internal const int PngFilterIndex = 1;
        internal const int JpegFilterIndex = 2;
        internal const int BmpFilterIndex = 3;
        internal const long JpegQuality = 92L;

        internal static bool TryGetFormatFromExtension(string path, out ImageOutputFormat format)
        {
            format = ImageOutputFormat.Png;
            if (string.IsNullOrWhiteSpace(path)) return false;
            string extension;
            try { extension = Path.GetExtension(path); }
            catch (ArgumentException) { return false; }
            switch (extension?.ToLowerInvariant())
            {
                case ".png": format = ImageOutputFormat.Png; return true;
                case ".jpg":
                case ".jpeg": format = ImageOutputFormat.Jpeg; return true;
                case ".bmp": format = ImageOutputFormat.Bmp; return true;
                default: return false;
            }
        }

        internal static bool TryResolveDialogFormat(string path, int filterIndex,
            out ImageOutputFormat format, out ImageOutputFormatError error)
        {
            format = ImageOutputFormat.Png;
            switch (filterIndex)
            {
                case PngFilterIndex: format = ImageOutputFormat.Png; break;
                case JpegFilterIndex: format = ImageOutputFormat.Jpeg; break;
                case BmpFilterIndex: format = ImageOutputFormat.Bmp; break;
                default: error = ImageOutputFormatError.UnsupportedFilter; return false;
            }
            // The native SaveFileDialog appends a filter-specific extension
            // when omitted. Never append or change it after overwrite approval.
            if (!TryGetFormatFromExtension(path, out var actual))
            {
                error = ImageOutputFormatError.UnsupportedExtension;
                return false;
            }
            if (actual != format)
            {
                error = ImageOutputFormatError.ExtensionMismatch;
                return false;
            }
            error = ImageOutputFormatError.None;
            return true;
        }

        internal static string FormatExtensions(ImageOutputFormat format)
        {
            switch (format)
            {
                case ImageOutputFormat.Png: return ".png";
                case ImageOutputFormat.Jpeg: return ".jpg / .jpeg";
                case ImageOutputFormat.Bmp: return ".bmp";
                default: throw new ArgumentOutOfRangeException(nameof(format));
            }
        }

        internal static void SavePng(Bitmap image, string path, bool overwrite)
            => Save(image, path, ImageOutputFormat.Png, overwrite);

        internal static void Save(Bitmap image, string path, ImageOutputFormat format, bool overwrite)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            if (!Enum.IsDefined(typeof(ImageOutputFormat), format))
                throw new ArgumentOutOfRangeException(nameof(format));
            // Enforce the format contract here as well as in the dialog. No
            // callers can accidentally publish PNG data under a JPEG filename.
            if (!TryGetFormatFromExtension(path, out var actual) || actual != format)
                throw new ArgumentException("The filename extension must match the image encoding format.", nameof(path));

            Write(path, overwrite, stream => Encode(image, format, stream));
        }

        private static void Encode(Bitmap image, ImageOutputFormat format, Stream stream)
        {
            if (format == ImageOutputFormat.Png)
            {
                image.Save(stream, ImageFormat.Png);
                return;
            }
            // JPEG has no alpha; BMP readers interpret 32-bit alpha
            // inconsistently. Composite transparent areas onto white once,
            // keep dimensions and explicitly encode opaque 24-bit RGB.
            using (var opaque = FlattenForOpaqueFormat(image))
            {
                if (format == ImageOutputFormat.Bmp)
                {
                    opaque.Save(stream, ImageFormat.Bmp);
                    return;
                }

                ImageCodecInfo jpeg = null;
                foreach (var encoder in ImageCodecInfo.GetImageEncoders())
                    if (encoder.FormatID == ImageFormat.Jpeg.Guid) { jpeg = encoder; break; }
                if (jpeg == null) throw new NotSupportedException("The system JPEG encoder is unavailable.");
                using (var settings = new EncoderParameters(1))
                {
                    settings.Param[0] = new EncoderParameter(Encoder.Quality, JpegQuality);
                    opaque.Save(stream, jpeg, settings);
                }
            }
        }

        private static Bitmap FlattenForOpaqueFormat(Bitmap image)
        {
            var opaque = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);
            try
            {
                // Keep sensible source DPI metadata when present. Some imported
                // images report zero/invalid resolution; use the bitmap default.
                float xDpi = image.HorizontalResolution, yDpi = image.VerticalResolution;
                if (xDpi > 0 && yDpi > 0 && !float.IsInfinity(xDpi) && !float.IsInfinity(yDpi))
                {
                    try { opaque.SetResolution(xDpi, yDpi); }
                    catch (ArgumentException) { /* invalid source dpi */ }
                }
                using (var g = Graphics.FromImage(opaque))
                {
                    g.Clear(Color.White);
                    g.CompositingMode = CompositingMode.SourceOver;
                    g.DrawImage(image, new Rectangle(Point.Empty, opaque.Size),
                        0, 0, image.Width, image.Height, GraphicsUnit.Pixel);
                }
                return opaque;
            }
            catch { opaque.Dispose(); throw; }
        }

        // A failed encoder or disk write must not truncate the destination.
        // Stage on the same volume so the final publish is an atomic operation.
        internal static void Write(string path, bool overwrite, Action<Stream> encode)
        {
            if (encode == null) throw new ArgumentNullException(nameof(encode));
            string full = Path.GetFullPath(path);
            string temporary = Path.Combine(Path.GetDirectoryName(full), ".kiritori-image-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    encode(stream);
                    stream.Flush(true);
                }
                if (overwrite && File.Exists(full)) ReplaceWithTransientRetry(temporary, full, (from, to) => File.Replace(from, to, null));
                else File.Move(temporary, full);
            }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
        }

        // Windows ReplaceFile error 1175 leaves both original names intact.
        // Retry only the documented transient/no-rename cases, never remove
        // the existing destination ourselves or retry a partially moved file.
        internal static void ReplaceWithTransientRetry(string temporary, string full, Action<string, string> replace)
        {
            var original = new FileInfo(full);
            long length = original.Length;
            DateTime created = original.CreationTimeUtc, written = original.LastWriteTimeUtc;
            for (int attempt = 0; ; attempt++)
            {
                try { replace(temporary, full); return; }
                catch (IOException ex) when (attempt < 3 && (ex.HResult == unchecked((int)0x80070497) ||
                    ex.HResult == unchecked((int)0x80070020)) && File.Exists(temporary) && File.Exists(full))
                {
                    Thread.Sleep(50 * (1 << attempt));
                    original.Refresh();
                    if (!original.Exists || !File.Exists(temporary) || original.Length != length ||
                        original.CreationTimeUtc != created || original.LastWriteTimeUtc != written) throw;
                }
            }
        }

    }
}
