using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using CommunityToolkit.WinUI.Notifications;
using Kiritori.Helpers;
using Kiritori.Services.Notifications;
using Kiritori.Services.Ocr;
using Windows.UI.Notifications;

namespace Kiritori
{
    public partial class SnapWindow : Form
    {
        #region ===== 効果 / 見た目 =====
        public void ToggleShadow(bool enable)
        {
            this.WindowShadowEnabled = enable;
            this.RecreateHandle();
            ShowOverlay(this.WindowShadowEnabled ? SR.T("Overlay.SnapShadowOn", "SHADOW: ON") : SR.T("Overlay.SnapShadowOff", "SHADOW: OFF"));
        }

        public void ToggleHoverHighlight(bool enable)
        {
            this.isHighlightOnHover = enable;
            ShowOverlay(this.isHighlightOnHover ? SR.T("Overlay.HoverOn", "HOVER HIGHLIGHT: ON") : SR.T("Overlay.HoverOff", "HOVER HIGHLIGHT: OFF"));
        }

        public void setAlpha(double alpha)
        {
            this.Opacity = alpha;
            this.WindowOpacityPercent = alpha;
        }

        private enum SnapNoticeKind { Info, Success, Warning, Zoom }

        public void ShowOverlay(string text) => ShowOverlayCore(text, SnapNoticeKind.Info, force: false);

        private void ShowNotice(string text, SnapNoticeKind kind) => ShowOverlayCore(text, kind, force: false);

        private void ClearNotice()
        {
            _overlayTimer.Stop();
            unchecked { _noticeGeneration++; }
            _noticeFallbackPending = false;
            HideNoticeFallback();
            if (_overlayText == null) return;
            _overlayText = null;
            _overlayForced = false;
            pictureBox1.Invalidate();
        }

        // Exceptional edit feedback must stay readable even if ordinary status
        // overlays are disabled or the image is too small for the notice plate.
        private void ShowAnnotationFeedback(string text)
            => ShowOverlayCore(text, SnapNoticeKind.Warning, force: true);

        private void ShowOverlayCore(string text, SnapNoticeKind kind, bool force)
        {
            if (IsDisposed || Disposing || (!force && !this.OverlayEnabled) || string.IsNullOrWhiteSpace(text)) return;
            // Even a suppressed compact notice supersedes the previous message.
            ClearNotice();
            if (kind != SnapNoticeKind.Warning &&
                (pictureBox1.ClientSize.Width < DpiScale(100) || pictureBox1.ClientSize.Height < DpiScale(50))) return;

            // Replace rapid feedback rather than queueing. Avoid periodic
            // repaints or changing text opacity while the notice is on screen.
            _overlayText = text;
            _overlayKind = kind;
            _overlayForced = force;
            _overlayTimer.Interval = kind == SnapNoticeKind.Warning ? 3500 : 2000;
            _overlayTimer.Start();
            EnsureWarningFits();
            pictureBox1.Invalidate();
        }

        private void HideNoticeFallback()
        {
            var owner = _noticeFallbackOwner;
            _noticeFallbackOwner = null;
            if (owner != null && !owner.IsDisposed)
                try { _noticeTip.Hide(owner); }
                catch (InvalidOperationException) { }
        }

        private void QueueWarningFitCheck()
        {
            if (_noticeFallbackPending || IsDisposed || Disposing || !IsHandleCreated) return;
            _noticeFallbackPending = true;
            int generation = _noticeGeneration;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_noticeGeneration != generation) return;
                    _noticeFallbackPending = false;
                    if (!IsDisposed && !Disposing)
                        EnsureWarningFits();
                }));
            }
            catch (InvalidOperationException) { _noticeFallbackPending = false; }
        }

        private void EnsureWarningFits()
        {
            if (_overlayKind != SnapNoticeKind.Warning || _overlayText == null ||
                !Visible || WindowState == FormWindowState.Minimized ||
                !pictureBox1.IsHandleCreated || IsDisposed || Disposing)
                return;
            if (_noticeFallbackOwner != null)
            {
                if (!_noticeFallbackOwner.IsDisposed && _noticeFallbackOwner.Visible) return;
                HideNoticeFallback();
                pictureBox1.Invalidate();
            }
            using (var g = pictureBox1.CreateGraphics())
            {
                var layout = MeasureNotice(g);
                if (layout.FullyVisible) return;
            }

            // Native tooltip as a compact/emergency fallback only. It does not
            // change the captured bitmap or take over focus. Annotation mode
            // uses its palette anchor so the feedback is near the active tool.
            Control owner = _overlayForced && _annotationPalette != null && !_annotationPalette.IsDisposed && _annotationPalette.Visible
                ? (Control)_annotationPalette : pictureBox1;
            try
            {
                _noticeTip.Show(_overlayText, owner, DpiScale(8), Math.Max(1, owner.ClientSize.Height - DpiScale(2)), _overlayTimer.Interval);
                _noticeFallbackOwner = owner;
                pictureBox1.Invalidate();
            }
            catch (InvalidOperationException) { /* owner closed; retain the clipped plate if it fits */ }
        }

        private float HoverThicknessDpi()
        {
            float t = _hoverThicknessPx * (this.DeviceDpi / 96f);
            return (t < 1f) ? 1f : t;
        }

        private Pen MakeHoverPen()
        {
            int a = Math.Max(0, Math.Min(255, (int)Math.Round(_hoverAlphaPercent * 2.55)));
            float w = HoverThicknessDpi();
            Color c = Color.FromArgb(a, _hoverColor);
            var pen = new Pen(c, w) { Alignment = PenAlignment.Inset };
            return pen;
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        #endregion

    }
}