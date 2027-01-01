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
using Kiritori.Services.Logging;
using Kiritori.Services.Notifications;
using Kiritori.Services.Ocr;
using Windows.UI.Notifications;

namespace Kiritori
{
    public partial class SnapWindow : Form
    {
        #region ===== DnD =====
        public void InitializeResizePreviewPipeline()
        {
            if (_resizeHooksSet) return;

            // Formの標準イベントで“サイズ変更ドラッグ”の開始・終了を拾う
            this.ResizeBegin += SnapWindow_ResizeBegin;
            this.ResizeEnd += SnapWindow_ResizeEnd;
            this.SizeChanged += SnapWindow_SizeChanged;

            _resizeHooksSet = true;
        }

        private void SnapWindow_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Any(IsValidImageFile))
                {
                    e.Effect = DragDropEffects.Copy;
                    return;
                }
            }
            e.Effect = DragDropEffects.None;
        }

        private void SnapWindow_DragDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;

            var img = paths.FirstOrDefault(IsValidImageFile);
            if (string.IsNullOrEmpty(img)) return;

            try
            {
                this.setImageFromPath(img);
            }
            catch (Exception ex)
            {
                MessageBox.Show(SR.T("Text.DragDropFailed", "Failed open image") + ":\n" + ex.Message, "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static bool IsValidImageFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (Directory.Exists(path)) return false;
            if (!File.Exists(path)) return false;
            return ImageFileSupport.IsSupportedImagePath(path);
        }

 // ====== イベント ======
        private void SnapWindow_ResizeBegin(object sender, EventArgs e)
        {
            BeginResizePreview();
        }

        private void SnapWindow_SizeChanged(object sender, EventArgs e)
        {
            if (!_isResizeInteractive || _originalImage == null || _runtimeResourcesDisposed) return;

            // Dock=Fill normally already follows the client; only correct a
            // genuinely different size. Do not schedule any high-quality
            // commit while either a native or manual resize is in progress.
            if (pictureBox1.Size != ClientSize)
                pictureBox1.Size = ClientSize;
        }

        private void SnapWindow_ResizeEnd(object sender, EventArgs e)
        {
            // A custom edge drag is finalized by MouseUp/capture loss, not by
            // an incidental native size notification.
            if (!_isResizing) FinishResizePreview();
        }

        private void FinishResizePreview()
        {
            if (!_isResizeInteractive) return;
            _isResizeInteractive = false;
            ReleaseResizePreviewCache(restoreSource: true);
            if (_originalImage == null || _runtimeResourcesDisposed || IsDisposed || Disposing) return;
            if (_hasCompletedInitialShow && (!Visible || WindowState == FormWindowState.Minimized))
            {
                ((SnapViewportPictureBox)pictureBox1).SetInteractiveScaling(false);
                return; // no hidden full-size commit; restore uses normal HQ paint
            }

            // One final exact-size viewport render. Update keyboard zoom from
            // the actual (possibly non-proportional or very small) viewport.
            SyncZoomScaleFromViewport();
            if (!TryQueueLargeResizeCommit()) RefreshFromOriginalHiQ();
        }

        private void BeginResizePreview()
        {
            if (_isResizeInteractive || _originalImage == null || _runtimeResourcesDisposed) return;
            CancelPendingResizeCommit();
            StopZoomAnimation(false);
            var effectSource = GetEffectedBaseImage();
            if (effectSource == null) return;

            // Normal captured/loaded/effected bitmaps are already static.
            // Avoid a duplicate full-resolution allocation on mouse-down.
            Image previewSource = effectSource;
            if (ImageAnimator.CanAnimate(effectSource))
            {
                EnsureOriginalStill();
                previewSource = _originalStill ?? effectSource;
            }

            _isResizeInteractive = true;
            ((SnapViewportPictureBox)pictureBox1).SetInteractiveScaling(true);
            if (pictureBox1.SizeMode != PictureBoxSizeMode.StretchImage)
                pictureBox1.SizeMode = PictureBoxSizeMode.StretchImage;
            if (!ReferenceEquals(pictureBox1.Image, previewSource))
            {
                var prev = pictureBox1.Image;
                pictureBox1.Image = previewSource;
                if (prev != null &&
                    !ReferenceEquals(prev, _originalImage) &&
                    !ReferenceEquals(prev, main_image) &&
                    !ReferenceEquals(prev, _originalStill) &&
                    !ReferenceEquals(prev, _processedImageCache))
                {
                    try { prev.Dispose(); } catch { }
                }
            }
            PrepareResizePreviewCache(previewSource as Bitmap);
            pictureBox1.Invalidate();
        }

        // Size changes only the destination rectangle. For a large source,
        // prepare a bounded premultiplied preview once, and keep the ordinary
        // PictureBox/GDI+ paint and clip paths for every frame. This never
        // replaces the original/effected image used by OCR/copy/export.
        private const long ResizePreviewPixelLimit = 1024L * 1024;
        private Bitmap _resizePreviewCache;
        private Bitmap _resizePreviewSource;
        private bool _resizePreviewIncludesAnnotations;
        private bool HasCompositedResizePreview => _resizePreviewIncludesAnnotations &&
            _resizePreviewCache != null && ReferenceEquals(pictureBox1.Image, _resizePreviewCache);

        private void PrepareResizePreviewCache(Bitmap source)
        {
            ReleaseResizePreviewCache(restoreSource: true);
            if (source == null || _annotationMode || _annotationDragging || _annotationPreview != null ||
                ImageAnimator.CanAnimate(source) || (long)source.Width * source.Height <= 2 * ResizePreviewPixelLimit ||
                (long)source.Width * source.Height > 16L * 1024 * 1024) return;

            Bitmap composed = null, preview = null;
            try
            {
                // A low-resolution raw cache with a separate mask could leak
                // edge pixels through its sampling kernel. Bake committed
                // annotations first, using the exact export composition. The
                // normal annotation paint path is suppressed only while this
                // already-annotated preview is actually displayed.
                bool includesAnnotations = _annotations.Count != 0;
                if (includesAnnotations) composed = CloneCurrentBitmapWithAnnotations(source);
                var input = composed ?? source;
                double scale = Math.Sqrt(ResizePreviewPixelLimit / ((double)input.Width * input.Height));
                int width = Math.Max(1, (int)Math.Floor(input.Width * scale));
                int height = Math.Max(1, (int)Math.Floor(input.Height * scale));
                // Extreme one-pixel slivers can exceed the area cap when the
                // short dimension is clamped up to one.
                if ((long)width * height > ResizePreviewPixelLimit)
                {
                    if (width >= height) width = Math.Max(1, (int)(ResizePreviewPixelLimit / height));
                    else height = Math.Max(1, (int)(ResizePreviewPixelLimit / width));
                }
                preview = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                using (var graphics = Graphics.FromImage(preview))
                using (var edges = new ImageAttributes())
                {
                    edges.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.CompositingQuality = CompositingQuality.HighSpeed;
                    // Same fast sampler as the large interactive viewport.
                    // Do not stall mouse-down with a second HQ resample.
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    graphics.DrawImage(input, new Rectangle(0, 0, width, height),
                        0, 0, input.Width, input.Height, GraphicsUnit.Pixel, edges);
                }
                _resizePreviewSource = source;
                _resizePreviewIncludesAnnotations = includesAnnotations;
                _resizePreviewCache = preview;
                preview = null;
                pictureBox1.Image = _resizePreviewCache;
            }
            catch (Exception ex) when (ex is OutOfMemoryException || ex is ArgumentException ||
                ex is System.Runtime.InteropServices.ExternalException)
            {
                ReleaseResizePreviewCache(restoreSource: true);
                Log.Warn("Resize preview cache unavailable; using the original display.", "SnapWindow");
            }
            finally
            {
                preview?.Dispose();
                composed?.Dispose();
            }
        }

        private void ReleaseResizePreviewCache(bool restoreSource)
        {
            var preview = _resizePreviewCache;
            var source = _resizePreviewSource;
            _resizePreviewCache = null;
            _resizePreviewSource = null;
            _resizePreviewIncludesAnnotations = false;
            if (preview == null) return;

            // Detach before disposal. Do not reassign after an image was
            // replaced by another operation or the window was disposed.
            if (pictureBox1 != null && !pictureBox1.IsDisposed && ReferenceEquals(pictureBox1.Image, preview))
                pictureBox1.Image = restoreSource ? source : null;
            preview.Dispose();
        }
        private void EnsureOriginalStill()
        {
            if (_originalImage == null) return;

            var effectSource = GetEffectedBaseImage();
            if (_originalStill != null &&
                _originalStill.Width  == effectSource.Width &&
                _originalStill.Height == effectSource.Height)
            {
                return; // 既に最新
            }

            ReleaseOriginalStill();

            _originalStill = new Bitmap(effectSource.Width, effectSource.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(_originalStill))
            {
                // ただのピクセルに落とす（アニメ情報を持ち込まない）
                g.CompositingMode    = CompositingMode.SourceCopy;
                g.CompositingQuality = CompositingQuality.HighSpeed;
                g.InterpolationMode  = InterpolationMode.NearestNeighbor;
                g.SmoothingMode      = SmoothingMode.None;
                g.PixelOffsetMode    = PixelOffsetMode.HighSpeed;
                g.DrawImageUnscaled(effectSource, 0, 0);
            }
        }
        #endregion

    }
}
