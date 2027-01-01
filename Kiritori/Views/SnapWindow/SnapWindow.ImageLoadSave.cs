using Kiritori.Helpers;
using Kiritori.Services.Notifications;
using Kiritori.Services.Ocr;
using Kiritori.Services.Logging;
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
using System.Threading.Tasks;
using System.Windows.Forms;
using CommunityToolkit.WinUI.Notifications;
using Windows.UI.Notifications;

namespace Kiritori
{
    public partial class SnapWindow : Form
    {
        #region ===== 画像キャプチャ / ロード・セーブ / 適用 =====
        public void CaptureFromBitmap(Bitmap source, Rectangle crop, Point desiredScreenPos, LoadMethod loadMethod = LoadMethod.Capture)
        {
            Rectangle safe = Rectangle.Intersect(crop, new Rectangle(0, 0, source.Width, source.Height));
            if (safe.Width <= 0 || safe.Height <= 0) return;

            Bitmap cropped = source.Clone(safe, source.PixelFormat);

            this.StartPosition = FormStartPosition.Manual;
            // Move before showing so initial per-monitor DPI is the target DPI.
            this.Location = desiredScreenPos;
            SetLoadMethod(loadMethod);
            ApplyBitmap(cropped);
            AlignClientTopLeftToScreen(desiredScreenPos);
            // Reassert the physical crop after the first native Show/DPI update.
            ApplyZoom(redrawOnly: true);
            AlignClientTopLeftToScreen(desiredScreenPos);
            _originalLocation = Location;
        }

        private void ApplyBitmap(Bitmap bmp)
        {
            SetImageAndResetZoom(bmp, null);

            date = DateTime.Now;
            this.Text = date.ToString("yyyyMMdd-HHmmss") + ".png";
            this.TopMost = this.AlwaysOnTop;
            this.Opacity = this.WindowOpacityPercent;

            this.setThumbnail(bmp);
            if (!SuppressHistory) ma.setHistory(this);
            ShowOverlay("Kiritori");
            SchedulePostCaptureActionIfNeeded();
        }

        public void openImage() => this.ma.openImage();
        public void openClipboard() => this.ma.pasteFromClipboard();

        public void saveImage() => SaveCurrentImage(dialog => dialog.ShowDialog());

