using Kiritori.Helpers;
using Kiritori.Services.Ocr;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class SnapWindow
    {
        private bool _textSelectionActive;
        private bool _textRecognitionRunning;
        private int _textSelectionGeneration;
        private OcrSelectionDocument _textSelection;
        private int _textAnchor = -1, _textEnd = -1;
        private bool _textSelecting;
        private ToolStripMenuItem _textSelectionMenu, _copySelectedTextMenu, _selectAllTextMenu, _exitTextSelectionMenu;
        private ContextMenuStrip _textSelectionContextMenu;

        private void InitializeTextSelection()
        {
            _textSelectionMenu = new ToolStripMenuItem { Name = "textSelectionMenu", Tag = "loc:TextSelection.Enter" };
            _textSelectionMenu.Click += (_, __) => ToggleTextSelection();
            // Direct, discoverable entry rather than a deeply nested OCR command.
            rightContextMenuStrip.Items.Insert(1, _textSelectionMenu);
            rightContextMenuStrip.Opening += (_, __) => RefreshTextSelectionMenu();

            // A separate menu, not a partially hidden normal menu. Text mode
            // can never expose image actions or nested global settings.
            _textSelectionContextMenu = new TextSelectionContextMenuStrip(components, this)
            {
                Name = "textSelectionContextMenu"
            };
            _copySelectedTextMenu = new ToolStripMenuItem { Name = "copySelectedTextMenu", Tag = "loc:TextSelection.Copy", ShortcutKeyDisplayString = "Ctrl+C" };
            _selectAllTextMenu = new ToolStripMenuItem { Name = "selectAllTextMenu", Tag = "loc:TextSelection.SelectAll", ShortcutKeyDisplayString = "Ctrl+A" };
            _exitTextSelectionMenu = new ToolStripMenuItem { Name = "exitTextSelectionMenu", Tag = "loc:TextSelection.Exit", ShortcutKeyDisplayString = "Esc" };
            _copySelectedTextMenu.Click += (_, __) => CopySelectedText();
            _selectAllTextMenu.Click += (_, __) => SelectAllText();
            _exitTextSelectionMenu.Click += (_, __) => EndTextSelection();
            _textSelectionContextMenu.Items.AddRange(new ToolStripItem[] {
                _copySelectedTextMenu, _selectAllTextMenu, new ToolStripSeparator(), _exitTextSelectionMenu
            });
            UiFont.Bind(_textSelectionContextMenu, 10f);
            _textSelectionContextMenu.Opening += (_, e) =>
            {
                e.Cancel = !_textSelectionActive;
                RefreshTextSelectionMenu();
                ResetHoverAction();
            };
            _textSelectionContextMenu.Closed += (_, __) => ResetHoverAction();
            pictureBox1.MouseDoubleClick += TextSelectionDoubleClick;
            VisibleChanged += (_, __) => { if (!Visible) EndTextSelection(); };
            Resize += (_, __) => { if (WindowState == FormWindowState.Minimized) EndTextSelection(); };
            RefreshTextSelectionMenu();
        }

        private void RefreshTextSelectionMenu()
        {
            if (_textSelectionMenu == null) return;
            _textSelectionMenu.Text = SR.T("TextSelection.Enter", "Select text");
            _textSelectionMenu.Enabled = !_textSelectionActive && CanStartTextSelection;
            _copySelectedTextMenu.Text = SR.T("TextSelection.Copy", "Copy selected text");
            _copySelectedTextMenu.Enabled = HasSelectedText;
            _selectAllTextMenu.Text = SR.T("TextSelection.SelectAll", "Select all");
            _selectAllTextMenu.Enabled = _textSelection != null && _textSelection.Count > 0;
            _exitTextSelectionMenu.Text = SR.T("TextSelection.Exit", "Exit text selection");
            _exitTextSelectionMenu.Enabled = _textSelectionActive;

            // Switch only on mode changes. If the normal menu entered the
            // mode or OCR failed with the text menu open, dismiss the old one.
            var desired = _textSelectionActive ? _textSelectionContextMenu : rightContextMenuStrip;
            if (!ReferenceEquals(pictureBox1.ContextMenuStrip, desired))
            {
                pictureBox1.ContextMenuStrip?.Close();
                pictureBox1.ContextMenuStrip = desired;
            }
        }

        private bool CanStartTextSelection => !_annotationMode && !_annotationDragging &&
            _inlineTextEditor == null && !_isResizing && !_isResizeInteractive &&
            !_textRecognitionRunning && !_ocrBusy && main_image != null &&
            !_runtimeResourcesDisposed && !IsDisposed && !Disposing;

        private bool HasSelectedText => _textSelection != null && _textAnchor >= 0 && _textEnd >= 0;

        private void TextSelectionDoubleClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _annotationMode || _textSelectionActive ||
                HitTestAnchor(e.Location) != ResizeAnchor.None || _isResizing ||
                GetHoverActionLayout().HitTest(e.Location) != HoverAction.None ||
                _pressedHoverAction != HoverAction.None ||
                !TryGetDisplayImageRect(out var displayRect, out _) || !displayRect.Contains(e.Location))
                return;
            StartTextSelection();
        }

        private void ToggleTextSelection()
        {
            if (_textSelectionActive) EndTextSelection();
            else StartTextSelection();
        }

        private async void StartTextSelection()
        {
            if (_textSelectionActive || !CanStartTextSelection) return;
            Bitmap snapshot = null;
            int generation = ++_textSelectionGeneration;
            _textSelectionActive = true;
            _textRecognitionRunning = true;
            RefreshWindowShortcutMenus();
            _isDragging = false;
            this.Opacity = WindowOpacityPercent;
            ResetHoverAction();
            ClearNotice();
            RefreshTextSelectionMenu();
            SetCursorIfChanged(Cursors.WaitCursor);
            pictureBox1.Invalidate();
            try
            {
                // Uses the same final, committed composition as export. Never
                // OCR the unmasked original through a mosaic or annotation.
                snapshot = GetCurrentBitmapClone();
                if (snapshot == null) { EndTextSelection(); return; }
                var result = await new WindowsOcrProvider().RecognizeAsync(snapshot, new OcrOptions
                {
                    LanguageTag = Properties.Settings.Default.OcrLanguage,
                    CopyToClipboard = false,
                    Preprocess = true,
                    ReturnWithBoundingBoxes = true
                });
                if (!IsTextSelectionGenerationCurrent(generation)) return;
                _textSelection = new OcrSelectionDocument(result, snapshot.Size);
                if (_textSelection.Count == 0)
                {
                    EndTextSelection();
                    ShowAnnotationFeedback(SR.T("Overlay.OcrNotDetected", "OCR NOT DETECTED"));
                    return;
                }
                RefreshTextSelectionMenu();
                SetCursorIfChanged(Cursors.Default);
                ShowOverlayCore(SR.T("TextSelection.Hint", "Drag text · Ctrl+C to copy · Esc to exit"),
                    SnapNoticeKind.Info, force: true);
                pictureBox1.Invalidate();
            }
            catch (Exception)
            {
                if (!IsTextSelectionGenerationCurrent(generation)) return;
                EndTextSelection();
                ShowAnnotationFeedback(SR.T("Overlay.OcrFailed", "OCR FAILED"));
            }
            finally
            {
                // Native OCR cannot always be cancelled during recognition.
                // This request retains its private snapshot and no newer result
                // may start until this one has finished and released it.
                snapshot?.Dispose();
                _textRecognitionRunning = false;
                if (!IsDisposed && !Disposing && !_runtimeResourcesDisposed)
                    RefreshTextSelectionMenu();
            }
        }

        private bool IsTextSelectionGenerationCurrent(int generation) => _textSelectionActive &&
            generation == _textSelectionGeneration && !IsDisposed && !Disposing && !_runtimeResourcesDisposed;

        private void EndTextSelection()
        {
            if (!_textSelectionActive) return;
            ++_textSelectionGeneration;
            _textSelectionActive = false;
            _textSelection = null;
            _textAnchor = _textEnd = -1;
            bool wasSelecting = _textSelecting;
            _textSelecting = false;
            if (pictureBox1 == null || pictureBox1.IsDisposed || IsDisposed || Disposing || _runtimeResourcesDisposed) return;
            if (wasSelecting && pictureBox1.Capture) pictureBox1.Capture = false;
            ClearNotice();
            RefreshTextSelectionMenu();
            RefreshWindowShortcutMenus();
            SetCursorIfChanged(Cursors.Default);
            pictureBox1.Invalidate();
        }

        private int HitText(Point point, bool continuation = false, int tolerance = 0)
        {
            if (_textSelection == null || !TryGetDisplayImageRect(out var viewport, out var source) ||
                source.Size != _textSelection.SourceSize) return -1;
            return _textSelection.HitTest(point, viewport, tolerance, continuation);
        }

        private bool TryBeginTextSelectionGesture(Point point, bool exactOnly)
        {
            if (!_textSelectionActive) return false;
            int hit = HitText(point, tolerance: exactOnly ? 0 : DpiScale(4));
            // Give actual words priority over the resize band, with edge
            // resize continuing to work where no word is under the cursor.
            if (hit < 0 && exactOnly) return false;
            StopZoomForPointerGesture();
            ClearNotice();
            _textAnchor = _textEnd = hit;
            _textSelecting = hit >= 0;
            if (_textSelecting) pictureBox1.Capture = true;
            SetCursorIfChanged(_textSelection == null ? Cursors.WaitCursor :
                _textSelecting ? Cursors.IBeam : Cursors.Default);
            RefreshTextSelectionMenu();
            pictureBox1.Invalidate();
            return true;
        }

        private bool TryMoveTextSelectionGesture(MouseEventArgs e)
        {
            if (!_textSelectionActive) return false;
            if (_textSelecting)
            {
                if ((e.Button & MouseButtons.Left) == 0)
                {
                    EndTextSelectionGesture(releaseCapture: true);
                    return true;
                }
                int hit = HitText(e.Location, continuation: true);
                if (hit >= 0 && hit != _textEnd)
                {
                    _textEnd = hit;
                    pictureBox1.Invalidate();
                }
                SetCursorIfChanged(Cursors.IBeam);
            }
            else
            {
                int hit = HitText(e.Location, tolerance: DpiScale(4));
                var edge = HitTestAnchor(e.Location);
                var cursor = hit >= 0 && (edge == ResizeAnchor.None || HitText(e.Location) >= 0)
                    ? Cursors.IBeam : edge != ResizeAnchor.None ? GetCursorForAnchor(edge)
                    : _textSelection == null ? Cursors.WaitCursor : Cursors.Default;
                SetCursorIfChanged(cursor);
            }
            return true;
        }

        private bool TryFinishTextSelectionGesture(Point point)
        {
            if (!_textSelectionActive) return false;
            if (_textSelecting)
            {
                int hit = HitText(point, continuation: true);
                if (hit >= 0) _textEnd = hit;
                EndTextSelectionGesture(releaseCapture: true);
            }
            return true;
        }

        private void EndTextSelectionGesture(bool releaseCapture)
        {
            if (!_textSelecting) return;
            _textSelecting = false; // capture loss is synchronous
            if (releaseCapture && pictureBox1.Capture) pictureBox1.Capture = false;
            RefreshTextSelectionMenu();
            pictureBox1.Invalidate();
        }

        private bool IsTextCopyCommand(Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C)) return true;
            // Fixed selection keys have priority even if a user mapped image
            // copy to one of them in ordinary SnapWindow mode.
            if (keyData == Keys.None || WindowShortcutMap.IsTextSelectionFixedKey(keyData)) return false;
            return WindowShortcutMap.Current.GetKey(WindowShortcutAction.Copy) == keyData;
        }

        private bool IsTextCutCommand(Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.X)) return true;
            if (keyData == Keys.None || WindowShortcutMap.IsTextSelectionFixedKey(keyData)) return false;
            return WindowShortcutMap.Current.GetKey(WindowShortcutAction.Cut) == keyData;
        }

        private static bool IsNativeTextMenuNavigationKey(Keys keyData) =>
            keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Left || keyData == Keys.Right ||
            keyData == Keys.Home || keyData == Keys.End || keyData == Keys.PageUp || keyData == Keys.PageDown ||
            keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab) || keyData == Keys.Enter || keyData == Keys.Space;

        private bool TryHandleTextSelectionCommand(Keys keyData)
        {
            if (!_textSelectionActive) return false;
            if (_textSelectionContextMenu.Visible && IsNativeTextMenuNavigationKey(keyData)) return false;
            if (IsTextCutCommand(keyData))
            {
                ShowOverlayCore(SR.T("TextSelection.ReadOnly", "Text selection is read-only"), SnapNoticeKind.Info, force: true);
                return true;
            }
            if (IsTextCopyCommand(keyData))
            {
                CopySelectedText();
                return true;
            }
            if (keyData == WindowShortcutMap.Current.GetKey(WindowShortcutAction.SelectText))
            {
                if (_isResizing) FinishMouseResize(releaseCapture: true);
                EndTextSelection();
                return true;
            }
            if (_textSelectionContextMenu.Visible && keyData == Keys.Escape)
            {
                _textSelectionContextMenu.Close(ToolStripDropDownCloseReason.Keyboard);
                return true;
            }
            if (_textSelectionContextMenu.Visible && keyData != (Keys.Control | Keys.A)) return false;
            switch (keyData)
            {
                case Keys.Escape:
                    if (_isResizing) FinishMouseResize(releaseCapture: true);
                    EndTextSelection();
                    return true;
                case Keys.Control | Keys.A:
                    SelectAllText();
                    return true;
                default:
                    // Keyboard-only range extension follows native reading order.
                    if (keyData == (Keys.Shift | Keys.Left) || keyData == (Keys.Shift | Keys.Right))
                    {
                        if (HasSelectedText)
                        {
                            _textEnd = Math.Max(0, Math.Min(_textSelection.Count - 1,
                                _textEnd + (keyData == (Keys.Shift | Keys.Left) ? -1 : 1)));
                            RefreshTextSelectionMenu();
                            pictureBox1.Invalidate();
                        }
                        return true;
                    }
                    return false;
            }
        }

        private void SelectAllText()
        {
            if (!_textSelectionActive || _textSelection == null || _textSelection.Count == 0) return;
            EndTextSelectionGesture(releaseCapture: true);
            _textAnchor = 0;
            _textEnd = _textSelection.Count - 1;
            ClearNotice();
            RefreshTextSelectionMenu();
            pictureBox1.Invalidate();
        }

        private void CopySelectedText()
        {
            // Empty selections and outstanding OCR never fall back to image
            // copy or overwrite the clipboard.
            if (!HasSelectedText) return;
            string text = _textSelection.GetText(_textAnchor, _textEnd);
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, text), true, 3, 30);
                ShowNotice(SR.T("Overlay.OcrCopied", "OCR RESULT COPIED"), SnapNoticeKind.Success);
            }
            catch (Exception)
            {
                ShowAnnotationFeedback(SR.T("Overlay.CopyFailed", "COPY FAILED"));
            }
        }

        // Native menus process shortcuts before the parent form. Route copy and
        // select-all here too, even when no words are yet selected, to prevent
        // fallback to an image-copy accelerator.
        private sealed class TextSelectionContextMenuStrip : ContextMenuStrip
        {
            private readonly SnapWindow _owner;
            internal TextSelectionContextMenuStrip(IContainer container, SnapWindow owner) : base(container)
            {
                _owner = owner;
            }

            protected override bool ProcessCmdKey(ref Message m, Keys keyData)
            {
                if (_owner._textSelectionActive && keyData == Keys.Escape)
                {
                    Close(ToolStripDropDownCloseReason.Keyboard);
                    return true;
                }
                if (_owner._textSelectionActive && IsNativeTextMenuNavigationKey(keyData))
                    return base.ProcessCmdKey(ref m, keyData);
                if (_owner._textSelectionActive && (_owner.IsTextCopyCommand(keyData) || _owner.IsTextCutCommand(keyData) ||
                    keyData == (Keys.Control | Keys.A) ||
                    keyData == WindowShortcutMap.Current.GetKey(WindowShortcutAction.SelectText)))
                {
                    Close(ToolStripDropDownCloseReason.Keyboard);
                    return _owner.TryHandleTextSelectionCommand(keyData);
                }
                return base.ProcessCmdKey(ref m, keyData);
            }
        }

        private bool TextSelectionPlateOverlapsWords(Rectangle plate)
        {
            if (plate.IsEmpty || _textSelection == null || !TryGetDisplayImageRect(out var viewport, out _)) return false;
            for (int i = 0; i < _textSelection.Count; i++)
                if (plate.IntersectsWith(_textSelection.DisplayBounds(i, viewport))) return true;
            return false;
        }

        private void PaintTextSelection(Graphics g)
        {
            if (!_textSelectionActive) return;
            var client = pictureBox1.ClientRectangle;
            if (client.Width <= 1 || client.Height <= 1) return;
            bool hc = SystemInformation.HighContrast;
            var accent = hc ? SystemColors.Highlight : Color.FromArgb(40, 109, 227);
            using (var border = new Pen(accent, Math.Max(1, DpiScale(2))) { Alignment = PenAlignment.Inset })
                g.DrawRectangle(border, client.X, client.Y, client.Width - 1, client.Height - 1);

            if (HasSelectedText && TryGetDisplayImageRect(out var viewport, out var source) &&
                source.Size == _textSelection.SourceSize)
            {
                int first = Math.Min(_textAnchor, _textEnd), last = Math.Max(_textAnchor, _textEnd);
                var state = g.Save();
                try
                {
                    g.SetClip(viewport, CombineMode.Intersect);
                    using (var fill = new SolidBrush(Color.FromArgb(hc ? 130 : 78, accent)))
                    using (var edge = new Pen(accent, Math.Max(1, DpiScale(1))))
                    {
                        for (int i = first; i <= last; i++)
                        {
                            Rectangle box = _textSelection.DisplayBounds(i, viewport);
                            if (box.Width <= 0 || box.Height <= 0) continue;
                            g.FillRectangle(fill, box);
                            if (box.Width > 1 && box.Height > 1)
                                g.DrawRectangle(edge, box.X, box.Y, box.Width - 1, box.Height - 1);
                        }
                    }
                }
                finally { g.Restore(state); }
            }

            // A persistent compact mode cue is drawn only where it doesn't
            // cover recognized text. On tight captures the border + cursor +
            // context menu remain sufficient; never enlarge the image window.
            if (_overlayFont == null || _overlayText != null || _textSelecting) return;
            string cue = _textSelection == null
                ? SR.T("TextSelection.Recognizing", "Recognizing text… Esc to cancel")
                : SR.T("TextSelection.Mode", "Text selection · Esc");
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            var textSize = TextRenderer.MeasureText(g, cue, _overlayFont, new Size(int.MaxValue, int.MaxValue), flags);
            int padding = DpiScale(8), inset = DpiScale(7);
            int width = textSize.Width + padding * 2, height = textSize.Height + padding;
            if (width + inset * 2 > client.Width || height + inset * 2 > client.Height) return;
            var positions = new[] {
                new Rectangle(client.Right - inset - width, client.Bottom - inset - height, width, height),
                new Rectangle(client.Left + inset, client.Bottom - inset - height, width, height),
                new Rectangle(client.Right - inset - width, client.Top + inset, width, height),
                new Rectangle(client.Left + inset, client.Top + inset, width, height)
            };
            foreach (var position in positions)
            {
                if (TextSelectionPlateOverlapsWords(position) || position.IntersectsWith(GetHoverActionLayout().Bounds)) continue;
                using (var path = RoundedRect(Rectangle.Inflate(position, -1, -1), DpiScale(6)))
                using (var brush = new SolidBrush(hc ? SystemColors.Window : SnapPlateBackground))
                using (var edge = new Pen(hc ? SystemColors.WindowText : SnapPlateEdge))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(edge, path);
                }
                TextRenderer.DrawText(g, cue, _overlayFont, position,
                    hc ? SystemColors.WindowText : SnapPlateText,
                    flags | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                break;
            }
        }
    }
}
