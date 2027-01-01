using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;

namespace Kiritori.Services.Recording
{
    public static class GifWriter
    {
        private const int PropertyTagFrameDelay = 0x5100;
        private const int PropertyTagLoopCount = 0x5101;
        private const int PaletteSize = 256;
        private const int HistogramSize = 32 * 32 * 32;
        private const int MaxDelay = ushort.MaxValue;
        private const int MaxDelaySegments = 100000;
        private static ImageCodecInfo _gifEncoder;

        // Exact destination; never silently replace an existing recording.
        public static void SaveAnimatedGif(IList<Bitmap> frames, IList<int> delaysCs, string outPath, bool loopForever)
            => SaveCore(frames, delaysCs, outPath, loopForever, PublishMode.CreateNew, CancellationToken.None);

        // Auto-save publishes an available name atomically, retrying collisions
        // without re-encoding or deleting the competing recording.
        public static string SaveAnimatedGifUnique(IList<Bitmap> frames, IList<int> delaysCs, string preferredPath,
            bool loopForever, CancellationToken cancellationToken)
            => SaveCore(frames, delaysCs, preferredPath, loopForever, PublishMode.UniqueName, cancellationToken);

        // Only callers that obtained explicit overwrite consent may call this.
        public static void SaveAnimatedGifOverwriteConfirmed(IList<Bitmap> frames, IList<int> delaysCs,
            string outPath, bool loopForever)
            => SaveCore(frames, delaysCs, outPath, loopForever, PublishMode.OverwriteConfirmed, CancellationToken.None);

        private enum PublishMode { CreateNew, UniqueName, OverwriteConfirmed }

