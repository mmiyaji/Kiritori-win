using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;

namespace Kiritori.Services.Ocr
{
    internal sealed class OcrTextLine
    {
        public OcrTextLine(string nativeText, IReadOnlyList<OcrWordBox> words)
        {
            NativeText = nativeText ?? string.Empty;
            Words = words ?? Array.Empty<OcrWordBox>();
        }
        public string NativeText { get; }
        public IReadOnlyList<OcrWordBox> Words { get; }
        public Rectangle Bounds => Words.Count == 0 ? Rectangle.Empty :
            Words.Select(w => w.Bounds).Aggregate(Rectangle.Union);
    }

    // OCR describes visible glyphs rather than the source document's whitespace.
    // Preserve engine line order and tokens; recover only visually supported gaps.
    internal static class OcrTextFormatter
    {
        internal static string Format(IReadOnlyList<OcrTextLine> lines, string languageTag, bool horizontal = true)
        {
            if (lines == null || lines.Count == 0) return string.Empty;
            bool eastAsian = IsSpaceJoiningLanguage(languageTag);
            var bounds = lines.Select(l => l.Bounds).ToArray();
            var heights = bounds.Where(b => b.Height > 0).Select(b => (double)b.Height).ToArray();
            double medianHeight = Median(heights, 16);
            int left = bounds.Where(b => !b.IsEmpty).Select(b => b.Left).DefaultIfEmpty(0).Min();
            var pitches = new List<double>();
            for (int i = 1; i < bounds.Length; i++)
            {
                var a = bounds[i - 1]; var b = bounds[i];
                if (a.IsEmpty || b.IsEmpty) continue;
                double delta = b.Top - a.Top;
                if (Math.Abs(a.Left - b.Left) <= medianHeight * 3 &&
                    delta >= medianHeight * .8 && delta <= medianHeight * 2.1) pitches.Add(delta);
            }
            double pitch = Median(pitches, medianHeight * 1.45);
            // Never infer layout if native reading order is not vertically monotonic
            // (columns, rotated/vertical text, RTL or non-geometric fallback).
            bool layout = horizontal && bounds.All(b => !b.IsEmpty) &&
                Enumerable.Range(1, Math.Max(0, bounds.Length - 1))
                    .All(i => bounds[i].Top >= bounds[i - 1].Top - medianHeight * .25)
                && lines.All(l => l.Words.Zip(l.Words.Skip(1), (a,b) => b.Bounds.Left >= a.Bounds.Left).All(x => x));
            var result = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var box = bounds[i];
                double height = Median(line.Words.Where(w => w.Bounds.Height > 0).Select(w => (double)w.Bounds.Height), medianHeight);
                if (i > 0)
                {
                    result.Append("\r\n");
                    var prev = bounds[i - 1];
                    if (layout && Math.Abs(box.Left - prev.Left) <= medianHeight * 3)
                    {
                        double gap = box.Top - prev.Top;
                        if (gap >= pitch * 1.75)
                            result.Append(string.Concat(Enumerable.Repeat("\r\n", Math.Min(3, Math.Max(0, (int)Math.Round(gap / pitch) - 1)))));
                    }
                }
                string value = FormatLine(line, eastAsian, horizontal, height);
                if (layout && lines.Count > 1 && value.Length > 0 && !char.IsWhiteSpace(value[0]))
                {
                    double space = EstimateSpace(line.Words, height);
                    double indent = box.Left - left;
                    // Reconstruct modest indents, not distant column positions.
                    if (indent >= space * 1.8 && indent <= medianHeight * 6)
                        result.Append(' ', Math.Min(24, Math.Max(1, (int)Math.Round(indent / space))));
                }
                result.Append(value);
            }
            return result.ToString();
        }