        private void SaveCurrentImage(Func<SaveFileDialog, DialogResult> showDialog)
        {
            try
            {
                // Snapshot before a modal dialog can release capture, cancel a
                // gesture or allow another edit. Never silently switch to raw.
                using (var imageToSave = GetCurrentBitmapClone())
                {
                    if (imageToSave == null) return;
                    string ValidationMessage(ImageOutputFormat format, ImageOutputFormatError error)
                    {
                        if (error == ImageOutputFormatError.ExtensionMismatch)
                            return SR.F("FileDialog.SaveFormatMismatch",
                                "The selected file type requires {0}. Change the filename extension or select the matching file type.",
                                AtomicImageOutput.FormatExtensions(format));
                        return SR.T("FileDialog.SaveFormatUnsupported", "Choose a PNG, JPEG or BMP image (.png, .jpg, .jpeg or .bmp).");
                    }

                    using (var sfd = new SaveFileDialog
                    {
                        // Default to an explicit PNG name, retaining the directory
                        // and dotted base name. The native type selector can replace
                        // this known extension when choosing another file type.
                        FileName = Path.ChangeExtension(this.Text, ".png") ?? string.Empty,
                        Filter = SR.T("FileDialog.SaveImageFilter",
                            "PNG image (*.png)|*.png|JPEG image (white background for transparency) (*.jpg;*.jpeg)|*.jpg;*.jpeg|BMP image (white background for transparency) (*.bmp)|*.bmp"),
                        FilterIndex = AtomicImageOutput.PngFilterIndex,
                        DefaultExt = "png",
                        AddExtension = true,
                        Title = SR.T("FileDialog.SaveImage", "Select a path to save the image"),
                        RestoreDirectory = true,
                        OverwritePrompt = true,
                        CheckPathExists = true,
                        ValidateNames = true
                    })
                    {
                        string overwriteApprovedPath = null;
                        sfd.FileOk += (_, e) =>
                        {
                            overwriteApprovedPath = null;
                            if (!AtomicImageOutput.TryResolveDialogFormat(sfd.FileName, sfd.FilterIndex,
                                out var chosen, out var reason))
                            {
                                e.Cancel = true;
                                MessageBox.Show(this, ValidationMessage(chosen, reason), sfd.Title,
                                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                                return;
                            }
                            // Bind native overwrite approval to the selected path.
                            // If another file appears after FileOk (or a callback never
                            // raised FileOk), the atomic no-overwrite path fails safely.
                            if (File.Exists(sfd.FileName))
                                overwriteApprovedPath = Path.GetFullPath(sfd.FileName);
                        };
                        if (showDialog(sfd) != DialogResult.OK) return;
                        // Revalidate at the output boundary even if an injected
                        // dialog implementation did not raise FileOk.
                        if (!AtomicImageOutput.TryResolveDialogFormat(sfd.FileName, sfd.FilterIndex,
                            out var format, out var error))
                        {
                            Log.Debug("Image save format rejected: " + error, "SnapWindow");
                            if (!IsDisposed && !Disposing) ShowNotice(ValidationMessage(format, error), SnapNoticeKind.Warning);
                            return;
                        }
                        string outputPath = Path.GetFullPath(sfd.FileName);
                        bool overwrite = string.Equals(overwriteApprovedPath, outputPath,
                            StringComparison.OrdinalIgnoreCase);
                        AtomicImageOutput.Save(imageToSave, outputPath, format, overwrite);
                        Log.Info("Image saved: " + sfd.FileName, "SnapWindow");
                        ShowNotice(SR.T("Overlay.Saved", "SAVED"), SnapNoticeKind.Success);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Image save failed: " + ex.Message, "SnapWindow");
                if (!IsDisposed && !Disposing) ShowNotice(SR.T("Overlay.SaveFailed", "SAVE FAILED"), SnapNoticeKind.Warning);
            }
        }

        public void loadImage()
        {
            try
            {
                using (var ofd = new OpenFileDialog
                {
                    Title = SR.T("FileDialog.OpenImage", "Open image"),
                    Filter = SR.T("FileDialog.OpenImageFilter", "Image files|*.png;*.PNG;*.jpg;*.JPG;*.jpeg;*.JPEG;*.gif;*.GIF;*.bmp;*.BMP|All files|*.*"),
                    FilterIndex = 1,
                    ValidateNames = true,
                    RestoreDirectory = true
                })
                {
                    try
                    {
                        if (ofd.ShowDialog() != DialogResult.OK) return;
                        Log.Info("Image loaded: " + ofd.FileName, "SnapWindow");

                        var bmp = LoadBitmapClone(ofd.FileName);
                        SetLoadMethod(LoadMethod.Path);
                        ApplyImage(bmp, ofd.FileName, addHistory: !SuppressHistory, showOverlay: true);
                    }
                    catch (Exception ex)
                    {
                        Log.Debug("Image load failed: " + ex.Message, "SnapWindow");
                        throw;
                    }
                }
            }
            catch
            {
                // 必要なら通知
            }
        }

        public void setImageFromPath(string fname)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(fname) || !File.Exists(fname)) return;
                SetLoadMethod(LoadMethod.Path);

                var bmp = LoadBitmapClone(fname);
                ApplyImage(bmp, fname, addHistory: !SuppressHistory, showOverlay: true);
            }
            catch
            {
                // 無視
            }
        }

        public void setImageFromBMP(Bitmap bmp, LoadMethod method = LoadMethod.History)
        {
            if (bmp == null) return;
            ApplyImageClone(bmp, method, addHistory: false, showOverlay: false);
        }

        internal void SetImageFromClipboard(Image image)
        {
            Text = $"{DateTime.Now:yyyyMMdd_HHmmssfff}_clip.png";
            ApplyImageClone(image, LoadMethod.Clipboard, addHistory: !SuppressHistory, showOverlay: true);
        }

        private void ApplyImageClone(Image image, LoadMethod method, bool addHistory, bool showOverlay)
        {
            var clone = new Bitmap(image);
            try
            {
                SetLoadMethod(method);
                ApplyImage(clone, titlePath: null, addHistory: addHistory, showOverlay: showOverlay);
            }
            catch
            {
                if (!ReferenceEquals(main_image, clone)) clone.Dispose();
                throw;
            }
        }

        private void ApplyImage(Bitmap bmp, string titlePath, bool addHistory, bool showOverlay)
        {
            var wa = Screen.FromControl(this).WorkingArea;
            // Compute the final viewport before assigning the image. Avoid an
            // intermediate full-size window, then center the resulting viewport.
            float initialScale = GetInitialDisplayZoom(bmp.Size, wa.Size);
            SetImageAndResetZoomCore(bmp, titlePath, initialScale);

            if (!string.IsNullOrEmpty(titlePath))
                Text = titlePath;

            TopMost = AlwaysOnTop;
            Opacity = WindowOpacityPercent;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(wa.Left + (wa.Width - Width) / 2,
                wa.Top + (wa.Height - Height) / 2);
            // A monitor change must not alter the original pixel-derived size.
            ApplyZoom(redrawOnly: true);
            _originalLocation = Location;

            setThumbnail(bmp);
            if (addHistory) ma.setHistory(this);
            if (showOverlay) ShowNotice(SR.T("Overlay.Loaded", "LOADED"), SnapNoticeKind.Success);
        }