        private static string SaveCore(IList<Bitmap> frames, IList<int> delaysCs, string outPath,
            bool loopForever, PublishMode publishMode, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (frames == null || frames.Count == 0) throw new ArgumentException("frames empty");
            if (delaysCs == null || delaysCs.Count != frames.Count) throw new ArgumentException("delays length mismatch");
            // Reject impossible aggregate durations before allocating a staging file.
            // The final per-encoded-image guard also bounds fragmented holds.
            long totalDelay = 0;
            for (int i = 0; i < delaysCs.Count; i++)
            {
                totalDelay += Math.Max(2, delaysCs[i]);
                if (totalDelay > (long)MaxDelaySegments * MaxDelay)
                    throw new ArgumentException("GIF has too many delay segments.");
            }
            string destination = Path.GetFullPath(outPath);
            string directory = Path.GetDirectoryName(destination);
            Directory.CreateDirectory(directory);
            ImageCodecInfo gifEnc = GetEncoder(ImageFormat.Gif);
            if (gifEnc == null) throw new InvalidOperationException("GIF encoder not found");

            // Keep incomplete output private; preserve the previous recording
            // until the complete GIF has been written successfully.
            string temporary = Path.Combine(directory, ".kiritori-gif-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool ownsTemporary = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownsTemporary = true;
                    var palette = TryBuildOpaquePalette(frames, cancellationToken);
                    if (palette != null)
                    {
                        try { EncodeIndexed(frames, delaysCs, stream, loopForever, palette, cancellationToken); }
                        catch (UnexpectedIndexedGifException)
                        {
                            // If a Windows codec version changes the indexed
                            // payload contract, safely use its legacy multi-frame
                            // writer rather than publish a malformed container.
                            stream.SetLength(0);
                            stream.Position = 0;
                            EncodeLegacy(frames, delaysCs, stream, loopForever, gifEnc, cancellationToken);
                        }
                    }
                    else
                    {
                        // Screen recordings are opaque. Other supplied Bitmaps
                        // may include transparency or different dimensions;
                        // retain the existing codec behavior for those inputs.
                        EncodeLegacy(frames, delaysCs, stream, loopForever, gifEnc, cancellationToken);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                string published = PublishAtomic(temporary, destination, publishMode, cancellationToken);
                ownsTemporary = false;
                return published;
            }
            finally
            {
                if (ownsTemporary)
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static string PublishAtomic(string temporary, string destination, PublishMode mode, CancellationToken cancellationToken)
        {
            if (mode == PublishMode.CreateNew)
            {
                File.Move(temporary, destination);
                return destination;
            }
            if (mode == PublishMode.UniqueName)
            {
                string directory = Path.GetDirectoryName(destination);
                string stem = Path.GetFileNameWithoutExtension(destination);
                string extension = Path.GetExtension(destination);
                // File.Exists is never a reservation. The Move itself decides
                // which writer won. Retry only if a competing path exists.
                for (int number = 1; ; number++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string candidate = number == 1 ? destination : Path.Combine(directory,
                        stem + (number < 1000 ? "_" + number : "_" + Guid.NewGuid().ToString("N")) + extension);
                    try { File.Move(temporary, candidate); return candidate; }
                    catch (IOException) when (File.Exists(candidate)) { }
                    if (number >= 1000)
                        throw new IOException("Could not find an available GIF file name.");
                }
            }
            if (!File.Exists(destination)) { File.Move(temporary, destination); return destination; }
            for (int attempt = 0; ; attempt++)
            {
                try { File.Replace(temporary, destination, null); return destination; }
                catch (IOException ex)
                {
                    int error = ex.HResult & 0xffff;
                    // A just-closed viewer or scanner may briefly retain the
                    // old file. Retry only errors that leave both names intact;
                    // never fall back to deleting the destination.
                    if (attempt >= 2 || (error != 32 && error != 33 && error != 1175) ||
                        !File.Exists(temporary) || !File.Exists(destination)) throw;
                    System.Threading.Thread.Sleep(25 * (attempt + 1));
                }
            }
        }
        private sealed class Palette
        {
            internal readonly Color[] Colors = new Color[PaletteSize];
            internal readonly byte[] Bytes = new byte[PaletteSize * 3];
            internal Dictionary<int, byte> Exact;
            internal byte[] Bins;
            internal void Set(int index, int r, int g, int b)
            {
                Colors[index] = Color.FromArgb(r, g, b);
                Bytes[index * 3] = (byte)r;
                Bytes[index * 3 + 1] = (byte)g;
                Bytes[index * 3 + 2] = (byte)b;
            }
            internal void FillRemaining(int from)
            {
                for (int i = from; i < PaletteSize; i++)
                    Set(i, Colors[0].R, Colors[0].G, Colors[0].B);
            }
        }

        private struct Bin
        {
            internal long Count, Red, Green, Blue;
            internal void Add(int argb)
            {
                Count++;
                Red += (argb >> 16) & 255;
                Green += (argb >> 8) & 255;
                Blue += argb & 255;
            }
        }

        private struct PointColor
        {
            internal int Index;
            internal Bin Bin;
            internal int R => (int)((Bin.Red + Bin.Count / 2) / Bin.Count);
            internal int G => (int)((Bin.Green + Bin.Count / 2) / Bin.Count);
            internal int B => (int)((Bin.Blue + Bin.Count / 2) / Bin.Count);
        }

        private sealed class ColorBox
        {
            internal readonly List<PointColor> Points;
            internal readonly long Count, Red, Green, Blue;
            internal readonly int Axis, Range;
            internal double Score => Points.Count > 1 ? (double)Range * Range * Count : 0;
            internal ColorBox(List<PointColor> points)
            {
                Points = points;
                int r0 = 255, g0 = 255, b0 = 255, r1 = 0, g1 = 0, b1 = 0;
                foreach (var point in points)
                {
                    Count += point.Bin.Count;
                    Red += point.Bin.Red; Green += point.Bin.Green; Blue += point.Bin.Blue;
                    r0 = Math.Min(r0, point.R); r1 = Math.Max(r1, point.R);
                    g0 = Math.Min(g0, point.G); g1 = Math.Max(g1, point.G);
                    b0 = Math.Min(b0, point.B); b1 = Math.Max(b1, point.B);
                }
                int r = r1 - r0, g = g1 - g0, b = b1 - b0;
                Axis = r >= g && r >= b ? 0 : g >= b ? 1 : 2;
                Range = Math.Max(r, Math.Max(g, b));
            }
            private int Component(PointColor p) => Axis == 0 ? p.R : Axis == 1 ? p.G : p.B;
            internal ColorBox Split()
            {
                Points.Sort((a, b) =>
                {
                    int c = Component(a).CompareTo(Component(b));
                    return c != 0 ? c : a.Index.CompareTo(b.Index);
                });
                long running = 0;
                int split = 1;
                for (int i = 0; i < Points.Count - 1; i++)
                {
                    running += Points[i].Bin.Count;
                    split = i + 1;
                    if (running >= (Count + 1) / 2) break;
                }
                return new ColorBox(Points.GetRange(split, Points.Count - split));
            }
            internal ColorBox LeftAfterSplit(ColorBox right) =>
                new ColorBox(Points.GetRange(0, Points.Count - right.Points.Count));
            internal void WriteColor(Palette palette, int index) =>
                palette.Set(index, (int)((Red + Count / 2) / Count),
                    (int)((Green + Count / 2) / Count), (int)((Blue + Count / 2) / Count));
        }

        private static int GetBin(int argb) =>
            ((argb >> 19) & 31) << 10 | ((argb >> 11) & 31) << 5 | ((argb >> 3) & 31);

        private static Palette TryBuildOpaquePalette(IList<Bitmap> frames, CancellationToken cancellationToken)
        {
            int width = frames[0].Width, height = frames[0].Height;
            if (width <= 0 || width > ushort.MaxValue || height <= 0 || height > ushort.MaxValue)
                throw new ArgumentException("GIF dimensions must be between 1 and 65535 pixels.");
            // Bounded 5-bit RGB histogram, including real sums for each bin.
            // Exact palettes are preferred for low-color content; we retain at
            // most 256 RGB keys, including isolated one-pixel changes.
            var bins = new Bin[HistogramSize];
            var exact = new HashSet<int>();
            var row = new int[width];
            foreach (var frame in frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (frame.Width != width || frame.Height != height) return null;
                var data = frame.LockBits(new Rectangle(0, 0, width, height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < height; y++)
                    {
                        if ((y & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, width);
                        for (int x = 0; x < width; x++)
                        {
                            int argb = row[x];
                            if ((uint)argb >> 24 != 255) return null;
                            bins[GetBin(argb)].Add(argb);
                            if (exact != null)
                            {
                                exact.Add(argb & 0xffffff);
                                if (exact.Count > PaletteSize) exact = null;
                            }
                        }
                    }
                }
                finally { frame.UnlockBits(data); }
            }

            var palette = new Palette();
            if (exact != null)
            {
                var colors = new List<int>(exact);
                colors.Sort();
                palette.Exact = new Dictionary<int, byte>(colors.Count);
                int i = 0;
                foreach (int rgb in colors)
                {
                    palette.Set(i, rgb >> 16, (rgb >> 8) & 255, rgb & 255);
                    palette.Exact.Add(rgb, (byte)i++);
                }
                palette.FillRemaining(i);
                return palette;
            }

            var points = new List<PointColor>();
            for (int i = 0; i < bins.Length; i++)
                if (bins[i].Count != 0) points.Add(new PointColor { Index = i, Bin = bins[i] });
            var boxes = new List<ColorBox> { new ColorBox(points) };
            while (boxes.Count < PaletteSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int best = -1;
                double score = 0;
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (boxes[i].Score > score)
                    {
                        score = boxes[i].Score;
                        best = i;
                    }
                }
                if (best < 0) break;
                var right = boxes[best].Split();
                boxes[best] = boxes[best].LeftAfterSplit(right);
                boxes.Add(right);
            }
            for (int i = 0; i < boxes.Count; i++) boxes[i].WriteColor(palette, i);
            palette.FillRemaining(boxes.Count);
            // One lookup per occupied color bin, not a search through 256
            // colors for every pixel of every frame. No dithering: stable
            // indices keep unchanged UI pixels unchanged between frames.
            palette.Bins = new byte[HistogramSize];
            foreach (var point in points)
            {
                int best = 0, distance = int.MaxValue;
                int r = point.R, g = point.G, b = point.B;
                for (int i = 0; i < boxes.Count; i++)
                {
                    int dr = r - palette.Colors[i].R, dg = g - palette.Colors[i].G, db = b - palette.Colors[i].B;
                    int d = dr * dr + dg * dg + db * db;
                    if (d < distance) { distance = d; best = i; }
                }
                palette.Bins[point.Index] = (byte)best;
            }
            return palette;
        }

        private static byte[] IndexFrame(Bitmap frame, Palette palette, int[] row, CancellationToken cancellationToken)
        {
            int w = frame.Width, h = frame.Height;
            var indices = new byte[checked(w * h)];
            var data = frame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    if ((y & 63) == 0) cancellationToken.ThrowIfCancellationRequested();
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, w);
                    int offset = y * w;
                    for (int x = 0; x < w; x++)
                        indices[offset + x] = palette.Exact != null
                            ? palette.Exact[row[x] & 0xffffff]
                            : palette.Bins[GetBin(row[x])];
                }
            }
            finally { frame.UnlockBits(data); }
            return indices;
        }

