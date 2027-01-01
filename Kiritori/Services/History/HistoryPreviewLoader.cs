using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;

namespace Kiritori.Services.History
{
    internal enum HistoryPreviewStatus { Ready, Missing, TooLarge, Unreadable, Cancelled }

    // Preview owns a bounded display bitmap; the captured file is never edited
    // or held open after decoding. Original-image actions use the original path.
    internal sealed class HistoryPreviewResult : IDisposable
    {
        internal HistoryPreviewStatus Status { get; }
        internal Bitmap Frame { get; private set; }
        internal bool FileAvailable { get; }

        internal HistoryPreviewResult(HistoryPreviewStatus status, bool available, Bitmap frame = null)
        {
            Status = status;
            FileAvailable = available;
            Frame = frame;
        }

        internal Bitmap TakeFrame()
        {
            var result = Frame;
            Frame = null;
            return result;
        }

        public void Dispose()
        {
            Frame?.Dispose();
            Frame = null;
        }
    }

    internal static class HistoryPreviewLoader
    {
        internal const int MaxPreviewWidth = 1440;
        internal const int MaxPreviewHeight = 1000;
        internal const long MaxPreviewPixels = 48000000;
        // GDI+ may expand an entire source image during DrawImage. Serialize
        // bounded preview/thumbnail decode across windows to limit peak memory.
        private static readonly SemaphoreSlim DecodeGate = new SemaphoreSlim(1, 1);
        internal const long MaxPreviewFileBytes = 128L * 1024 * 1024;

        internal static bool TryGetPreviewSize(int width, int height, out Size size)
            => TryGetPreviewSize(width, height, MaxPreviewWidth, MaxPreviewHeight, out size);

        private static bool TryGetPreviewSize(int width, int height, int maxWidth, int maxHeight, out Size size)
        {
            size = Size.Empty;
            if (width <= 0 || height <= 0 || maxWidth <= 0 || maxHeight <= 0 || (long)width * height > MaxPreviewPixels) return false;
            double scale = Math.Min(1d, Math.Min((double)maxWidth / width, (double)maxHeight / height));
            size = new Size(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
            return true;
        }

        internal static HistoryPreviewResult Load(string path, CancellationToken cancellation)
            => LoadSized(path, MaxPreviewWidth, MaxPreviewHeight, cancellation);

        // Thumbnail requests share the input limits but allocate only a small frame.
        internal static HistoryPreviewResult LoadThumbnail(string path, int maxWidth, int maxHeight, CancellationToken cancellation)
            => LoadSized(path, Math.Min(MaxPreviewWidth, maxWidth), Math.Min(MaxPreviewHeight, maxHeight), cancellation);

        private static HistoryPreviewResult LoadSized(string path, int maxWidth, int maxHeight, CancellationToken cancellation)
        {
            Bitmap frame = null;
            bool available = false;
            bool entered = false;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                DecodeGate.Wait(cancellation);
                entered = true;
                if (string.IsNullOrWhiteSpace(path)) return new HistoryPreviewResult(HistoryPreviewStatus.Missing, false);
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    available = true;
                    if (stream.Length > MaxPreviewFileBytes)
                        return new HistoryPreviewResult(HistoryPreviewStatus.TooLarge, true);
                    using (var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (!TryGetPreviewSize(image.Width, image.Height, maxWidth, maxHeight, out var size))
                            return new HistoryPreviewResult(HistoryPreviewStatus.TooLarge, true);
                        frame = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                        using (var graphics = Graphics.FromImage(frame))
                        {
                            graphics.CompositingMode = CompositingMode.SourceCopy;
                            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            graphics.DrawImage(image, 0, 0, size.Width, size.Height);
                        }
                        cancellation.ThrowIfCancellationRequested();
                    }
                }
                var result = new HistoryPreviewResult(HistoryPreviewStatus.Ready, true, frame);
                frame = null;
                return result;
            }
            catch (OperationCanceledException) { return new HistoryPreviewResult(HistoryPreviewStatus.Cancelled, available); }
            catch (FileNotFoundException) { return new HistoryPreviewResult(HistoryPreviewStatus.Missing, false); }
            catch (DirectoryNotFoundException) { return new HistoryPreviewResult(HistoryPreviewStatus.Missing, false); }
            catch (Exception) { return new HistoryPreviewResult(HistoryPreviewStatus.Unreadable, available); }
            finally { frame?.Dispose(); if (entered) DecodeGate.Release(); }
        }
    }
}


