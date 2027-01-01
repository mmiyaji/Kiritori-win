using CommunityToolkit.WinUI.Notifications;
using Kiritori.Helpers;
using Kiritori.Services.History;
using Kiritori.Services.Logging;
using Kiritori.Services.Notifications;
using Kiritori.Services.Ocr;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using Windows.UI.Notifications;

namespace Kiritori
{
    public partial class SnapWindow : Form
    {
        #region ===== クリックイベントから呼ばれる関数（イベントハンドラ群） =====
        private void captureToolStripMenuItem_Click(object sender, EventArgs e) { this.ma.openScreen(); }
        private void captureOCRToolStripMenuItem_Click(object sender, EventArgs e) { this.ma.openScreenOCR(); }
        private void livePreviewToolStripMenuItem_Click(object sender, EventArgs e) { this.ma.openScreenLive(); }
        private void closeESCToolStripMenuItem_Click(object sender, EventArgs e) {
            Log.Info("SnapWindow closed by user", "SnapWindow");
            this.Close();
        }
        private void cutCtrlXToolStripMenuItem_Click(object sender, EventArgs e) {
            if (!CopyCurrentImageToClipboard(showOverlay: false)) return;
            Log.Info("SnapWindow closed by user (cut)", "SnapWindow");
            this.Close();
        }
        private void copyCtrlCToolStripMenuItem_Click(object sender, EventArgs e) {
            CopyCurrentImageToClipboard(showOverlay: true);
        }
        private void copyOriginalImageToolStripMenuItem_Click(object sender, EventArgs e) {
            CopyOriginalImageToClipboard(showOverlay: true);
        }
        private void ocrCtrlTToolStripMenuItem_Click(object sender, EventArgs e) { RunOcrOnCurrentImage(); }
        private void keepAfloatToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.TopMost = !this.TopMost;
            ShowOverlay(this.TopMost ? SR.T("Overlay.TopMostOn", "ALWAYS ON TOP") : SR.T("Overlay.TopMostOff", "TOP MOST: OFF"));
            this.keepAfloatToolStripMenuItem.Checked = this.TopMost;
            this.AlwaysOnTop = this.TopMost;
        }
        private void saveImageToolStripMenuItem_Click(object sender, EventArgs e) { saveImage(); }
        private void openImageToolStripMenuItem_Click(object sender, EventArgs e) { openImage(); }
        private void clipboardToolStripMenuItem_Click(object sender, EventArgs e) { openClipboard(); }
        private void originalLocationToolStripMenuItem_Click(object sender, EventArgs e) { initLocation(); }
        private void originalSizeToolStripMenuItem_Click(object sender, EventArgs e) { zoomOff(); }
        private void zoomInToolStripMenuItem_Click(object sender, EventArgs e) { zoomIn(); }
        private void zoomOutToolStripMenuItem_Click(object sender, EventArgs e) { zoomOut(); }
        private void size10ToolStripMenuItem_Click(object sender, EventArgs e) { ZoomToPercent(10); }
        private void size50ToolStripMenuItem_Click(object sender, EventArgs e) { ZoomToPercent(50); }
        private void size100ToolStripMenuItem_Click(object sender, EventArgs e) { ZoomToPercent(100); }
        private void size150ToolStripMenuItem_Click(object sender, EventArgs e) { ZoomToPercent(150); }
        private void size200ToolStripMenuItem_Click(object sender, EventArgs e) { ZoomToPercent(200); }
        private void size500ToolStripMenuItem_Click(object sender, EventArgs e) { ZoomToPercent(500); }
        private void highlightToolStripMenuItem_Click(object sender, EventArgs e) { ToggleHoverHighlight(!this.isHighlightOnHover); }
        private void dropShadowToolStripMenuItem_Click(object sender, EventArgs e) { ToggleShadow(!this.WindowShadowEnabled); }
        private void preferencesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // PrefForm.ShowSingleton(this.ma);
            var pref = PrefForm.ShowSingleton(this.ma);
            pref?.SetupHistoryTabIfNeededAndShow(HistoryBridge.GetSnapshot());
        }
        private void printToolStripMenuItem_Click(object sender, EventArgs e) { printImage(); }
        private void opacity100toolStripMenuItem_Click(object sender, EventArgs e) { setAlpha(1.0); ShowOverlay(SR.F("Overlay.Opacity", "OPACITY {0}%", 100)); }
        private void opacity90toolStripMenuItem_Click(object sender, EventArgs e) { setAlpha(0.9); ShowOverlay(SR.F("Overlay.Opacity", "OPACITY {0}%", 90)); }
        private void opacity80toolStripMenuItem_Click(object sender, EventArgs e) { setAlpha(0.8); ShowOverlay(SR.F("Overlay.Opacity", "OPACITY {0}%", 80)); }
        private void opacity50toolStripMenuItem_Click(object sender, EventArgs e) { setAlpha(0.5); ShowOverlay(SR.F("Overlay.Opacity", "OPACITY {0}%", 50)); }
        private void opacity30toolStripMenuItem_Click(object sender, EventArgs e) { setAlpha(0.3); ShowOverlay(SR.F("Overlay.Opacity", "OPACITY {0}%", 30)); }
        private void minimizeToolStripMenuItem_Click(object sender, EventArgs e) { this.minimizeWindow(); }
        private void exitToolStripMenuItem_Click(object sender, EventArgs e) { Application.Exit(); }
        private void editPaintToolStripMenuItem_Click(object sender, EventArgs e)
        {
            ToggleAnnotationMode();
        }
        private void PictureBox1_Paint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            // ── Overlay ────────────────────────────────────────────────────────────────
            PaintTextSelection(g);
            PaintNotice(g);

            // ── Hover border ───────────────────────────────────────────────────────────
            if (((isHighlightOnHover && _hoverWindow) || _annotationMode) && _hoverAlphaPercent > 0 && _hoverThicknessPx > 0)
            {
                using (var pen = MakeHoverPen())
                {
                    var r = pictureBox1.ClientRectangle;
                    if (r.Width > 0 && r.Height > 0)
                    {
                        pen.Alignment = PenAlignment.Center;
                        g.DrawRectangle(pen, r);
                    }
                }
            }

            // This strip is drawn over the image only while interacting with the window.
            // It never changes the borderless window or the exported bitmap.
            PaintHoverActions(g);
        }

        private static readonly Color SnapPlateBackground = Color.FromArgb(238, 47, 49, 53);
        private static readonly Color SnapPlateEdge = Color.FromArgb(205, 104, 108, 114);
        private static readonly Color SnapPlateText = Color.WhiteSmoke;

        private struct NoticeLayout
        {
            public Rectangle Bounds, Glyph, Text;
            public bool Wrapped, FullyVisible;
        }

        private struct NoticeSpace
        {
            public int Inset, Padding, Gap, GlyphSize, MaxWidth, MaxHeight, TextLeft;
            public bool ShowGlyph;
            public int TextWidth => MaxWidth - TextLeft - Padding;
        }

        private static int NoticeScale(int value, int dpi)
            => Math.Max(1, (int)Math.Round(value * Math.Max(1, dpi) / 96f));

        // Pure geometry: same right/bottom inset as the hover plate at normal
        // sizes. A notice never covers the hover action hit targets.
        private static NoticeSpace GetNoticeSpace(Size size, int dpi, Rectangle occupied)
        {
            int Scale(int v) => NoticeScale(v, dpi);
            int inset = Scale(16), padding = Scale(10), gap = Scale(7), glyphSize = Scale(16);
            int maxWidth = size.Width - inset * 2;
            if (maxWidth < Scale(44) || size.Height < Scale(50)) return default(NoticeSpace);
            int topLimit = occupied.IsEmpty ? inset : Math.Max(inset, occupied.Bottom + Scale(4));
            int maxHeight = size.Height - inset - topLimit;
            if (maxHeight < Scale(32) && occupied.IsEmpty)
            {
                inset = Scale(8);
                maxWidth = size.Width - inset * 2;
                maxHeight = size.Height - inset * 2;
            }
            if (maxWidth < Scale(44) || maxHeight < Scale(28)) return default(NoticeSpace);
            bool showGlyph = maxWidth >= 2 * padding + glyphSize + gap + Scale(28);
            return new NoticeSpace
            {
                Inset = inset, Padding = padding, Gap = gap, GlyphSize = glyphSize,
                MaxWidth = maxWidth, MaxHeight = maxHeight, ShowGlyph = showGlyph,
                TextLeft = padding + (showGlyph ? glyphSize + gap : 0)
            };
        }

        private static NoticeLayout CalculateNoticeLayout(Size size, int dpi, Size natural, Size wrapped, int lineHeight, Rectangle occupied)
        {
            int Scale(int v) => NoticeScale(v, dpi);
            var space = GetNoticeSpace(size, dpi, occupied);
            if (space.TextWidth < Scale(20) || lineHeight <= 0) return default(NoticeLayout);
            int preferredH = Math.Max(Scale(32), lineHeight + Scale(12));
            bool wrap = natural.Width > space.TextWidth && wrapped.Width <= space.TextWidth &&
                wrapped.Height > lineHeight && wrapped.Height <= lineHeight * 2 + Scale(2) &&
                wrapped.Height + Scale(12) <= space.MaxHeight;
            int height = wrap ? Math.Max(preferredH, wrapped.Height + Scale(12)) : preferredH;
            if (height > space.MaxHeight) return default(NoticeLayout);
            int width = Math.Min(space.MaxWidth, space.TextLeft + space.Padding + (wrap ? space.TextWidth : Math.Max(1, natural.Width)));
            var bounds = new Rectangle(size.Width - space.Inset - width, size.Height - space.Inset - height, width, height);
            if (bounds.IntersectsWith(occupied)) return default(NoticeLayout);
            return new NoticeLayout
            {
                Bounds = bounds,
                Glyph = space.ShowGlyph ? new Rectangle(bounds.Left + space.Padding, bounds.Top + (height - space.GlyphSize) / 2,
                    space.GlyphSize, space.GlyphSize) : Rectangle.Empty,
                Text = new Rectangle(bounds.Left + space.TextLeft, bounds.Top + Scale(4), width - space.TextLeft - space.Padding, height - Scale(8)),
                Wrapped = wrap,
                FullyVisible = wrap || natural.Width <= space.TextWidth
            };
        }

        private NoticeLayout MeasureNotice(Graphics g)
        {
            if (string.IsNullOrEmpty(_overlayText) || _overlayFont == null) return default(NoticeLayout);
            int dpi = DeviceDpi;
            var size = pictureBox1.ClientSize;
            var occupied = GetHoverActionLayout().Bounds;
            var space = GetNoticeSpace(size, dpi, occupied);
            if (space.TextWidth <= 0) return default(NoticeLayout);
            var single = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            var natural = TextRenderer.MeasureText(g, _overlayText, _overlayFont, new Size(int.MaxValue, int.MaxValue), single);
            int lineHeight = Math.Max(natural.Height,
                TextRenderer.MeasureText(g, "Ag あ", _overlayFont, new Size(int.MaxValue, int.MaxValue), single).Height);
            var wrapped = natural.Width > space.TextWidth
                ? TextRenderer.MeasureText(g, _overlayText, _overlayFont, new Size(space.TextWidth, int.MaxValue),
                    TextFormatFlags.NoPadding | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix)
                : natural;
            return CalculateNoticeLayout(size, dpi, natural, wrapped, lineHeight, occupied);
        }

        private void PaintNotice(Graphics g)
        {
            if (_noticeFallbackOwner != null)
            {
                if (_noticeFallbackOwner.IsDisposed || !_noticeFallbackOwner.Visible)
                    QueueWarningFitCheck();
                return;
            }
            var layout = MeasureNotice(g);
            // Hover controls can return after menu/drag/annotation transitions.
            // Recheck after painting, not by creating a popup from inside Paint.
            if (_overlayText != null && _overlayKind == SnapNoticeKind.Warning && !layout.FullyVisible)
                QueueWarningFitCheck();
            if (layout.Bounds.IsEmpty) return;
            int dpi = DeviceDpi;
            bool hc = SystemInformation.HighContrast;
            var background = hc ? SystemColors.Window : SnapPlateBackground;
            var edge = hc ? SystemColors.WindowText : SnapPlateEdge;
            var textColor = hc ? SystemColors.WindowText : SnapPlateText;
            var iconColor = hc ? textColor : _overlayKind == SnapNoticeKind.Success ? Color.FromArgb(156, 226, 172) :
                _overlayKind == SnapNoticeKind.Warning ? Color.FromArgb(255, 197, 138) : textColor;
            var glyph = _overlayKind == SnapNoticeKind.Success ? UiIconKind.Done :
                _overlayKind == SnapNoticeKind.Warning ? UiIconKind.Warning :
                _overlayKind == SnapNoticeKind.Zoom ? UiIconKind.Magnify : UiIconKind.Info;
            var frame = layout.Bounds;
            frame.Width--;
            frame.Height--;
            using (var path = RoundedRect(frame, Math.Max(1, DpiScale(7))))
            using (var brush = new SolidBrush(background))
            using (var pen = new Pen(edge, Math.Max(1f, dpi / 96f)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            if (!layout.Glyph.IsEmpty) UiIcon.Draw(g, layout.Glyph, glyph, iconColor, layout.Glyph.Width);
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
                (layout.Wrapped ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, _overlayText, _overlayFont, layout.Text, textColor, flags);
        }

        private enum HoverAction { None, Copy, Annotate, Close, CopySelectedText, ExitTextSelection }

        // Layout is a value, not paint-time state: drawing and pointer input always use
        // exactly the same current size/DPI. Leave the resize edge and corners clear.
        private struct HoverActionLayout
        {
            public Rectangle Bounds, Copy, Annotate, Close;
            public bool TextMode;

            public HoverAction HitTest(Point point)
            {
                if (Copy.Contains(point)) return TextMode ? HoverAction.CopySelectedText : HoverAction.Copy;
                if (Annotate.Contains(point)) return HoverAction.Annotate;
                if (Close.Contains(point)) return TextMode ? HoverAction.ExitTextSelection : HoverAction.Close;
                return HoverAction.None;
            }
        }

        private static HoverActionLayout CalculateHoverActionLayout(Size size, int dpi) =>
            CalculateHoverActionLayoutCore(size, dpi, false, false);

        private static HoverActionLayout CalculateTextSelectionHoverActionLayout(Size size, int dpi, bool exitOnly) =>
            CalculateHoverActionLayoutCore(size, dpi, true, exitOnly);

        private static HoverActionLayout CalculateHoverActionLayoutCore(Size size, int dpi, bool textMode, bool exitOnly)
        {
            float scale = Math.Max(1, dpi) / 96f;
            int preferredButton = Math.Max(1, (int)Math.Round(28 * scale));
            int minimumButton = Math.Max(1, (int)Math.Round(24 * scale));
            int padding = Math.Max(1, (int)Math.Round(2 * scale));
            int separator = Math.Max(1, (int)Math.Round(6 * scale));
            int grip = Math.Max(12, (int)(GRIP_PX * scale));
            int resizeBand = Math.Max(6, (int)(6 * scale));
            // Equal visible top/right margins. The first clickable pixel is
            // still outside the corner resize grip, even at fractional DPI.
            int inset = Math.Max(resizeBand, grip - padding);
            int button = Math.Min(preferredButton,
                size.Height - inset - padding - resizeBand);
            if (button < minimumButton) return default(HoverActionLayout);
            int height = button + 2 * padding;
            int singleWidth = button + 2 * padding;
            int fullWidth = (textMode ? 2 : 3) * button + separator + 2 * padding;
            if (size.Width < singleWidth + 2 * inset)
                return default(HoverActionLayout);

            // Very short/narrow captures retain a single close target. All
            // actions remain available via context menu and shortcuts.
            bool full = !exitOnly && button == preferredButton && size.Width >= fullWidth + 2 * inset;
            int width = full ? fullWidth : singleWidth;
            int top = inset;
            var bounds = new Rectangle(size.Width - inset - width, inset, width, height);
            var layout = new HoverActionLayout
            {
                Bounds = bounds,
                TextMode = textMode,
                Close = new Rectangle(bounds.Right - padding - button, top + padding, button, button)
            };
            if (full)
            {
                layout.Copy = new Rectangle(bounds.Left + padding, top + padding, button, button);
                if (!textMode) layout.Annotate = new Rectangle(layout.Copy.Right, top + padding, button, button);
            }
            return layout;
        }

        private HoverActionLayout GetHoverActionLayout()
        {
            if (!_hoverWindow || _annotationMode || _isDragging || _isResizing || _textSelecting ||
                rightContextMenuStrip?.Visible == true || _textSelectionContextMenu?.Visible == true)
                return default(HoverActionLayout);
            if (!_textSelectionActive)
                return CalculateHoverActionLayout(pictureBox1.ClientSize, DeviceDpi);
            var layout = CalculateTextSelectionHoverActionLayout(pictureBox1.ClientSize, DeviceDpi, false);
            // A control may not occupy a recognized word's hit target.
            // Prefer a compact exit-only plate, then the menu/keyboard fallback.
            if (!TextSelectionPlateOverlapsWords(layout.Bounds)) return layout;
            layout = CalculateTextSelectionHoverActionLayout(pictureBox1.ClientSize, DeviceDpi, true);
            return TextSelectionPlateOverlapsWords(layout.Bounds) ? default(HoverActionLayout) : layout;
        }

        private void PaintHoverActions(Graphics g)
        {
            var layout = GetHoverActionLayout();
            if (layout.Bounds.IsEmpty) return;
            bool highContrast = SystemInformation.HighContrast;
            var back = highContrast ? SystemColors.Window : SnapPlateBackground;
            var edge = highContrast ? SystemColors.WindowText : SnapPlateEdge;
            var icon = highContrast ? SystemColors.WindowText : SnapPlateText;
            int radius = Math.Max(1, DpiScale(7));
            var frame = layout.Bounds;
            frame.Width--;
            frame.Height--;
            using (var path = RoundedRect(frame, radius))
            using (var brush = new SolidBrush(back))
            using (var pen = new Pen(edge, Math.Max(1f, DeviceDpi / 96f)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            var hover = layout.HitTest(pictureBox1.PointToClient(Cursor.Position));
            if (!layout.Copy.IsEmpty)
            {
                DrawHoverAction(g, layout.Copy, layout.TextMode ? HoverAction.CopySelectedText : HoverAction.Copy, hover, icon, highContrast);
                if (!layout.Annotate.IsEmpty)
                    DrawHoverAction(g, layout.Annotate, HoverAction.Annotate, hover, icon, highContrast);
                int x = ((layout.TextMode ? layout.Copy.Right : layout.Annotate.Right) + layout.Close.Left) / 2;
                using (var pen = new Pen(edge, Math.Max(1f, DeviceDpi / 96f)))
                    g.DrawLine(pen, x, layout.Close.Top + DpiScale(5), x, layout.Close.Bottom - DpiScale(5));
            }
            DrawHoverAction(g, layout.Close, layout.TextMode ? HoverAction.ExitTextSelection : HoverAction.Close, hover, icon, highContrast);
        }

        private void DrawHoverAction(Graphics g, Rectangle rect, HoverAction action,
            HoverAction hover, Color icon, bool highContrast)
        {
            bool disabled = action == HoverAction.CopySelectedText && !HasSelectedText;
            if (hover == action && !disabled)
            {
                bool pressed = _pressedHoverAction == action;
                var fill = highContrast ? SystemColors.Highlight :
                    action == HoverAction.Close
                        ? (pressed ? Color.FromArgb(139, 47, 50) : Color.FromArgb(105, 55, 59))
                        : (pressed ? Color.FromArgb(83, 87, 94) : Color.FromArgb(65, 69, 75));
                using (var path = RoundedRect(Rectangle.Inflate(rect, -1, -1), Math.Max(1, DpiScale(5))))
                using (var brush = new SolidBrush(fill))
                    g.FillPath(brush, path);
                if (highContrast) icon = SystemColors.HighlightText;
            }

            // Keep the overlay image-independent, but use the same icon paths as
            // the annotation toolbar. The full rect remains the hit target.
            var glyph = action == HoverAction.Copy || action == HoverAction.CopySelectedText ? UiIconKind.Copy :
                action == HoverAction.Annotate ? UiIconKind.Pen :
                action == HoverAction.ExitTextSelection ? UiIconKind.Done : UiIconKind.Close;
            if (disabled) icon = highContrast ? SystemColors.GrayText : Color.FromArgb(120, icon);
            int size = Math.Max(1, (int)Math.Round(20f * DeviceDpi / 96f));
            UiIcon.Draw(g, rect, glyph, icon, Math.Min(size, Math.Min(rect.Width, rect.Height)));
        }

        private static WindowShortcutAction ToWindowShortcut(HoverAction action)
        {
            switch (action)
            {
                case HoverAction.Copy: return WindowShortcutAction.Copy;
                case HoverAction.Annotate: return WindowShortcutAction.Annotation;
                case HoverAction.Close: return WindowShortcutAction.Close;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
        }

        private HoverAction UpdateHoverAction(Point point)
        {
            var layout = GetHoverActionLayout();
            var next = layout.HitTest(point);
            if (next == _hoverAction) return next;
            _hoverAction = next;
            if (!layout.Bounds.IsEmpty) pictureBox1.Invalidate(layout.Bounds);
            if (_hoverActionTip == null) return next;
            string hint = "";
            if (next != HoverAction.None && _pressedHoverAction == HoverAction.None)
            {
                string label = next == HoverAction.CopySelectedText ? SR.T("TextSelection.Copy") :
                    next == HoverAction.ExitTextSelection ? SR.T("TextSelection.Exit") :
                    next == HoverAction.Copy ? SR.T("Menu.Copy") :
                    next == HoverAction.Annotate ? SR.T("Menu.EditAnnotations") : SR.T("Menu.CloseWindow");
                string shortcut = next == HoverAction.CopySelectedText ? "Ctrl+C" :
                    next == HoverAction.ExitTextSelection ? "Esc" :
                    WindowShortcutMap.ToDisplayText(WindowShortcutMap.Current.GetKey(ToWindowShortcut(next)));
                hint = label + " (" + shortcut + ")";
            }
            _hoverActionTip.SetToolTip(pictureBox1, hint);
            return next;
        }

        private void ResetHoverAction()
        {
            _hoverAction = HoverAction.None;
            _pressedHoverAction = HoverAction.None;
            _hoverActionTip?.SetToolTip(pictureBox1, "");
            pictureBox1.Invalidate();
        }

        private bool TryBeginHoverAction(Point point)
        {
            var layout = GetHoverActionLayout();
            var hit = layout.HitTest(point);
            if (hit == HoverAction.None) return false;
            _pressedHoverAction = hit;
            _hoverActionTip?.SetToolTip(pictureBox1, "");
            pictureBox1.Invalidate(layout.Bounds);
            return true;
        }

        private bool TryEndHoverAction(Point point)
        {
            var pressed = _pressedHoverAction;
            if (pressed == HoverAction.None) return false;
            var layout = GetHoverActionLayout();
            _pressedHoverAction = HoverAction.None;
            pictureBox1.Invalidate(layout.Bounds);
            if (layout.HitTest(point) == pressed)
            {
                if (pressed == HoverAction.CopySelectedText) CopySelectedText();
                else if (pressed == HoverAction.ExitTextSelection) EndTextSelection();
                else ExecuteWindowShortcut(ToWindowShortcut(pressed));
            }
            return true;
        }

        public void printImage() => PrintCurrentImage(dialog => dialog.ShowDialog());

        private void PrintCurrentImage(Func<PrintDialog, DialogResult> showDialog)
        {
            using (var image = GetCurrentBitmapClone())
            {
                if (image == null) return;

                using (var document = new PrintDocument())
                using (var dialog = new PrintDialog { Document = document })
                {
                    document.PrintPage += (sender, e) =>
                    {
                        e.Graphics.DrawImage(image, e.MarginBounds);
                        e.HasMorePages = false;
                    };

                    if (showDialog(dialog) != DialogResult.OK) return;

                    document.Print();
                    ShowNotice(SR.T("Overlay.Printed", "PRINTED"), SnapNoticeKind.Success);
                }
            }
        }

        public void minimizeWindow()
        {
            this.WindowState = FormWindowState.Minimized;
            ShowOverlay(SR.T("Overlay.Minimized", "MINIMIZED"));
        }
        public void showWindow()
        {
            this.WindowState = FormWindowState.Normal;
            ShowOverlay(SR.T("Overlay.Shown", "SHOW"));
        }
        public void closeWindow()
        {
            ShowOverlay(SR.T("Overlay.Closed", "CLOSED"));
            Log.Info("SnapWindow closed by user (menu)", "SnapWindow");
            this.Close();
        }

        public void copyImage(object sender) => copyCtrlCToolStripMenuItem_Click(sender, EventArgs.Empty);
        public void closeImage(object sender) => closeESCToolStripMenuItem_Click(sender, EventArgs.Empty);
        public void afloatImage(object sender) => keepAfloatToolStripMenuItem_Click(sender, EventArgs.Empty);
        public void editInMSPaint(object sender)
        {
            editPaintToolStripMenuItem_Click(sender, EventArgs.Empty);
            ShowNotice(SR.T("Overlay.EditedInPaint", "EDITED IN MSPAINT"), SnapNoticeKind.Success);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisposeRuntimeResources();
            base.OnFormClosed(e);
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            this._originalLocation = this.Location;
            Log.Debug($"Original Location: {this._originalLocation}", "SnapWindow");
        }
        private int DpiScale(int px) => (int)Math.Round(px * this.DeviceDpi / 96.0);

        #endregion

    }
}