        private static Bitmap LoadBitmapClone(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var img = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false))
            {
                return new Bitmap(img);
            }
        }

        private void setThumbnail(Bitmap bmp)
        {
            DisposeBitmap(ref thumbnail_image);
            if (bmp == null || bmp.Width <= THUMB_WIDTH) return;

            int resizeWidth = THUMB_WIDTH;
            int resizeHeight = Math.Max(1, (int)(bmp.Height * ((double)resizeWidth / bmp.Width)));
            Bitmap resizeBmp = new Bitmap(resizeWidth, resizeHeight);
            using (Graphics g = Graphics.FromImage(resizeBmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, 0, 0, resizeWidth, resizeHeight);
            }
            this.thumbnail_image = resizeBmp;
        }

        public void AlignClientTopLeftToScreen(Point targetScreenPoint)
        {
            if (!this.IsHandleCreated) this.CreateControl();
            if (!this.Visible) this.Show();

            Views.LiveCapture.WindowAligner.AlignClientTopLeftPhysical(this, targetScreenPoint);
        }
        private void RefreshFromOriginalHiQ()
        {
            CancelPendingResizeCommit();
            if (_originalImage == null || IsDisposed || Disposing) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;

            ((SnapViewportPictureBox)pictureBox1).SetInteractiveScaling(false);
            if (pictureBox1.ClientSize != ClientSize) pictureBox1.Size = ClientSize;
            int vw = Math.Max(1, pictureBox1.ClientSize.Width);
            int vh = Math.Max(1, pictureBox1.ClientSize.Height);
            var targetSize = new Size(vw, vh);

            // A committed 4K-sized viewport is cheap enough to sample once;
            // never allocate an unbounded second full-size bitmap for very
            // large multi-monitor drags. Direct display has identical geometry.
            bool useSource = source.Size == targetSize && !ImageAnimator.CanAnimate(source);
            Bitmap rendered = useSource ? null : RenderExactViewport(source, targetSize);
            DisposeDisplayImageIfOwned();
            pictureBox1.SizeMode = rendered != null || useSource ? PictureBoxSizeMode.Normal : PictureBoxSizeMode.StretchImage;
            pictureBox1.Image = rendered ?? source;
            pictureBox1.Invalidate();
            Log.Debug($"Resize viewport committed: {vw}x{vh}, resampled={rendered != null}", "SnapWindow");
        }


        private static Bitmap RenderExactViewport(Bitmap source, Size targetSize)
        {
            const long maxHiQPixels = 16L * 1024 * 1024;
            int vw = targetSize.Width, vh = targetSize.Height;
            Bitmap rendered = null;

            if ((long)vw * vh <= maxHiQPixels)
            {
                try
                {
                    rendered = new Bitmap(vw, vh, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(rendered))
                    using (var edges = new ImageAttributes())
                    {
                        // Preserve true source alpha and mirror sampling at the
                        // boundary instead of interpolating against transparent black.
                        edges.SetWrapMode(WrapMode.TileFlipXY);
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.CompositingQuality = CompositingQuality.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(source, new Rectangle(0, 0, vw, vh),
                            0, 0, source.Width, source.Height, GraphicsUnit.Pixel, edges);
                    }
                }
                catch (OutOfMemoryException)
                {
                    rendered?.Dispose();
                    rendered = null;
                    Log.Warn("Resize resample unavailable; displaying original at viewport size.", "SnapWindow");
                }
                catch (ArgumentException)
                {
                    rendered?.Dispose();
                    rendered = null;
                    Log.Warn("Resize resample failed; displaying original at viewport size.", "SnapWindow");
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    rendered?.Dispose();
                    rendered = null;
                    Log.Warn("Resize resample failed; displaying original at viewport size.", "SnapWindow");
                }
                catch
                {
                    rendered?.Dispose();
                    throw;
                }
            }

            return rendered;
        }

        // A single worker per window. A rapid second drag replaces the pending
        // request; only the latest still-current source/size may install pixels.
        // The worker sees a private bitmap clone, never the live UI image.
        private long _resizeCommitGeneration;
        private bool _resizeCommitRunning, _resizeCommitPending, _resizeCommitPreview;
        private Bitmap _resizeCommitSource;
        private Size _resizeCommitSize;

        private void CancelPendingResizeCommit()
        {
            ++_resizeCommitGeneration;
            _resizeCommitPending = false;
            _resizeCommitSource = null;
            if (_resizeCommitPreview)
            {
                _resizeCommitPreview = false;
                if (!_runtimeResourcesDisposed && !IsDisposed && !Disposing &&
                    !_isResizing && !_isResizeInteractive && !_isZoomAnimating &&
                    pictureBox1 is SnapViewportPictureBox viewport && viewport.SetInteractiveScaling(false))
                    viewport.Invalidate();
            }
        }

        private void SuspendHiddenViewportWork()
        {
            SuspendZoomAnimation();
            CancelPendingResizeCommit();
            if (_isResizing) FinishMouseResize(releaseCapture: true);
            else if (_isResizeInteractive) FinishResizePreview();
            if (pictureBox1 is SnapViewportPictureBox viewport)
            {
                ReleaseResizePreviewCache(restoreSource: true);
                if (!_isResizeInteractive) viewport.SetInteractiveScaling(false);
            }
        }

        private bool TryQueueLargeResizeCommit()
        {
            var source = GetEffectedBaseImage();
            var size = pictureBox1.ClientSize;
            if (source == null || ImageAnimator.CanAnimate(source) || source.Size == size ||
                (long)source.Width * source.Height < 2L * 1024 * 1024 ||
                (long)source.Width * source.Height > 16L * 1024 * 1024 ||
                !ReferenceEquals(pictureBox1.Image, source) ||
                (long)size.Width * size.Height < 512L * 1024 ||
                (long)size.Width * size.Height > 16L * 1024 * 1024 ||
                !Visible || WindowState == FormWindowState.Minimized || !IsHandleCreated ||
                !(System.Threading.SynchronizationContext.Current is WindowsFormsSynchronizationContext))
                return false;

            CancelPendingResizeCommit();
            _resizeCommitSource = source;
            _resizeCommitSize = size;
            _resizeCommitPending = true;
            _resizeCommitPreview = true;
            ((SnapViewportPictureBox)pictureBox1).SetInteractiveScaling(true);
            // Keep the already displayed low-cost preview at the exact same
            // viewport until the final bicubic bitmap is available.
            if (!_resizeCommitRunning) RunPendingResizeCommit();
            return true;
        }

        private async void RunPendingResizeCommit()
        {
            if (_resizeCommitRunning || !_resizeCommitPending || _runtimeResourcesDisposed ||
                IsDisposed || Disposing) return;
            var generation = _resizeCommitGeneration;
            var source = _resizeCommitSource;
            var size = _resizeCommitSize;
            _resizeCommitPending = false;
            _resizeCommitSource = null;
            _resizeCommitRunning = true;
            Bitmap rendered = null;
            try
            {
                // Clone on the UI thread before anything can replace/dispose
                // the effect cache. The expensive resampling runs off it.
                Bitmap snapshot = source.Clone(new Rectangle(Point.Empty, source.Size), source.PixelFormat);
                Task<Bitmap> work;
                try
                {
                    var ownedSnapshot = snapshot;
                    work = Task.Run(() =>
                    {
                        using (ownedSnapshot) return RenderExactViewport(ownedSnapshot, size);
                    });
                    snapshot = null; // successfully scheduled; worker owns it
                }
                finally { snapshot?.Dispose(); }
                rendered = await work;
            }
            catch (Exception ex)
            {
                Log.Warn("Resize worker failed; displaying original at viewport size: " + ex.GetType().Name, "SnapWindow");
            }
            finally
            {
                try
                {
                    if (generation == _resizeCommitGeneration && !_runtimeResourcesDisposed &&
                        !IsDisposed && !Disposing && Visible && WindowState != FormWindowState.Minimized &&
                        !_isResizing && !_isResizeInteractive && !_isZoomAnimating &&
                        pictureBox1.ClientSize == size && ReferenceEquals(GetEffectedBaseImage(), source) &&
                        ReferenceEquals(pictureBox1.Image, source))
                    {
                        _resizeCommitPreview = false;
                        ((SnapViewportPictureBox)pictureBox1).SetInteractiveScaling(false);
                        if (rendered != null)
                        {
                            pictureBox1.Image = rendered;
                            rendered = null;
                            pictureBox1.SizeMode = PictureBoxSizeMode.Normal;
                        }
                        pictureBox1.Invalidate();
                    }
                }
                catch (Exception ex)
                {
                    // Never escape an async-void continuation on the UI
                    // thread. The original display is still a safe fallback.
                    Log.Warn("Resize commit failed: " + ex.GetType().Name, "SnapWindow");
                    if (pictureBox1 != null && ReferenceEquals(pictureBox1.Image, rendered))
                        rendered = null; // the control took ownership
                }
                finally
                {
                    if (generation == _resizeCommitGeneration && _resizeCommitPreview)
                        CancelPendingResizeCommit();
                    rendered?.Dispose();
                    _resizeCommitRunning = false;
                    if (_resizeCommitPending) RunPendingResizeCommit();
                }
            }
        }
        #endregion

    }
}