        private static Rectangle ChangedBounds(byte[] previous, byte[] next, int w, int h)
        {
            if (previous == null) return new Rectangle(0, 0, w, h);
            int left = w, top = h, right = -1, bottom = -1;
            for (int y = 0; y < h; y++)
            {
                int offset = y * w;
                for (int x = 0; x < w; x++)
                {
                    if (previous[offset + x] == next[offset + x]) continue;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    bottom = y;
                }
            }
            return right < 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        private static void EncodeIndexed(IList<Bitmap> frames, IList<int> delaysCs, Stream output,
            bool loopForever, Palette palette, CancellationToken cancellationToken)
        {
            int w = frames[0].Width, h = frames[0].Height;
            using (var writer = new BinaryWriter(output, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                writer.Write(new byte[] { 71, 73, 70, 56, 57, 97 }); // GIF89a
                writer.Write((ushort)w); writer.Write((ushort)h);
                writer.Write((byte)0xf7); // global 256-color table, 8-bit resolution
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write(palette.Bytes);
                writer.Write(new byte[] { 0x21, 0xff, 11, 78, 69, 84, 83, 67, 65, 80, 69, 50, 46, 48, 3, 1 });
                writer.Write((ushort)(loopForever ? 0 : 1)); writer.Write((byte)0);

                int[] row = new int[w];
                byte[] previous = null;
                Rectangle pendingRect = Rectangle.Empty;
                long pendingDelay = 0;
                int segments = 0;
                for (int i = 0; i < frames.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var current = IndexFrame(frames[i], palette, row, cancellationToken);
                    Rectangle changed = ChangedBounds(previous, current, w, h);
                    long delay = Math.Max(2, delaysCs[i]);
                    if (changed.IsEmpty)
                    {
                        pendingDelay += delay; // exactly identical indexed pixels
                        continue;
                    }
                    if (previous != null) WriteHold(writer, previous, w, pendingRect, pendingDelay, palette, ref segments, cancellationToken);
                    previous = current;
                    pendingRect = changed;
                    pendingDelay = delay;
                }
                if (previous != null) WriteHold(writer, previous, w, pendingRect, pendingDelay, palette, ref segments, cancellationToken);
                writer.Write((byte)0x3b); // trailer
            }
        }

        private static int TakeDelay(long remaining)
        {
            int part = (int)Math.Min(MaxDelay, remaining);
            if (remaining - part == 1) part--; // keep every split delay >= 2cs
            return part;
        }

        private static void WriteHold(BinaryWriter writer, byte[] indices, int fullWidth, Rectangle rect,
            long delay, Palette palette, ref int segments, CancellationToken cancellationToken)
        {
            long remaining = Math.Max(2, delay);
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++segments > MaxDelaySegments) throw new ArgumentException("GIF has too many delay segments.");
                int part = TakeDelay(remaining);
                WriteIndexedRect(writer, indices, fullWidth, rect, part, palette);
                remaining -= part;
                // A GIF delay is 16-bit; split a long static hold with a
                // visually identical one-pixel rectangle, not another full frame.
                rect = new Rectangle(0, 0, 1, 1);
            }
        }

