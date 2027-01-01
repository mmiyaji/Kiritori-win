using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Kiritori.Services.Ocr
{
    // A read-only index in the recognizer's native reading order. Word geometry
    // stays in source pixels and is transformed against the actual viewport.
    internal sealed class OcrSelectionDocument
    {
        private readonly OcrTextLine[] _lines;
        private readonly OcrWordBox[] _words;
        private readonly string _language;
        private readonly bool _horizontal;
        internal Size SourceSize { get; }
        internal int Count => _words.Length;

        internal OcrSelectionDocument(OcrResult result, Size size)
        {
            SourceSize = size;
            _language = result?.LanguageTag;
            _horizontal = result?.SelectionHorizontal ?? true;
            var image = new Rectangle(Point.Empty, size);
            _lines = (result?.SelectionLines ?? Array.Empty<OcrTextLine>()).Select(line =>
                new OcrTextLine(line.NativeText, line.Words.Where(w => w != null &&
                    !string.IsNullOrWhiteSpace(w.Text) && w.Bounds.Width > 0 && w.Bounds.Height > 0 &&
                    image.Contains(w.Bounds)).ToArray())).Where(l => l.Words.Count > 0).ToArray();
            _words = _lines.SelectMany(l => l.Words).ToArray();
        }

        internal Rectangle DisplayBounds(int index, Rectangle viewport)
        {
            if (index < 0 || index >= Count || viewport.Width <= 0 || viewport.Height <= 0 || SourceSize.Width <= 0 || SourceSize.Height <= 0)
                return Rectangle.Empty;
            var r = _words[index].Bounds;
            int left = viewport.Left + (int)Math.Round((double)r.Left * viewport.Width / SourceSize.Width);
            int top = viewport.Top + (int)Math.Round((double)r.Top * viewport.Height / SourceSize.Height);
            int right = viewport.Left + (int)Math.Round((double)r.Right * viewport.Width / SourceSize.Width);
            int bottom = viewport.Top + (int)Math.Round((double)r.Bottom * viewport.Height / SourceSize.Height);
            left = Math.Max(viewport.Left, Math.Min(viewport.Right - 1, left));
            top = Math.Max(viewport.Top, Math.Min(viewport.Bottom - 1, top));
            right = Math.Max(left + 1, Math.Min(viewport.Right, right));
            bottom = Math.Max(top + 1, Math.Min(viewport.Bottom, bottom));
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        // Exact hits win; a small screen-pixel tolerance permits slightly
        // imprecise clicks. Unbounded continuation is only used after capture.
        internal int HitTest(Point point, Rectangle viewport, int tolerance, bool continuation)
        {
            int nearest = -1;
            double best = double.MaxValue;
            if (!continuation && !viewport.Contains(point)) return -1;
            for (int i = 0; i < Count; i++)
            {
                Rectangle r = DisplayBounds(i, viewport);
                if (r.Width <= 0 || r.Height <= 0) continue;
                if (r.Contains(point)) return i;
                double dx = Math.Max(0, Math.Max(r.Left - (double)point.X, point.X - (double)r.Right + 1));
                double dy = Math.Max(0, Math.Max(r.Top - (double)point.Y, point.Y - (double)r.Bottom + 1));
                double distance = dx * dx + dy * dy;
                if (distance < best)
                {
                    best = distance;
                    nearest = i;
                }
            }
            return continuation || best <= (double)tolerance * tolerance ? nearest : -1;
        }

        internal string GetText(int anchor, int end)
        {
            if (anchor < 0 || end < 0 || anchor >= Count || end >= Count) return string.Empty;
            int first = Math.Min(anchor, end);
            int last = Math.Max(anchor, end);
            int offset = 0;
            var selected = new List<string>();
            foreach (var line in _lines)
            {
                int lineEnd = offset + line.Words.Count - 1;
                if (first <= lineEnd && last >= offset)
                {
                    int start = Math.Max(0, first - offset);
                    int count = Math.Min(lineEnd, last) - offset - start + 1;
                    selected.Add(OcrTextFormatter.FormatSelectionLine(line, start, count, _language, _horizontal));
                }
                offset = lineEnd + 1;
                if (offset > last) break;
            }
            // Only selected native words are copied, and never a synthetic
            // indent from unselected content or an entire unselected line.
            return string.Join("\r\n", selected);
        }
    }
}
