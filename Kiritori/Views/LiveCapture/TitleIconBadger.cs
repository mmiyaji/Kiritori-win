using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Kiritori.Views.LiveCapture
{
    // Rendering（再生中/描画中）, Paused（一時停止）, Stopped（停止）, Recording（録画中）
    internal enum LiveBadgeState { None, Rendering, Paused, Stopped, Recording }

    internal sealed class TitleIconBadger : IDisposable
    {
        private readonly Form _form;
        private readonly Icon _baseIcon;          // 元のアイコン
        private LiveBadgeState _state = LiveBadgeState.None;
        private bool _disposed;
        // Keep one cache generation (current monitor size/theme) only. This
        // bounds native icon handles to the five possible badge states.
        private readonly Dictionary<string, Icon> _cache = new Dictionary<string, Icon>();
        private string _cacheGeneration;
        private int _dpi;

        public TitleIconBadger(Form form)
        {
            _form = form ?? throw new ArgumentNullException(nameof(form));
            _baseIcon = _form.Icon;               // null可
            _dpi = Math.Max(1, _form.DeviceDpi);
            _form.DpiChanged += OnDpiChanged;
            _form.SystemColorsChanged += OnSystemColorsChanged;
        }

        public void SetState(LiveBadgeState state)
        {
            if (_disposed) return;
            if (_state == state) return;
            _state = state;
            Apply();
        }

        private void OnDpiChanged(object sender, DpiChangedEventArgs e)
        {
            _dpi = Math.Max(1, e.DeviceDpiNew);
            Apply();
        }

        private void OnSystemColorsChanged(object sender, EventArgs e)
        {
            Apply();
        }

        private static Size GetSmallIconSize(int dpi)
        {
            // SystemInformation.SmallIconSize alone follows system rather
            // than per-window monitor DPI on mixed-scaling desktops.
            try
            {
                int w = GetSystemMetricsForDpi(49, (uint)dpi); // SM_CXSMICON
                int h = GetSystemMetricsForDpi(50, (uint)dpi); // SM_CYSMICON
                if (w > 0 && h > 0) return new Size(w, h);
            }
            catch (EntryPointNotFoundException) { }
            // The native API is available on the supported Windows 11 OS.
            int side = Math.Max(6, (int)Math.Round(16 * dpi / 96f));
            return new Size(side, side);
        }

        private void Apply()
        {
            if (_disposed || _form.IsDisposed) return;
            var size = GetSmallIconSize(_dpi);
            bool hc = SystemInformation.HighContrast;
            string generation = $"{size.Width}x{size.Height}-{hc}-{SystemColors.Window.ToArgb()}-{SystemColors.WindowText.ToArgb()}";
            var ico = _state == LiveBadgeState.None ? _baseIcon
                : BuildIconForSizeAndState(size, _state, generation) ?? _baseIcon;
            if (!ReferenceEquals(_form.Icon, ico))
                _form.Icon = ico;

            // Swap before releasing previous generation's native handles.
            if (_cacheGeneration != generation)
            {
                var previous = new List<string>();
                foreach (var key in _cache.Keys)
                    if (!key.StartsWith(generation + ":", StringComparison.Ordinal))
                        previous.Add(key);
                foreach (var key in previous)
                {
                    _cache[key].Dispose();
                    _cache.Remove(key);
                }
                _cacheGeneration = generation;
            }
        }

        private Icon BuildIconForSizeAndState(Size size, LiveBadgeState state, string generation)
        {
            var key = $"{generation}:{state}";
            if (_cache.TryGetValue(key, out var cached)) return cached;

            using (var bmp = new Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.Transparent);

                if (_baseIcon != null)
                    g.DrawIcon(_baseIcon, new Rectangle(Point.Empty, size));
                else
                    DrawFallbackBase(g, size);

                DrawBadge(g, size, state);

                IntPtr h = bmp.GetHicon();
                try
                {
                    using (var tmp = Icon.FromHandle(h))
                    {
                        var clone = (Icon)tmp.Clone();
                        _cache[key] = clone;
                        return clone;
                    }
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _form.DpiChanged -= OnDpiChanged;
            _form.SystemColorsChanged -= OnSystemColorsChanged;

            if (!_form.IsDisposed) _form.Icon = _baseIcon;

            foreach (var ico in _cache.Values) try { ico.Dispose(); } catch { }
            _cache.Clear();
        }

        private static void DrawFallbackBase(Graphics g, Size size)
        {
            using (var br = new SolidBrush(Color.FromArgb(40, 0, 0, 0)))
                g.FillRectangle(br, new Rectangle(Point.Empty, size));
        }

        private static void DrawBadge(Graphics g, Size size, LiveBadgeState state)
        {
            if (state == LiveBadgeState.None) return;
            // A compact opaque backplate with a contrasting silhouette:
            // green play triangle vs red record dot, pause bars, stop square.
            // The states remain distinguishable even without color.
            float d = Math.Max(6f, Math.Min(size.Width, size.Height) * 0.59f);
            float margin = Math.Max(1f, d * 0.10f);
            float x = size.Width - d - margin, y = size.Height - d - margin;
            float cx = x + d / 2f, cy = y + d / 2f;
            bool highContrast = SystemInformation.HighContrast;
            Color back, foreground;
            switch (state)
            {
                case LiveBadgeState.Recording:
                    back = Color.FromArgb(190, 31, 42);
                    foreground = Color.White;
                    break;
                case LiveBadgeState.Rendering:
                    back = Color.FromArgb(20, 122, 65);
                    foreground = Color.White;
                    break;
                case LiveBadgeState.Paused:
                    back = Color.FromArgb(255, 201, 44);
                    foreground = Color.FromArgb(70, 52, 0);
                    break;
                default:
                    back = Color.FromArgb(80, 84, 90);
                    foreground = Color.White;
                    break;
            }
            if (highContrast)
            {
                back = SystemColors.Window;
                foreground = SystemColors.WindowText;
            }
            using (var plate = new SolidBrush(back))
            using (var stroke = new Pen(highContrast ? SystemColors.WindowText : Color.White, Math.Max(0.8f, d * 0.075f)))
            using (var glyph = new SolidBrush(foreground))
            {
                g.FillEllipse(plate, x, y, d, d);
                g.DrawEllipse(stroke, x, y, d, d);
                switch (state)
                {
                    case LiveBadgeState.Rendering:
                        g.FillPolygon(glyph, new[] {
                            new PointF(cx - d * 0.17f, cy - d * 0.25f),
                            new PointF(cx + d * 0.25f, cy),
                            new PointF(cx - d * 0.17f, cy + d * 0.25f) });
                        break;
                    case LiveBadgeState.Recording:
                        float dot = d * 0.50f;
                        g.FillEllipse(glyph, cx - dot / 2f, cy - dot / 2f, dot, dot);
                        break;
                    case LiveBadgeState.Paused:
                        float bar = d * 0.16f, gap = d * 0.13f, height = d * 0.48f;
                        g.FillRectangle(glyph, cx - gap / 2f - bar, cy - height / 2f, bar, height);
                        g.FillRectangle(glyph, cx + gap / 2f, cy - height / 2f, bar, height);
                        break;
                    case LiveBadgeState.Stopped:
                        float square = d * 0.43f;
                        g.FillRectangle(glyph, cx - square / 2f, cy - square / 2f, square, square);
                        break;
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int index, uint dpi);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);
    }
}
