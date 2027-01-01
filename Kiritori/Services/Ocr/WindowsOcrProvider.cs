using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Kiritori.Services.Ocr
{
    public sealed class WindowsOcrProvider : IOcrProvider
    {
        public string Name => "Windows OCR";
        public bool IsAvailable() => GetSupportedLanguages().Length > 0;
        public string[] GetSupportedLanguages() => WindowsOcrHelper.GetAvailableLanguageTags().ToArray();

        // All callers own a stable bitmap until this task finishes. Do not block
        // the UI while preparing pixels or constructing the Windows recognizer.
        public Task<OcrResult> RecognizeAsync(Bitmap bmp, OcrOptions opt)
        {
            if (bmp == null) throw new ArgumentNullException(nameof(bmp));
            string requestedTag = opt?.LanguageTag;
            bool preprocess = opt?.Preprocess == true;
            bool includeBoxes = opt?.ReturnWithBoundingBoxes == true;
            return Task.Run(() => RecognizeCoreAsync(bmp, requestedTag, preprocess, includeBoxes));
        }

        private static async Task<OcrResult> RecognizeCoreAsync(Bitmap bmp, string requestedTag, bool preprocess, bool includeBoxes)
        {
            var engine = CreateEngine(requestedTag);
            string tag = engine.RecognizerLanguage.LanguageTag;
            int limit = checked((int)OcrEngine.MaxImageDimension);
            var source = new Rectangle(Point.Empty, bmp.Size);
            var target = GetRecognitionSize(bmp.Size, preprocess, limit);
            Tuple<List<OcrTextLine>, bool> lines = null;
            var tiles = OcrTilePlanner.Plan(bmp.Size, limit);
            if (tiles.Count > 1)
            {
                var collected = new List<OcrTextLine>();
                bool horizontal = true;
                var seams = tiles.Select(t => t.Core.Left).Where(x => x > 0).Distinct().ToArray();
                foreach (var tile in tiles)
                {
                    var tileResult = await RecognizeImageAsync(engine, bmp, tile.Crop,
                        GetRecognitionSize(tile.Crop.Size, preprocess, limit)).ConfigureAwait(false);
                    if (!tileResult.Item2 || (seams.Length > 0 &&
                        tileResult.Item1.Any(l => l.Words.Zip(l.Words.Skip(1),
                            (a,b) => b.Bounds.Left < a.Bounds.Left - 2).Any(x => x))))
                    {
                        horizontal = false;
                        break;
                    }
                    collected.AddRange(OcrTilePlanner.SelectOwnedLines(tileResult.Item1, tile));
                }
                if (horizontal && collected.Count > 0)
                {
                    collected = (seams.Length > 0
                        ? OcrTilePlanner.MergeHorizontalFragments(collected, seams)
                        : OcrTilePlanner.RemoveDuplicates(collected)).ToList();
                    lines = Tuple.Create(collected, true);
                }
            }
            // Rotation, extreme images beyond the tile budget, and empty tile
            // results use one bounded image so existing behavior remains usable.
            if (lines == null)
                lines = await RecognizeImageAsync(engine, bmp, source, target).ConfigureAwait(false);
            return new OcrResult
            {
                Text = OcrTextFormatter.Format(lines.Item1, tag, lines.Item2),
                UnformattedText = string.Join("\r\n", lines.Item1.Select(l => l.NativeText)),
                Words = includeBoxes ? lines.Item1.SelectMany(l => l.Words).ToList() : null,
                SelectionLines = includeBoxes ? lines.Item1 : null,
                SelectionHorizontal = lines.Item2,
                LanguageTag = tag
            };
        }

        private static OcrEngine CreateEngine(string requestedTag)
        {
            bool automatic = string.IsNullOrWhiteSpace(requestedTag) ||
                string.Equals(requestedTag, "auto", StringComparison.OrdinalIgnoreCase);
            if (!automatic)
            {
                // Let Windows resolve BCP-47 variants, including script and region.
                var lang = new Language(requestedTag);
                var explicitEngine = OcrEngine.TryCreateFromLanguage(lang);
                if (explicitEngine != null) return explicitEngine;
                throw new InvalidOperationException("The requested Windows OCR language is not installed: " + requestedTag);
            }
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine != null) return engine;
            foreach (var language in OcrEngine.AvailableRecognizerLanguages)
            {
                engine = OcrEngine.TryCreateFromLanguage(language);
                if (engine != null) return engine;
            }
            throw new InvalidOperationException("Windows OCR engine is not available (no installed languages).");
        }

        private static async Task<Tuple<List<OcrTextLine>, bool>> RecognizeImageAsync(
            OcrEngine engine, Bitmap bmp, Rectangle source, Size target)
        {
            // Bitmap data is converted directly to BGRA rather than encoding and
            // decoding an intermediate BMP stream. The resize also composites
            // transparency onto a white background for imported transparent PNGs.
            Bitmap prepared = null;
            try
            {
                bool direct = source == new Rectangle(Point.Empty, bmp.Size) &&
                    target == bmp.Size && (bmp.PixelFormat == PixelFormat.Format32bppArgb ||
                        bmp.PixelFormat == PixelFormat.Format32bppRgb);
                var working = direct ? bmp : (prepared = ResizeForRecognition(bmp, source, target));
                using (var swb = CreateSoftwareBitmap(working))
                {
                    var native = await engine.RecognizeAsync(swb).AsTask().ConfigureAwait(false);
                    double sx = (double)source.Width / working.Width;
                    double sy = (double)source.Height / working.Height;
                    var lines = new List<OcrTextLine>();
                    foreach (var line in native.Lines)
                    {
                        var words = new List<OcrWordBox>();
                        foreach (var word in line.Words)
                        {
                            var r = word.BoundingRect;
                            int left = source.Left + Math.Max(0, Math.Min(source.Width - 1, (int)Math.Round(r.X * sx)));
                            int top = source.Top + Math.Max(0, Math.Min(source.Height - 1, (int)Math.Round(r.Y * sy)));
                            int right = Math.Max(left + 1, source.Left + Math.Min(source.Width, (int)Math.Round((r.X + r.Width) * sx)));
                            int bottom = Math.Max(top + 1, source.Top + Math.Min(source.Height, (int)Math.Round((r.Y + r.Height) * sy)));
                            words.Add(new OcrWordBox { Text = word.Text, Bounds = Rectangle.FromLTRB(left, top, right, bottom) });
                        }
                        lines.Add(new OcrTextLine(line.Text, words));
                    }
                    return Tuple.Create(lines, Math.Abs(native.TextAngle ?? 0) < 2.0);
                }
            }
            finally { prepared?.Dispose(); }
        }

        private static Size GetRecognitionSize(Size source, bool preprocess, int limit)
        {
            if (limit <= 0) throw new InvalidOperationException("Windows OCR image limit is unavailable.");
            double scale = Math.Min(preprocess ? 2d : 1d, (double)limit / Math.Max(source.Width, source.Height));
            scale = Math.Min(scale, Math.Sqrt((double)OcrTilePlanner.MaxRecognitionPixels / ((long)source.Width * source.Height)));
            return new Size(
                Math.Max(1, Math.Min(limit, (int)Math.Floor(source.Width * scale))),
                Math.Max(1, Math.Min(limit, (int)Math.Floor(source.Height * scale))));
        }

        private static Bitmap ResizeForRecognition(Bitmap src, Rectangle source, Size target)
        {
            var output = new Bitmap(target.Width, target.Height, PixelFormat.Format32bppArgb);
            try
            {
                using (var g = Graphics.FromImage(output))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    if (source == new Rectangle(Point.Empty, src.Size))
                        g.DrawImage(src, new Rectangle(Point.Empty, target));
                    else
                        g.DrawImage(src, new Rectangle(Point.Empty, target), source, GraphicsUnit.Pixel);
                }
                return output;
            }
            catch { output.Dispose(); throw; }
        }

        [ComImport]
        [Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private unsafe interface IMemoryBufferByteAccess
        {
            void GetBuffer(out byte* buffer, out uint capacity);
        }

        private static unsafe SoftwareBitmap CreateSoftwareBitmap(Bitmap bitmap)
        {
            int width = bitmap.Width, height = bitmap.Height;
            int rowBytes = checked(width * 4);
            bool opaque = bitmap.PixelFormat == PixelFormat.Format32bppRgb;
            var format = opaque ? PixelFormat.Format32bppRgb : PixelFormat.Format32bppArgb;
            var swb = new SoftwareBitmap(BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Ignore);
            try
            {
                // Copy directly into the locked native bitmap: no large managed
                // byte arrays, no BMP encode/decode, no retained pixel pool.
                using (var buffer = swb.LockBuffer(BitmapBufferAccessMode.Write))
                using (var reference = buffer.CreateReference())
                {
                    ((IMemoryBufferByteAccess)reference).GetBuffer(out byte* destination, out uint capacity);
                    var plane = buffer.GetPlaneDescription(0);
                    long end = (long)plane.StartIndex + (long)(height - 1) * plane.Stride + rowBytes;
                    if (destination == null || plane.StartIndex < 0 || plane.Stride < rowBytes ||
                        plane.Width < width || plane.Height < height || end > capacity)
                        throw new InvalidOperationException("Invalid Windows OCR bitmap buffer.");
                    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, format);
                    try
                    {
                        if (Math.Abs((long)data.Stride) < rowBytes || data.Scan0 == IntPtr.Zero)
                            throw new InvalidOperationException("Invalid source OCR bitmap stride.");
                        for (int y = 0; y < height; y++)
                        {
                            long offset = (long)plane.StartIndex + (long)y * plane.Stride;
                            byte* row = destination + offset;
                            Buffer.MemoryCopy((byte*)data.Scan0.ToPointer() + (long)y * data.Stride,
                                row, capacity - offset, rowBytes);
                            if (!opaque)
                                for (int i = 0; i < rowBytes; i += 4)
                                {
                                    int alpha = row[i + 3];
                                    if (alpha == 255) continue;
                                    for (int j = 0; j < 3; j++)
                                        row[i + j] = (byte)((row[i + j] * alpha + 255 * (255 - alpha) + 127) / 255);
                                    row[i + 3] = 255;
                                }
                        }
                    }
                    finally { bitmap.UnlockBits(data); }
                }
                return swb;
            }
            catch { swb.Dispose(); throw; }
        }
    }
}
