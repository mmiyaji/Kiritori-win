using Kiritori.Helpers;
using Kiritori.Services.Logging;
using Kiritori.Services.Ocr;
using System;
using System.IO;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class SnapWindow
    {
        private bool _postCaptureActionScheduled = false;

        private CapturePostActionPreset GetCapturePostActionPreset()
        {
            var raw = Properties.Settings.Default.CapturePostActionPreset;
            CapturePostActionPreset preset;
            if (Enum.TryParse(raw, true, out preset))
                return preset;
            return CapturePostActionPreset.None;
        }

        internal void SchedulePostCaptureActionIfNeeded()
        {
            if (_postCaptureActionScheduled) return;
            if (CurrentLoadMethod != LoadMethod.Capture) return;

            var preset = GetCapturePostActionPreset();
            if (preset == CapturePostActionPreset.None) return;

            _postCaptureActionScheduled = true;

            if (IsHandleCreated && Visible)
            {
                BeginInvoke((Action)(() => _ = ExecutePostCaptureActionAsync(preset)));
                return;
            }

            EventHandler shown = null;
            shown = (s, e) =>
            {
                this.Shown -= shown;
                if (IsDisposed) return;
                BeginInvoke((Action)(() => _ = ExecutePostCaptureActionAsync(preset)));
            };
            this.Shown += shown;
        }

        private async System.Threading.Tasks.Task ExecutePostCaptureActionAsync(CapturePostActionPreset preset)
        {
            if (IsDisposed) return;

            switch (preset)
            {
                case CapturePostActionPreset.CopyImage:
                    CopyCurrentImageToClipboard(showOverlay: true);
                    break;
                case CapturePostActionPreset.RunOcr:
                    await RunPostCaptureOcrAsync(closeAfterSuccess: false);
                    break;
                case CapturePostActionPreset.CopyImageAndClose:
                    if (CopyCurrentImageToClipboard(showOverlay: true) && !IsDisposed)
                        Close();
                    break;
                case CapturePostActionPreset.RunOcrAndClose:
                    await RunPostCaptureOcrAsync(closeAfterSuccess: true);
                    break;
                case CapturePostActionPreset.SaveImage:
                    SavePostCaptureImage(showOverlay: true);
                    break;
                case CapturePostActionPreset.SaveImageAndClose:
                    if (SavePostCaptureImage(showOverlay: true) && !IsDisposed)
                        Close();
                    break;
                case CapturePostActionPreset.SaveImageAndCopy:
                    if (SavePostCaptureImage(showOverlay: true))
                        CopyCurrentImageToClipboard(showOverlay: true);
                    break;
                case CapturePostActionPreset.SaveImageAndRunOcr:
                    if (SavePostCaptureImage(showOverlay: true))
                        await RunPostCaptureOcrAsync(closeAfterSuccess: false);
                    break;
            }
        }

        private bool SavePostCaptureImage(bool showOverlay)
        {
            try
            {
                using (var imageToSave = GetCurrentBitmapClone())
                {
                    if (imageToSave == null) return false;
                    var path = ResolvePostCaptureSavePath();
                    AtomicImageOutput.SavePng(imageToSave, path, overwrite: false);
                    if (showOverlay) ShowNotice(SR.T("Overlay.Saved", "SAVED"), SnapNoticeKind.Success);
                    Log.Info("Post-capture image saved: " + path, "SnapWindow");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Post-capture save failed: " + ex.Message, "SnapWindow");
                if (showOverlay && !IsDisposed && !Disposing) ShowNotice(SR.T("Overlay.SaveFailed", "SAVE FAILED"), SnapNoticeKind.Warning);
                return false;
            }
        }

        private string ResolvePostCaptureSavePath()
        {
            var folder = Properties.Settings.Default.CapturePostActionSaveFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                folder = string.IsNullOrWhiteSpace(pictures)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Kiritori")
                    : Path.Combine(pictures, "Kiritori");
            }

            Directory.CreateDirectory(folder);

            var baseName = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var path = Path.Combine(folder, baseName + ".png");
            int suffix = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(folder, baseName + "-" + suffix.ToString("00") + ".png");
                suffix++;
            }

            return path;
        }

        internal bool CopyCurrentImageToClipboard(bool showOverlay)
        {
            try
            {
                using (var copy = GetCurrentBitmapClone())
                {
                    if (copy == null) return false;
                    Clipboard.SetImage(copy);
                    if (showOverlay) ShowNotice(SR.T("Overlay.Copied", "COPIED"), SnapNoticeKind.Success);
                    Log.Info("Annotated image copied to clipboard", "SnapWindow");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Clipboard copy failed: " + ex.Message, "SnapWindow");
                if (showOverlay && !IsDisposed && !Disposing) ShowNotice(SR.T("Overlay.CopyFailed", "COPY FAILED"), SnapNoticeKind.Warning);
                return false;
            }
        }

        internal bool CopyOriginalImageToClipboard(bool showOverlay)
        {
            if (!CanOutputAnnotationGesture(allowInlineCommit: false)) return false;
            try
            {
                var source = main_image ?? _originalImage as System.Drawing.Bitmap;
                if (source == null) return false;
                using (var copy = new System.Drawing.Bitmap(source))
                {
                    Clipboard.SetImage(copy);
                    if (showOverlay) ShowNotice(SR.T("Overlay.OriginalCopied", "ORIGINAL COPIED"), SnapNoticeKind.Success);
                    Log.Info("Original image copied to clipboard", "SnapWindow");
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Debug("Original clipboard copy failed: " + ex.Message, "SnapWindow");
                if (showOverlay && !IsDisposed && !Disposing) ShowNotice(SR.T("Overlay.CopyFailed", "COPY FAILED"), SnapNoticeKind.Warning);
                return false;
            }
        }

        private async System.Threading.Tasks.Task<bool> RunPostCaptureOcrAsync(bool closeAfterSuccess)
        {
            if (_ocrBusy || _textRecognitionRunning || !CanOutputAnnotationGesture()) return false;

            System.Drawing.Bitmap captured;
            try { captured = GetCurrentBitmapClone(); }
            catch (Exception ex)
            {
                Log.Debug("OCR image preparation failed: " + ex.Message, "SnapWindow");
                if (!IsDisposed && !Disposing) ShowNotice(SR.T("Overlay.OcrFailed", "OCR FAILED"), SnapNoticeKind.Warning);
                return false;
            }
            using (var ocrCopy = captured)
            {
                if (ocrCopy == null)
                {
                    ShowNotice(SR.T("Overlay.NoOcrImage", "NO IMAGE FOR OCR"), SnapNoticeKind.Warning);
                    return false;
                }

                _ocrBusy = true;
                try
                {
                    var text = await OcrFacade.RunAsync(
                        ocrCopy,
                        copyToClipboard: false,
                        preprocess: true);

                    if (!string.IsNullOrEmpty(text))
                    {
                        try
                        {
                            await OcrFacade.CopyTextToClipboardAsync(text);
                        }
                        catch (Exception ex)
                        {
                            Log.Debug("OCR clipboard copy failed: " + ex.Message, "SnapWindow");
                            ShowNotice(SR.T("Overlay.CopyFailed", "COPY FAILED"), SnapNoticeKind.Warning);
                            return false;
                        }
                        ShowNotice(SR.T("Overlay.OcrCopied", "OCR RESULT COPIED"), SnapNoticeKind.Success);
                        if (Properties.Settings.Default.ShowNotificationOnOcr)
                            ShowOcrToast(text);
                        if (closeAfterSuccess && !IsDisposed)
                            Close();
                        return true;
                    }

                    ShowNotice(SR.T("Overlay.OcrNotDetected", "OCR NOT DETECTED"), SnapNoticeKind.Warning);
                    return false;
                }
                catch (Exception ex)
                {
                    Log.Debug("RunPostCaptureOcrAsync error: " + ex.Message, "SnapWindow");
                    ShowNotice(SR.T("Overlay.OcrFailed", "OCR FAILED"), SnapNoticeKind.Warning);
                    return false;
                }
                finally
                {
                    _ocrBusy = false;
                }
            }
        }
    }
}