        private sealed class UnexpectedIndexedGifException : Exception { }

        // Reuse the OS GIF LZW encoder for a known indexed rectangle. Validate
        // and extract only its image data sub-blocks, never append arbitrary
        // file bytes or trust unchecked lengths. Global palette/order must
        // exactly match our indexed pixels.
        private static void WriteIndexedRect(BinaryWriter writer, byte[] indices, int fullWidth, Rectangle rect,
            int delay, Palette palette)
        {
            using (var bmp = new Bitmap(rect.Width, rect.Height, PixelFormat.Format8bppIndexed))
            using (var encoded = new MemoryStream())
            {
                var colors = bmp.Palette;
                for (int i = 0; i < colors.Entries.Length; i++) colors.Entries[i] = palette.Colors[i];
                bmp.Palette = colors;
                var data = bmp.LockBits(new Rectangle(Point.Empty, rect.Size), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
                try
                {
                    for (int y = 0; y < rect.Height; y++)
                        Marshal.Copy(indices, (rect.Y + y) * fullWidth + rect.X,
                            IntPtr.Add(data.Scan0, y * data.Stride), rect.Width);
                }
                finally { bmp.UnlockBits(data); }

                bmp.Save(encoded, ImageFormat.Gif);
                var bytes = encoded.GetBuffer();
                int length = checked((int)encoded.Length);
                int dataStart, dataLength;
                byte imageFlags;
                ExtractIndexedData(bytes, length, rect.Size, palette.Bytes, out dataStart, out dataLength, out imageFlags);
                writer.Write(new byte[] { 0x21, 0xf9, 4, 4 }); // disposal 1: leave previous canvas, no transparent index
                writer.Write((ushort)delay);
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((byte)0x2c);
                writer.Write((ushort)rect.X); writer.Write((ushort)rect.Y);
                writer.Write((ushort)rect.Width); writer.Write((ushort)rect.Height);
                writer.Write(imageFlags); // interlace only, if OS encoder uses it
                writer.Write(bytes, dataStart, dataLength);
            }
        }

        private static void ExtractIndexedData(byte[] bytes, int length, Size expected, byte[] palette,
            out int dataStart, out int dataLength, out byte imageFlags)
        {
            int p = 0;
            void Need(bool ok) { if (!ok) throw new UnexpectedIndexedGifException(); }
            int Read()
            {
                Need(p >= 0 && p < length);
                return bytes[p++];
            }
            int Read16() { int low = Read(); return low | (Read() << 8); }
            void Skip(int n) { Need(n >= 0 && p <= length - n); p += n; }
            void ReadPalette(int packed)
            {
                int count = 3 * (2 << (packed & 7));
                Need(count == palette.Length && p <= length - count);
                for (int i = 0; i < count; i++) Need(bytes[p + i] == palette[i]);
                p += count;
            }
            void SubBlocks()
            {
                int n;
                while ((n = Read()) != 0) Skip(n);
            }

            Need(Read() == 71 && Read() == 73 && Read() == 70 && Read() == 56);
            int version = Read(); Need((version == 55 || version == 57) && Read() == 97);
            Need(Read16() == expected.Width && Read16() == expected.Height);
            int screenFlags = Read(); Skip(2);
            Need((screenFlags & 128) != 0);
            ReadPalette(screenFlags);
            int kind;
            while ((kind = Read()) == 0x21)
            {
                int label = Read();
                if (label == 0xf9)
                {
                    Need(Read() == 4);
                    Need((Read() & 1) == 0); // opaque
                    Skip(3); Need(Read() == 0);
                }
                else SubBlocks();
            }
            Need(kind == 0x2c && Read16() == 0 && Read16() == 0);
            Need(Read16() == expected.Width && Read16() == expected.Height);
            int imagePacked = Read();
            if ((imagePacked & 128) != 0) ReadPalette(imagePacked);
            imageFlags = (byte)(imagePacked & 0x40);
            dataStart = p;
            int codeSize = Read();
            Need(codeSize >= 2 && codeSize <= 8);
            SubBlocks();
            dataLength = p - dataStart;
            Need(dataLength >= 3 && Read() == 0x3b && p == length);
        }

        private static void EncodeLegacy(IList<Bitmap> frames, IList<int> delaysCs, Stream output,
            bool loopForever, ImageCodecInfo gifEnc, CancellationToken cancellationToken)
        {
            var expandedFrames = new List<Bitmap>();
            var expandedDelays = new List<int>();
            for (int i = 0; i < frames.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long remaining = Math.Max(2, delaysCs[i]);
                while (remaining > 0)
                {
                    int delay = TakeDelay(remaining);
                    if (expandedFrames.Count >= MaxDelaySegments) throw new ArgumentException("GIF has too many delay segments.");
                    expandedFrames.Add(frames[i]);
                    expandedDelays.Add(delay);
                    remaining -= delay;
                }
            }
            using (Bitmap first = (Bitmap)expandedFrames[0].Clone())
            {
                SetPropertyItem(first, PropertyTagLoopCount, 3, BitConverter.GetBytes((short)(loopForever ? 0 : 1)));
                byte[] delayBytes = new byte[4 * expandedDelays.Count];
                for (int i = 0; i < expandedDelays.Count; i++)
                    Buffer.BlockCopy(BitConverter.GetBytes(expandedDelays[i]), 0, delayBytes, i * 4, 4);
                SetPropertyItem(first, PropertyTagFrameDelay, 4, delayBytes);
                using (var start = SaveFlag(EncoderValue.MultiFrame)) first.Save(output, gifEnc, start);
                using (var append = SaveFlag(EncoderValue.FrameDimensionTime))
                    for (int i = 1; i < expandedFrames.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        using (Bitmap frame = (Bitmap)expandedFrames[i].Clone()) first.SaveAdd(frame, append);
                    }
                using (var flush = SaveFlag(EncoderValue.Flush)) first.SaveAdd(flush);
            }
        }

        private static EncoderParameters SaveFlag(EncoderValue value)
        {
            var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.SaveFlag, (long)value);
            return parameters;
        }
        private static void SetPropertyItem(Image img, int id, short type, byte[] value)
        {
            PropertyItem pi = (PropertyItem)FormatterServices.GetUninitializedObject(typeof(PropertyItem));
            pi.Id = id; pi.Type = type; pi.Len = value != null ? value.Length : 0; pi.Value = value;
            img.SetPropertyItem(pi);
        }
        private static ImageCodecInfo GetEncoder(ImageFormat fmt)
        {
            if (_gifEncoder != null && _gifEncoder.FormatID == fmt.Guid) return _gifEncoder;
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
                if (codec.FormatID == fmt.Guid) { _gifEncoder = codec; return codec; }
            return null;
        }
    }
}