        // Select a contiguous range of native words, retaining only the native
        // separators between those words. A failed alignment must never fall
        // back to NativeText, which could expose unselected tokens.
        internal static string FormatSelectionLine(OcrTextLine line, int start, int count, string tag, bool horizontal)
        {
            if (line == null || start < 0 || count <= 0 || start > line.Words.Count - count) return string.Empty;
            var words = line.Words.Skip(start).Take(count).ToArray();
            string native = line.NativeText ?? string.Empty;
            int cursor = 0, first = -1, last = -1;
            bool aligned = true;
            for (int i = 0; i < line.Words.Count && i < start + count; i++)
            {
                string token = line.Words[i].Text;
                if (string.IsNullOrEmpty(token)) { aligned = false; break; }
                int index = native.IndexOf(token, cursor, StringComparison.Ordinal);
                if (index < 0 || !IsWhitespace(native, cursor, index - cursor)) { aligned = false; break; }
                cursor = index + token.Length;
                if (i == start) first = index;
                if (i == start + count - 1) last = cursor;
            }
            bool eastAsian = IsSpaceJoiningLanguage(tag);
            string selectedNative;
            if (aligned && first >= 0 && last >= first)
                selectedNative = native.Substring(first, last - first);
            else
            {
                // Native OCR and token text occasionally disagree. Join only
                // the tokens in the requested range, respecting CJK boundaries.
                var selected = new StringBuilder();
                for (int i = 0; i < words.Length; i++)
                {
                    string value = words[i].Text ?? string.Empty;
                    if (value.Length == 0) continue;
                    if (selected.Length > 0 &&
                        !(eastAsian && (IsEastAsianBoundary(selected.ToString(), false) || IsEastAsianBoundary(value, true))))
                        selected.Append(' ');
                    selected.Append(value);
                }
                selectedNative = selected.ToString();
            }
            return Format(new[] { new OcrTextLine(selectedNative, words) }, tag, horizontal);
        }

