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
        #region ===== ズーム関連 =====
        public void zoomIn() => ZoomByStep(1);
        public void zoomOut() => ZoomByStep(-1);

        private bool CanChangeZoom => _originalImage != null &&
            !_isResizing && !_isResizeInteractive && !_isDragging && !_annotationDragging && !_textSelecting &&
            !IsDisposed && !Disposing;

        private static double MonotonicZoomMs => Stopwatch.GetTimestamp() * (1000d / Stopwatch.Frequency);

        private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SystemParametersInfo(uint action, uint param,
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] out bool value, uint flags);
        // Respect the Windows animation accessibility preference without changing it.
        private bool CanAnimateZoom => _smoothZoomEnabled &&
            SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool enabled, 0) && enabled;

        private void ZoomByStep(int direction)
        {
            if (!CanChangeZoom) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;
            var sourceSize = source.Size;
            float minimum = GetNormalZoomMinimum(sourceSize);
            float maximum = GetZoomMaximum(sourceSize);
            // On tiny images use at least a pixel of change on the longer axis.
            // Larger captures retain the existing ten-percentage-point step.
            float step = Math.Max(STEP_LINEAR, GetPhysicalZoomMinimum(sourceSize));
            float current = ClampZoomScale(sourceSize, _scale, false);
            bool sameViewport = ClientSize == CalculateZoomViewport(sourceSize, current);
            double now = MonotonicZoomMs;
            bool animate = CanAnimateZoom;
            bool inBurst = now - _lastZoomInputMs <= INPUT_BURST_MS;
            float baseGoal = animate && _isZoomAnimating && inBurst ? _animToScale : current;

            // Manual resize is allowed to create a non-uniform viewport.
            // Restore the original aspect on keyboard zoom without enlarging
            // an axis on zoom-out or shrinking an axis on zoom-in.
            if (!sameViewport && !_isZoomAnimating)
            {
                float sx = (float)ClientSize.Width / sourceSize.Width;
                float sy = (float)ClientSize.Height / sourceSize.Height;
                baseGoal = direction < 0 ? Math.Min(sx, sy) : Math.Max(sx, sy);
            }

            // A manual resize can be smaller than the ordinary zoom floor.
            // Shrink again at that point must not snap up to ten percent.
            if (direction < 0 && current < minimum)
            {
                // Do not enlarge a viewport manually resized below the ordinary
                // zoom floor. Interrupt an in-flight increase at its current size.
                if (_isZoomAnimating && _animToScale > current)
                {
                    StopZoomAnimation(false);
                    ApplyZoom(true);
                }
                ShowZoomNotice(_isZoomAnimating ? _animToScale : current);
                return;
            }
            if ((direction < 0 && baseGoal <= minimum) ||
                (direction > 0 && baseGoal >= maximum))
            {
                // A repeated key at an in-flight limit must not freeze the
                // animation halfway to its already valid goal.
                bool sameDirection = _isZoomAnimating &&
                    (direction < 0 ? _animToScale <= current : _animToScale >= current);
                if (_isZoomAnimating && !sameDirection)
                {
                    StopZoomAnimation(false);
                    ApplyZoom(true);
                }
                ShowZoomNotice(sameDirection ? _animToScale : current);
                return;
            }

            float target = baseGoal + direction * step;
            if (animate && sameViewport)
                target = direction > 0 ? Math.Min(target, current + step * MAX_PENDING_STEPS)
                    : Math.Max(target, current - step * MAX_PENDING_STEPS);
            target = ClampZoomScale(sourceSize, target, true);
            _lastZoomInputMs = now;

            if (animate && sameViewport)
                StartZoomAnimationToScale(target, 140);
            else
            {
                StopZoomAnimation(false);
                _scale = target;
                SyncZoomStepToScale();
                ApplyZoom(false);
            }
            ShowZoomNotice(target);
        }

        private void ShowZoomNotice(float scale)
            => ShowNotice(SR.F("Overlay.Zoom", "ZOOM {0}%", ZoomPercent(scale)), SnapNoticeKind.Zoom);

        private static string ZoomPercent(float scale)
        {
            double value = scale * 100d;
            return value.ToString(value >= 1d ? "0.##" : "0.#########",
                System.Globalization.CultureInfo.CurrentUICulture);
        }

        public void zoomOff()
        {
            if (!CanChangeZoom) return;
            StopZoomAnimation(false);
            _scale = 1f;
            SyncZoomStepToScale();
            ApplyZoom(false);
            ShowZoomNotice(_scale);
        }

        public void ZoomToPercent(int percent)
        {
            if (!CanChangeZoom) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;
            float target = ClampZoomScale(source.Size, percent / 100f, true);
            _lastZoomInputMs = double.NegativeInfinity;
            if (CanAnimateZoom && ClientSize == CalculateZoomViewport(source.Size, _scale))
                StartZoomAnimationToScale(target, 160);
            else
            {
                StopZoomAnimation(false);
                _scale = target;
                SyncZoomStepToScale();
                ApplyZoom(false);
            }
            ShowZoomNotice(target);
        }

        public void initLocation()
        {
            Location = _originalLocation;
            ShowOverlay(SR.T("Overlay.ResetLocation", "RESET LOCATION"));
        }

        private static float GetPhysicalZoomMinimum(Size source)
            => 1f / Math.Max(1, Math.Max(source.Width, source.Height));

        private static float GetNormalZoomMinimum(Size source)
            => Math.Max(MIN_SCALE, GetPhysicalZoomMinimum(source));

        private static float GetZoomMaximum(Size source)
            => (float)Math.Min(MAX_SCALE, (double)int.MaxValue / Math.Max(1, Math.Max(source.Width, source.Height)));

        private static float ClampZoomScale(Size source, float scale, bool normalMinimum)
        {
            if (float.IsNaN(scale)) scale = 1f;
            return Clamp(scale, normalMinimum ? GetNormalZoomMinimum(source) : GetPhysicalZoomMinimum(source),
                GetZoomMaximum(source));
        }

        // Integer viewport is canonical. Short axes must never round to zero.
        private static Size CalculateZoomViewport(Size source, float scale)
        {
            scale = ClampZoomScale(source, scale, false);
            int Dimension(int pixels)
                => (int)Math.Min(int.MaxValue, Math.Max(1d, Math.Round(pixels * (double)scale)));
            return new Size(Dimension(source.Width), Dimension(source.Height));
        }

        // Manual drag may legitimately go below the ordinary ten-percent
        // floor. Do not resize it from this method: only synchronize state.
        private void SyncZoomScaleFromViewport()
        {
            var source = GetEffectedBaseImage();
            if (source == null) return;
            _scale = ClampZoomScale(source.Size,
                Math.Min((float)ClientSize.Width / source.Width, (float)ClientSize.Height / source.Height),
                false);
            SyncZoomStepToScale();
        }

        private void SetImageAndResetZoom(Bitmap bmp, string sourcePath)
            => SetImageAndResetZoomCore(bmp, sourcePath, 1f);

        private void SetImageAndResetZoomCore(Bitmap bmp, string sourcePath, float initialScale)
        {
            StopZoomAnimation(false);
            AssignMainImage(bmp, sourcePath);
            ResetAnnotations();
            _scale = ClampZoomScale(bmp.Size, initialScale, false);
            SyncZoomStepToScale();
            ApplyZoom(false);
        }

        private bool _pinWindowLocationDuringZoom = true;
        private void ApplyZoom(bool redrawOnly) { ApplyZoom(redrawOnly, false); }
        private void ApplyZoom(bool redrawOnly, bool interactive)
        {
            CancelPendingResizeCommit();
            if (_originalImage == null) return;
            var effectSource = GetEffectedBaseImage();
            if (effectSource == null) return;
            _scale = ClampZoomScale(effectSource.Size, _scale, false);
            SyncZoomStepToScale();
            Size viewport = CalculateZoomViewport(effectSource.Size, _scale);
            Size oldClient = ClientSize;
            Image displaySource = interactive ? (Image)(_originalStill ?? effectSource) : effectSource;

            bool qualityChanged = ((SnapViewportPictureBox)pictureBox1).SetInteractiveScaling(interactive);
            bool imageChanged = !ReferenceEquals(pictureBox1.Image, displaySource);
            if (imageChanged)
            {
                DisposeDisplayImageIfOwned();
                pictureBox1.Image = displaySource;
            }

            // The viewport already has the original aspect ratio to the nearest
            // physical pixel. Stretch fills that exact integer rectangle rather
            // than letting PictureBox.Zoom truncate an axis a second time.
            bool modeChanged = pictureBox1.SizeMode != PictureBoxSizeMode.StretchImage;
            if (modeChanged) pictureBox1.SizeMode = PictureBoxSizeMode.StretchImage;
            bool viewportChanged = oldClient != viewport;
            if (viewportChanged)
            {
                if (!redrawOnly && !_pinWindowLocationDuringZoom)
                {
                    // One native bounds change, not size and then two moves.
                    var outer = SizeFromClientSize(viewport);
                    SetBounds(Left - (viewport.Width - oldClient.Width) / 2,
                        Top - (viewport.Height - oldClient.Height) / 2,
                        outer.Width, outer.Height, BoundsSpecified.All);
                }
                else ClientSize = viewport; // Dock.Fill + ResizeRedraw owns paint.
            }

            // Integer viewport is canonical. Duplicate timer samples must
            // not request another full image paint at the same size.
            if (!viewportChanged && (qualityChanged || imageChanged || modeChanged))
                pictureBox1.Invalidate();
        }

        private static float GetInitialDisplayZoom(Size source, Size workingArea)
        {
            double capByHalfWidth = (workingArea.Width * 0.5) / Math.Max(1d, source.Width);
            double capByHeight = (double)workingArea.Height / Math.Max(1d, source.Height);
            return ClampZoomScale(source, (float)Math.Min(1d, Math.Min(capByHalfWidth, capByHeight)), false);
        }

        // Absolute dimensions and fit are explicit requests, so unlike ordinary
        // zoom steps they can go below 10% to match the requested pixels.
        public void ZoomToWidth(int targetWidthPx)
        {
            if (!CanChangeZoom || targetWidthPx <= 0) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;
            StopZoomAnimation(false);
            _scale = ClampZoomScale(source.Size, (float)targetWidthPx / source.Width, false);
            SyncZoomStepToScale();
            ApplyZoom(false);
            ShowNotice(SR.F("Overlay.Width", "Width {0}px  ({1}%)", ClientSize.Width, ZoomPercent(_scale)), SnapNoticeKind.Zoom);
        }

        public void ZoomToHeight(int targetHeightPx)
        {
            if (!CanChangeZoom || targetHeightPx <= 0) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;
            StopZoomAnimation(false);
            _scale = ClampZoomScale(source.Size, (float)targetHeightPx / source.Height, false);
            SyncZoomStepToScale();
            ApplyZoom(false);
            ShowNotice(SR.F("Overlay.Height", "Height {0}px  ({1}%)", ClientSize.Height, ZoomPercent(_scale)), SnapNoticeKind.Zoom);
        }

        public void ZoomToFitBox(int maxWidthPx, int maxHeightPx)
        {
            if (!CanChangeZoom || maxWidthPx <= 0 || maxHeightPx <= 0) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;
            StopZoomAnimation(false);
            float sw = (float)maxWidthPx / source.Width;
            float sh = (float)maxHeightPx / source.Height;
            _scale = ClampZoomScale(source.Size, Math.Min(sw, sh), false);
            SyncZoomStepToScale();
            ApplyZoom(false);
            ShowNotice(SR.F("Overlay.Fit", "Fit {0}x{1}px  ({2}%)", ClientSize.Width, ClientSize.Height, ZoomPercent(_scale)), SnapNoticeKind.Zoom);
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }

        // Keep the legacy step value derived from the actual nominal scale.
        // Never derive scale back from the rounded step after explicit sizing.
        private void SyncZoomStepToScale()
        {
            if (_originalImage != null)
                _scale = ClampZoomScale(_originalImage.Size, _scale, false);
            _zoomStep = (int)Math.Round((_scale - 1.0f) / STEP_LINEAR);
        }

        private void EnsureAnimTimer()
        {
            if (_zoomAnimTimer != null) return;
            _zoomAnimTimer = new System.Windows.Forms.Timer(components);
            _zoomAnimTimer.Interval = 15; // WM_TIMER is best-effort; monotonic samples skip late frames.
            _zoomAnimTimer.Tick += ZoomAnimTimer_Tick;
        }

        private void StartZoomAnimationToScale(float targetScale, int baseDurationPerStepMs)
        {
            if (!CanChangeZoom) return;
            float newTo = ClampZoomScale(_originalImage.Size, targetScale, false);
            float current = _scale;
            if (Math.Abs(newTo - current) < 0.000001f)
            {
                StopZoomAnimation(false);
                _scale = newTo;
                ApplyZoom(true);
                return;
            }
            EnsureAnimTimer(); // Tickで常に更新される“見かけの現在値”

            // 残距離→ステップ数
            float steps = Math.Abs(newTo - current) / STEP_LINEAR;

            // 距離に対する時間の伸びは sqrt にしてダラダラ化を抑制、さらに絶対上限/下限でクランプ
            int duration = (int)Math.Round(baseDurationPerStepMs * Math.Sqrt(Math.Max(1f, steps)));
            duration = Math.Max(MIN_ANIM_MS, Math.Min(MAX_ANIM_MS, duration));

            _animToScale = newTo;
            _zoomMotion.Retarget(newTo, MonotonicZoomMs, duration);
            _isZoomAnimating = true;
            if (!_zoomAnimTimer.Enabled) _zoomAnimTimer.Start();
        }

        private void StopZoomAnimation(bool finalizeHighQuality)
        {
            if (_zoomAnimTimer != null) _zoomAnimTimer.Stop();
            _isZoomAnimating = false;
            _zoomMotion.Reset();

            // 終了時に高品質で最終描画（確定）
            if (finalizeHighQuality)
            {
                _scale = ClampZoomScale(_originalImage.Size, _animToScale, false);
                SyncZoomStepToScale();
                ApplyZoom(false, false); // 高品質
            }
        }

        // Pointer gestures own the currently displayed coordinate space.
        private void StopZoomForPointerGesture()
        {
            // Keep the actual viewport, including native/DPI constraints.
            // Reapplying the nominal zoom could shift a word/handle hit.
            SuspendZoomAnimation();
        }

        private void SuspendZoomAnimation()
        {
            if (!_isZoomAnimating) return;
            StopZoomAnimation(false);
            if (pictureBox1 is SnapViewportPictureBox viewport && viewport.SetInteractiveScaling(false) &&
                Visible && WindowState != FormWindowState.Minimized && !IsDisposed && !Disposing)
                viewport.Invalidate();
        }

        private void ZoomAnimTimer_Tick(object sender, EventArgs e)
        {
            if (!_isZoomAnimating || !CanChangeZoom)
            {
                SuspendZoomAnimation();
                return;
            }

            float s = _zoomMotion.Sample(_scale, MonotonicZoomMs, out bool complete);
            _scale = ClampZoomScale(_originalImage.Size, s, false);
            if (complete || CalculateZoomViewport(_originalImage.Size, _scale) ==
                CalculateZoomViewport(_originalImage.Size, _animToScale))
            {
                // Commit the final sharp frame once, not an interactive frame
                // followed immediately by another paint of the same size.
                StopZoomAnimation(true);
                return;
            }
            ApplyZoom(false, true);
        }

        #endregion

    }
}
