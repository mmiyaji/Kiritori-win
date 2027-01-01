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
        #region ===== マウス入力（移動・リサイズ） =====
        private void pictureBox1_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (TryBeginHoverAction(e.Location)) return;
            ResetHoverAction();
            if (TryBeginTextSelectionGesture(e.Location, exactOnly: true)) return;

            // リサイズ優先
            var hit = HitTestAnchor(e.Location);
            if (hit != ResizeAnchor.None)
            {
                _anchor = hit;
                _isResizing = true;
                _isDragging = false;
                _dragStartScreen = Cursor.Position;
                _lastManualResizeRequest = Rectangle.Empty;
                _lastManualResizeActual = Rectangle.Empty;
                _startSize = this.Size;
                _startLocation = this.Location;

                _imgAspect = (pictureBox1.Image != null)
                    ? (float)pictureBox1.Image.Width / pictureBox1.Image.Height
                    : (float)Math.Max(1, this.ClientSize.Width) / Math.Max(1, this.ClientSize.Height);

                BeginResizePreview();
                if (!_isResizeInteractive)
                {
                    _isResizing = false;
                    _anchor = ResizeAnchor.None;
                    _imgAspect = null;
                    return;
                }
                pictureBox1.Capture = true;
                this.Cursor = GetCursorForAnchor(_anchor);
                return;
            }

            if (TryBeginTextSelectionGesture(e.Location, exactOnly: false)) return;

            StopZoomForPointerGesture();
            // 移動開始
            mousePoint = new Point(e.X, e.Y);
            _isDragging = true;
            pictureBox1.Invalidate();
        }
        private ResizeAnchor _lastHoverAnchor = ResizeAnchor.None;
        private Rectangle _lastManualResizeRequest, _lastManualResizeActual;

        private void SetCursorIfChanged(Cursor c)
        {
            if (!ReferenceEquals(this.Cursor, c)) this.Cursor = c;
        }

        // ← ResizeAnchor.None のときは必ず SizeAll を返すようにしておく
        private Cursor GetCursorForAnchor(ResizeAnchor a)
        {
            switch (a)
            {
                case ResizeAnchor.Left: 
                case ResizeAnchor.Right:  return Cursors.SizeWE;
                case ResizeAnchor.Top: 
                case ResizeAnchor.Bottom: return Cursors.SizeNS;
                case ResizeAnchor.TopLeft: 
                case ResizeAnchor.BottomRight: return Cursors.SizeNWSE;
                case ResizeAnchor.TopRight: 
                case ResizeAnchor.BottomLeft: return Cursors.SizeNESW;
                case ResizeAnchor.None:
                default: return Cursors.SizeAll;   // ★ 通常ホバーは SizeAll
            }
        }

        private void pictureBox1_MouseMove(object sender, MouseEventArgs e)
        {
            // === 非リサイズ時：ここでカーソルを確定して return ===
            if (!_isResizing)
            {
                // The overlay consumes only its visible action targets.
                var hoveredAction = UpdateHoverAction(e.Location);
                if (_pressedHoverAction != HoverAction.None || hoveredAction != HoverAction.None)
                {
                    SetCursorIfChanged(hoveredAction == HoverAction.CopySelectedText && !HasSelectedText ? Cursors.Default : Cursors.Hand);
                    return;
                }
                if (TryMoveTextSelectionGesture(e)) return;

                // 2) リサイズの“縁”かどうかヒットテスト（縁ならサイズカーソル、そうでなければ SizeAll）
                var hoverAnchor = HitTestAnchor(e.Location);   // ← ここで判定
                _lastHoverAnchor = hoverAnchor;
                SetCursorIfChanged(GetCursorForAnchor(hoverAnchor));

                // 3) ドラッグ移動（必要なら）
                if (_isDragging && (e.Button & MouseButtons.Left) == MouseButtons.Left)
                {
                    this.Left += e.X - mousePoint.X;
                    this.Top  += e.Y - mousePoint.Y;
                    this.Opacity = this.WindowOpacityPercent * DRAG_ALPHA;
                }
                return; // ★ ここで終わる
            }

            // === ここからリサイズ中 ===
            if ((e.Button & MouseButtons.Left) != MouseButtons.Left)
            {
                // Defensive fallback if a release message was lost.
                FinishMouseResize(releaseCapture: true);
                return;
            }
            ApplyManualResize(Cursor.Position, (Control.ModifierKeys & Keys.Shift) == Keys.Shift);
            SetCursorIfChanged(GetCursorForAnchor(_anchor));
        }

        private void ApplyManualResize(Point now, bool lockAspect)
        {
            int dx = now.X - _dragStartScreen.X;
            int dy = now.Y - _dragStartScreen.Y;

            var initial = new Rectangle(_startLocation, _startSize);
            var bounds = CalculateManualResizeBounds(initial, new Point(dx, dy), _anchor,
                lockAspect, _imgAspect, MinimumSize);

            // A single native bounds update, only for an actual change. Let
            // normal invalidation coalesce queued paints instead of calling
            // synchronous Refresh() on every mouse message.
            if (Bounds != bounds && (bounds != _lastManualResizeRequest || Bounds != _lastManualResizeActual))
            {
                SetBounds(bounds.X, bounds.Y, bounds.Width, bounds.Height,
                    BoundsSpecified.Location | BoundsSpecified.Size);

                // The OS can enforce a different minimum on a particular
                // monitor/window. Preserve the opposite edge using the real
                // size, but only make a second location update when needed.
                int x = IsLeftAnchor(_anchor) ? initial.Right - Width : Left;
                int y = IsTopAnchor(_anchor) ? initial.Bottom - Height : Top;
                if (x != Left || y != Top)
                    SetBounds(x, y, Width, Height, BoundsSpecified.Location);
            }
            _lastManualResizeRequest = bounds;
            _lastManualResizeActual = Bounds;
        }

        private static bool IsLeftAnchor(ResizeAnchor anchor) =>
            anchor == ResizeAnchor.Left || anchor == ResizeAnchor.TopLeft || anchor == ResizeAnchor.BottomLeft;
        private static bool IsRightAnchor(ResizeAnchor anchor) =>
            anchor == ResizeAnchor.Right || anchor == ResizeAnchor.TopRight || anchor == ResizeAnchor.BottomRight;
        private static bool IsTopAnchor(ResizeAnchor anchor) =>
            anchor == ResizeAnchor.Top || anchor == ResizeAnchor.TopLeft || anchor == ResizeAnchor.TopRight;
        private static bool IsBottomAnchor(ResizeAnchor anchor) =>
            anchor == ResizeAnchor.Bottom || anchor == ResizeAnchor.BottomLeft || anchor == ResizeAnchor.BottomRight;

        private static Rectangle CalculateManualResizeBounds(Rectangle start, Point delta, ResizeAnchor anchor,
            bool lockAspect, float? aspect, Size minimum)
        {
            bool left = IsLeftAnchor(anchor), right = IsRightAnchor(anchor);
            bool top = IsTopAnchor(anchor), bottom = IsBottomAnchor(anchor);
            int minW = Math.Max(1, minimum.Width), minH = Math.Max(1, minimum.Height);
            int width = start.Width + (right ? delta.X : left ? -delta.X : 0);
            int height = start.Height + (bottom ? delta.Y : top ? -delta.Y : 0);
            bool corner = (left || right) && (top || bottom);
            if (corner && lockAspect && aspect.HasValue && aspect.Value > 0 &&
                !float.IsInfinity(aspect.Value) && !float.IsNaN(aspect.Value))
            {
                double ratio = aspect.Value;
                // Preserve the original dominant-axis behavior, including
                // minimum bounds, while keeping the opposing edges anchored.
                if (Math.Abs(width - start.Width) >= Math.Abs(height - start.Height))
                {
                    width = Math.Max(width, Math.Max(minW, (int)Math.Min(int.MaxValue, Math.Ceiling(minH * ratio))));
                    height = Math.Max(minH, (int)Math.Min(int.MaxValue, Math.Round(width / ratio)));
                }
                else
                {
                    height = Math.Max(height, Math.Max(minH, (int)Math.Min(int.MaxValue, Math.Ceiling(minW / ratio))));
                    width = Math.Max(minW, (int)Math.Min(int.MaxValue, Math.Round(height * ratio)));
                }
            }
            width = Math.Max(minW, width);
            height = Math.Max(minH, height);
            return new Rectangle(left ? start.Right - width : start.Left,
                top ? start.Bottom - height : start.Top, width, height);
        }

        private void pictureBox1_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            if (_isResizing)
            {
                // Windows coalesces WM_MOUSEMOVE. A fast release can arrive
                // before the last move is dispatched; commit the actual final
                // pointer geometry before the one sharp resize render.
                ApplyManualResize(Cursor.Position, (Control.ModifierKeys & Keys.Shift) == Keys.Shift);
                FinishMouseResize(releaseCapture: true);
                SetCursorIfChanged(GetCursorForAnchor(HitTestAnchor(e.Location)));
                return;
            }

            if (TryEndHoverAction(e.Location) || TryFinishTextSelectionGesture(e.Location)) return;
            _isDragging = false;
            this.Opacity = this.WindowOpacityPercent;
            pictureBox1.Invalidate();
        }

        private void FinishMouseResize(bool releaseCapture)
        {
            if (!_isResizing) return;
            // Mark the gesture complete before releasing capture: WinForms
            // raises MouseCaptureChanged synchronously on capture loss.
            _isResizing = false;
            _isDragging = false;
            _anchor = ResizeAnchor.None;
            _imgAspect = null;
            this.Opacity = this.WindowOpacityPercent;
            if (releaseCapture && pictureBox1.Capture) pictureBox1.Capture = false;
            FinishResizePreview();
            pictureBox1.Invalidate();
        }

        private void PictureBox1_CaptureChanged(object sender, EventArgs e)
        {
            if (_runtimeResourcesDisposed || IsDisposed || Disposing || pictureBox1.Capture) return;
            ResetHoverAction();
            EndTextSelectionGesture(releaseCapture: false);
            if (_annotationDragging) CancelAnnotationDrag();
            if (_isResizing)
            {
                FinishMouseResize(releaseCapture: false);
                SetCursorIfChanged(Cursors.Default);
            }
            _isDragging = false;
            this.Opacity = this.WindowOpacityPercent;
        }

        private ResizeAnchor HitTestAnchor(Point p) =>
            HitTestResizeAnchor(pictureBox1.ClientSize, p, DeviceDpi);

        private static ResizeAnchor HitTestResizeAnchor(Size size, Point p, int dpi)
        {
            int w = size.Width, h = size.Height;
            if (p.X < 0 || p.Y < 0 || p.X >= w || p.Y >= h) return ResizeAnchor.None;
            float scale = Math.Max(1, dpi) / 96f;
            int grip = (int)Math.Max(12, GRIP_PX * scale);
            int band = (int)Math.Max(6, 6 * scale);

            // Leave a useful center drag region on every axis and never allow
            // opposing corners to overlap. Tiny/sliver windows are move-only
            // when two opposing directions cannot be distinguished reliably.
            int center = Math.Max(1, (int)Math.Round(6 * scale));
            int gx = Math.Min(grip, Math.Max(0, (w - center) / 2));
            int gy = Math.Min(grip, Math.Max(0, (h - center) / 2));
            int minimumGrip = Math.Max(2, (int)Math.Ceiling(2 * scale));
            if (gx < minimumGrip || gy < minimumGrip) return ResizeAnchor.None;
            int bx = Math.Min(band, gx), by = Math.Min(band, gy);
            bool left = p.X < gx, right = p.X >= w - gx;
            bool top = p.Y < gy, bottom = p.Y >= h - gy;
            if (left && top) return ResizeAnchor.TopLeft;
            if (right && top) return ResizeAnchor.TopRight;
            if (left && bottom) return ResizeAnchor.BottomLeft;
            if (right && bottom) return ResizeAnchor.BottomRight;
            if (!left && !right && p.Y < by) return ResizeAnchor.Top;
            if (!left && !right && p.Y >= h - by) return ResizeAnchor.Bottom;
            if (!top && !bottom && p.X < bx) return ResizeAnchor.Left;
            if (!top && !bottom && p.X >= w - bx) return ResizeAnchor.Right;
            return ResizeAnchor.None;
        }

        #endregion

    }
}