        internal static string ClipboardText(string text) =>
            (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

        // Explicit opt-in only. Do not collapse any interior spaces or guess
        // what a wrapped paragraph originally contained.
        internal static string SingleLine(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text ?? string.Empty,
                @"(?:[ \t]*(?:\r\n|\r|\n))+[ \t]*", " ");

        private static string FormatLine(OcrTextLine line, bool eastAsian, bool horizontal, double height)
        {
            var words = line.Words;
            string native = line.NativeText;
            if (words.Count < 2 || !horizontal) return native;
            // Align with native text rather than rebuilding it, so punctuation and
            // whitespace inside words survive. If alignment fails, keep native.
            var offsets = new int[words.Count];
            int cursor = 0;
            for (int i = 0; i < words.Count; i++)
            {
                if (string.IsNullOrEmpty(words[i].Text)) return native;
                int index = native.IndexOf(words[i].Text, cursor, StringComparison.Ordinal);
                if (index < 0 || !IsWhitespace(native, cursor, index - cursor)) return native;
                offsets[i] = index;
                cursor = index + words[i].Text.Length;
            }
            if (!IsWhitespace(native, cursor, native.Length - cursor)) return native;
            var sb = new StringBuilder(native.Substring(0, offsets[0]));
            sb.Append(words[0].Text);
            double space = EstimateSpace(words, height);
            double cjkPitch = EstimateCjkPitch(words, height);
            for (int i = 1; i < words.Count; i++)
            {
                var a = words[i - 1];
                var b = words[i];
                int end = offsets[i - 1] + a.Text.Length;
                string separator = native.Substring(end, offsets[i] - end);
                bool comparable = a.Bounds.Height > 0 && b.Bounds.Height > 0 &&
                    b.Bounds.Left >= a.Bounds.Left &&
                    Math.Min(a.Bounds.Bottom, b.Bounds.Bottom) > Math.Max(a.Bounds.Top, b.Bounds.Top);
                if (comparable && (separator == " " || separator.Length == 0))
                {
                    double gap = b.Bounds.Left - a.Bounds.Right;
                    bool aCjk = eastAsian && IsEastAsianBoundary(a.Text, false);
                    bool bCjk = eastAsian && IsEastAsianBoundary(b.Text, true);
                    bool tightCjk = aCjk && bCjk && a.Text.Length == 1 && b.Text.Length == 1
                        ? (b.Bounds.Left + b.Bounds.Width * .5) - (a.Bounds.Left + a.Bounds.Width * .5) <= cjkPitch * 1.30 + 1 && gap <= Math.Max(2, height * .40)
                        : (aCjk || bCjk) && gap <= height * .30;
                    bool tightOperator = gap <= Math.Max(1, height * .18) &&
                        IsCompoundOperator(a.Text, b.Text);
                    if (separator == " " && (tightCjk || tightOperator))
                        separator = string.Empty;
                    else if (gap >= space * 2.0)
                        separator = new string(' ', Math.Min(16, Math.Max(separator.Length, (int)Math.Round(gap / space))));
                }
                sb.Append(separator);
                sb.Append(b.Text);
            }
            int lastEnd = offsets[words.Count - 1] + words[words.Count - 1].Text.Length;
            sb.Append(native.Substring(lastEnd));
            return sb.ToString();
        }

        private static double EstimateSpace(IReadOnlyList<OcrWordBox> words, double height)
        {
            var gaps = new List<double>();
            for (int i = 1; i < words.Count; i++)
            {
                var a = words[i - 1]; var b = words[i];
                if (string.IsNullOrEmpty(a.Text) || string.IsNullOrEmpty(b.Text)) continue;
                if (IsEastAsianBoundary(a.Text, false) || IsEastAsianBoundary(b.Text, true)) continue;
                double gap = b.Bounds.Left - a.Bounds.Right;
                if (gap >= height * .15 && gap <= height * .8) gaps.Add(gap);
            }
            double fallback = Math.Max(2, height / 3);
            return gaps.Count >= 2
                ? Math.Max(fallback, Median(gaps, fallback))
                : fallback;
        }

        private static double EstimateCjkPitch(IReadOnlyList<OcrWordBox> words, double height)
        {
            var distances = new List<double>();
            for (int i = 1; i < words.Count; i++)
            {
                var a = words[i - 1]; var b = words[i];
                if (a.Text?.Length != 1 || b.Text?.Length != 1 ||
                    !IsEastAsianBoundary(a.Text, false) || !IsEastAsianBoundary(b.Text, true)) continue;
                double delta = b.Bounds.Left + b.Bounds.Width * .5 - a.Bounds.Left - a.Bounds.Width * .5;
                if (delta >= height * .65 && delta <= height * 1.6) distances.Add(delta);
            }
            // Narrow glyphs (e.g. 日 or ー) have wider ink gaps without spaces.
            // Estimate the typical cell advance from neighboring pairs,
            // rather than confusing the bounding-box gap with a space.
            return distances.Count >= 2
                ? Math.Max(height * .95, Math.Min(height * 1.30, Median(distances, height * 1.1)))
                : height * 1.1;
        }

        private static bool IsCompoundOperator(string a, string b)
        {
            if (a.Length != 1 || b.Length != 1) return false;
            // Some recognizers split visually contiguous ASCII operators into
            // separate words. Never infer a missing symbol, or join wide gaps.
            switch (a + b)
            {
                case "!=": case "==": case "<=": case ">=":
                case "+=": case "-=": case "*=": case "/=": case "%=":
                case "&&": case "||": case "++": case "--": case "->": case "=>":
                case "::": case "??": case "?.": case "<<": case ">>":
                    return true;
                default: return false;
            }
        }

        private static bool IsWhitespace(string text, int start, int count)
        {
            for (int i = start; i < start + count; i++) if (!char.IsWhiteSpace(text[i])) return false;
            return true;
        }
        private static bool IsSpaceJoiningLanguage(string tag) =>
            string.Equals(tag, "ja", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tag, "zh", StringComparison.OrdinalIgnoreCase) ||
            (tag != null && (tag.StartsWith("ja-", StringComparison.OrdinalIgnoreCase) ||
                tag.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)));

        private static bool IsEastAsianBoundary(string text, bool first)
        {
            int i = first ? 0 : text.Length - 1;
            if (!first && char.IsLowSurrogate(text[i]) && i > 0 && char.IsHighSurrogate(text[i - 1])) i--;
            int c = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
                ? char.ConvertToUtf32(text[i], text[i + 1]) : text[i];
            return (c >= 0x3040 && c <= 0x30ff) || (c >= 0x3400 && c <= 0x4dbf) ||
                (c >= 0x4e00 && c <= 0x9fff) || (c >= 0xf900 && c <= 0xfaff) ||
                (c >= 0x20000 && c <= 0x323af) || (c >= 0x3001 && c <= 0x303f) ||
                (c >= 0xff61 && c <= 0xff9f) || (c >= 0xff01 && c <= 0xff60);
        }
        private static double Median(IEnumerable<double> input, double fallback)
        {
            var ordered = input.OrderBy(x => x).ToArray();
            if (ordered.Length == 0) return fallback;
            return (ordered[(ordered.Length - 1) / 2] + ordered[ordered.Length / 2]) / 2;
        }
    }
}

