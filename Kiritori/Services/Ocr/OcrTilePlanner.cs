using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Kiritori.Services.Ocr
{
    internal sealed class OcrTile
    {
        internal OcrTile(Rectangle core, Rectangle crop) { Core = core; Crop = crop; }
        public Rectangle Core { get; }
        public Rectangle Crop { get; }
    }

    internal static class OcrTilePlanner
    {
        // Four bytes per pixel: bound the prepared image even on Windows builds
        // advertising a very large dimension limit (e.g. 10000 px).
        internal const long MaxRecognitionPixels = 16000000L;
        internal const int MaxTiles = 32;

        internal static IReadOnlyList<OcrTile> Plan(Size size, int limit)
        {
            if (limit <= 0 || size.Width <= 0 || size.Height <= 0) throw new ArgumentOutOfRangeException(nameof(size));
            int maxW = Math.Min(size.Width, limit);
            int maxH = Math.Min(size.Height, limit);
            double scale = Math.Min(1, Math.Sqrt((double)MaxRecognitionPixels / ((long)maxW * maxH)));
            maxW = Math.Max(1, (int)Math.Floor(maxW * scale));
            maxH = Math.Max(1, (int)Math.Floor(maxH * scale));
            var x = Axis(size.Width, maxW);
            var y = Axis(size.Height, maxH);
            if ((long)x.Count * y.Count > MaxTiles) return Array.Empty<OcrTile>();
            var result = new List<OcrTile>(x.Count * y.Count);
            foreach (var row in y)
                foreach (var col in x)
                    result.Add(new OcrTile(
                        Rectangle.FromLTRB(col.Item1, row.Item1, col.Item2, row.Item2),
                        Rectangle.FromLTRB(col.Item3, row.Item3, col.Item4, row.Item4)));
            return result;
        }

        private static List<Tuple<int,int,int,int>> Axis(int length, int max)
        {
            if (length <= max) return new List<Tuple<int,int,int,int>> { Tuple.Create(0,length,0,length) };
            int margin = Math.Min(128, max / 4);
            int step = Math.Max(1, max - margin * 2);
            var parts = new List<Tuple<int,int,int,int>>();
            for (long start = 0; start < length; start += step)
            {
                int a = (int)start, b = (int)Math.Min(length, start + step);
                parts.Add(Tuple.Create(a, b, Math.Max(0, a - margin), (int)Math.Min(length, (long)b + margin)));
                if (parts.Count > MaxTiles) break;
            }
            return parts;
        }

        internal static IReadOnlyList<OcrTextLine> SelectOwnedLines(IEnumerable<OcrTextLine> lines, OcrTile tile)
        {
            var owned = new List<OcrTextLine>();
            foreach (var line in lines)
            {
                var box = line.Bounds;
                if (box.IsEmpty || !OwnsY(tile.Core, box)) continue;
                var words = line.Words;
                // Keep the entire native line when its words are owned by this
                // tile. When a horizontal seam crosses the line, keep only the
                // contiguous owned range, including its native separators.
                for (int i = 0; i < words.Count;)
                {
                    if (!OwnsX(tile.Core, words[i].Bounds)) { i++; continue; }
                    int first = i++;
                    while (i < words.Count && OwnsX(tile.Core, words[i].Bounds)) i++;
                    if (first == 0 && i == words.Count) owned.Add(line);
                    else
                    {
                        var part = words.Skip(first).Take(i - first).ToArray();
                        owned.Add(new OcrTextLine(SliceNative(line, first, i), part));
                    }
                }
            }
            return owned;
        }

        private static bool OwnsY(Rectangle core, Rectangle word) =>
            word.Top + word.Height * .5 >= core.Top && word.Top + word.Height * .5 < core.Bottom;
        private static bool OwnsX(Rectangle core, Rectangle word) =>
            word.Left + word.Width * .5 >= core.Left && word.Left + word.Width * .5 < core.Right;

        private static string SliceNative(OcrTextLine line, int first, int end)
        {
            int cursor = 0, start = -1, stop = -1;
            for (int i = 0; i < line.Words.Count; i++)
            {
                string token = line.Words[i].Text;
                if (string.IsNullOrEmpty(token)) break;
                int found = line.NativeText.IndexOf(token, cursor, StringComparison.Ordinal);
                if (found < 0) break;
                cursor = found + token.Length;
                if (i == first) start = found;
                if (i == end - 1) { stop = cursor; break; }
            }
            return start >= 0 && stop >= start ? line.NativeText.Substring(start, stop - start) :
                string.Join(" ", line.Words.Skip(first).Take(end - first).Select(w => w.Text));
        }

        // Only joins fragments on the same row and near one another at an
        // actual vertical tile boundary. Deliberately does not join columns.
        internal static IReadOnlyList<OcrTextLine> MergeHorizontalFragments(IEnumerable<OcrTextLine> lines, IReadOnlyList<int> seams)
        {
            var result = new List<OcrTextLine>();
            foreach (var line in RemoveDuplicates(lines).OrderBy(l => l.Bounds.Top).ThenBy(l => l.Bounds.Left))
            {
                var b = line.Bounds;
                int match = result.FindLastIndex(other =>
                {
                    var a = other.Bounds;
                    var left = a.Left <= b.Left ? a : b;
                    var right = a.Left <= b.Left ? b : a;
                    int overlap = Math.Min(a.Bottom,b.Bottom) - Math.Max(a.Top,b.Top);
                    int h = Math.Max(1, Math.Min(a.Height,b.Height));
                    int gap = right.Left - left.Right;
                    return overlap >= h * .6 && gap >= -h && gap <= h * 2 &&
                        seams.Any(x => x >= left.Left + left.Width * .5 &&
                            x <= right.Left + right.Width * .5 &&
                            Math.Abs(left.Right - x) <= 128 + h && Math.Abs(right.Left - x) <= 128 + h);
                });
                if (match < 0) { result.Add(line); continue; }
                var old = result[match];
                var ordered = new[] { old,line }.OrderBy(l => l.Bounds.Left).ToArray();
                var merged = ordered[0].Words.ToList();
                int skip = 0;
                while (skip < ordered[1].Words.Count &&
                    merged.Any(x => string.Equals(x.Text,ordered[1].Words[skip].Text,StringComparison.Ordinal) &&
                        SubstantialOverlap(x.Bounds,ordered[1].Words[skip].Bounds))) skip++;
                if (skip == ordered[1].Words.Count) continue;
                var suffix = skip == 0 ? ordered[1].NativeText : SliceNative(ordered[1], skip, ordered[1].Words.Count);
                merged.AddRange(ordered[1].Words.Skip(skip));
                result[match] = new OcrTextLine(ordered[0].NativeText + " " + suffix,merged);
            }
            return result.OrderBy(l => l.Bounds.Top).ThenBy(l => l.Bounds.Left).ToArray();
        }

        internal static IReadOnlyList<OcrTextLine> RemoveDuplicates(IEnumerable<OcrTextLine> lines)
        {
            var unique = new List<OcrTextLine>();
            var byText = new Dictionary<string, List<Rectangle>>(StringComparer.Ordinal);
            foreach (var line in lines)
            {
                if (!byText.TryGetValue(line.NativeText, out var bounds))
                    byText.Add(line.NativeText, bounds = new List<Rectangle>());
                var box = line.Bounds;
                if (bounds.Any(old => SubstantialOverlap(old,box))) continue;
                bounds.Add(box);
                unique.Add(line);
            }
            return unique;
        }

        private static bool SubstantialOverlap(Rectangle a, Rectangle b)
        {
            var r = Rectangle.Intersect(a,b);
            return r.Width > 0 && r.Height > 0 &&
                (long)r.Width*r.Height >= Math.Min((long)a.Width*a.Height,(long)b.Width*b.Height)*.65;
        }
    }
}

