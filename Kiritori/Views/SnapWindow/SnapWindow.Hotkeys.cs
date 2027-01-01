using CommunityToolkit.WinUI.Notifications;
using Kiritori.Helpers;
using Kiritori.Services.History;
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
        #region ===== キー入力（�EチE��キー�E�E=====
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (TryHandleEditorCommand(keyData, false)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // One command router for the owner and its floating palette. Text/numeric
        // input and open menus keep their own native keyboard behavior.
        private bool TryHandleEditorCommand(Keys keyData, bool fromPalette)
        {
            if (!fromPalette && TryHandleTextSelectionCommand(keyData)) return true;
            if (!fromPalette && _textSelectionActive && _textSelectionContextMenu?.Visible == true)
                return false; // keep native menu navigation, never route a hidden image command
            // A pointer resize owns the viewport until capture is released.
            // Do not let zoom, move, paste, annotation, undo or modal commands
            // change its fixed anchor or replace the preview bitmap mid-drag.
            if (_isResizing || _isResizeInteractive)
            {
                if (WindowShortcutMap.Current.TryResolve(keyData, out var resizeAction) &&
                    resizeAction == WindowShortcutAction.Close)
                    return ExecuteWindowShortcut(resizeAction);
                return true;
            }
            if (_inlineTextEditor?.ContainsFocus == true) return false;
            if (_inlineTextEditor != null && !CommitInlineText()) return false;
            if (_annotationMode && (_annotationStyleMenu?.Visible == true || _annotationColorMenu?.Visible == true ||
                _annotationToolPickerMenu?.Visible == true || _annotationArrowPickerMenu?.Visible == true || _annotationOverflowMenu?.Visible == true)) return false;

            if (fromPalette && _annotationMode && _annotationArrowPickerButton?.ContainsFocus == true &&
                (keyData == Keys.Down || keyData == (Keys.Alt | Keys.Down)))
            {
                _annotationArrowPickerButton.PerformClick();
                return true;
            }

            // Preserve native radio-group keyboard navigation in the palette.
            // The capture's arrow-to-move bindings still apply when its image has focus.
            if (fromPalette && _annotationMode &&
                (keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Up || keyData == Keys.Down) &&
                ((_annotationToolButtons?.Any(button => button.ContainsFocus) ?? false) ||
                 (_annotationColorButtons?.Any(button => button.ContainsFocus) ?? false))) return false;

            // Escape finishes the active editor without closing the capture.
            // An inline editor or open menu has already retained its own Escape behavior.
            if (_annotationMode && keyData == Keys.Escape)
            {
                FinishAnnotationsFromPalette();
                return true;
            }

            // Escape finishes from the width input too; its other native editing
            // keys remain untouched, except the reserved F6 focus switch.
            if (fromPalette && _annotationMode && keyData != Keys.F6 &&
                _annotationWidthInput?.ContainsFocus == true) return false;

            // Respect current user-customized window shortcuts before other editor aliases.
            if (WindowShortcutMap.Current.TryResolve(keyData, out var action))
                return ExecuteWindowShortcut(action);

            if (keyData == (Keys.Control | Keys.Z) && (_annotationMode || CanUndoAnnotations))
            {
                UndoLastAnnotation();
                return true;
            }
            if ((keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z)) &&
                (_annotationMode || CanRedoAnnotations))
            {
                RedoAnnotation();
                return true;
            }
            if (!_annotationMode) return false;
            if (keyData == Keys.F6)
            {
                if (fromPalette) Activate();
                else if (_annotationPalette != null)
                {
                    _annotationPalette.Activate();
                    FocusCurrentAnnotationTool();
                }
                return true;
            }

            if (keyData == Keys.Delete)
            {
                if (_annotationTool == AnnotationTool.Move) DeleteSelectedAnnotation();
                return true;
            }
            switch (keyData)
            {
                case Keys.V: case Keys.M: SetAnnotationTool(AnnotationTool.Move); return true;
                case Keys.R: SetAnnotationTool(AnnotationTool.Rectangle); return true;
                case Keys.A: SetAnnotationTool(AnnotationTool.Arrow); return true;
                case Keys.T: SetAnnotationTool(AnnotationTool.Text); return true;
                case Keys.N: SetAnnotationTool(AnnotationTool.Step); return true;
                case Keys.B: SetAnnotationTool(AnnotationTool.Mosaic); return true;
                case Keys.O: SetAnnotationTool(AnnotationTool.Ellipse); return true;
                case Keys.P: SetAnnotationTool(AnnotationTool.Pen); return true;
                case Keys.H: SetAnnotationTool(AnnotationTool.Highlighter); return true;
                default: return false;
            }
        }

        private bool ExecuteWindowShortcut(WindowShortcutAction action)
        {
            switch (action)
            {
                case WindowShortcutAction.MoveLeft:
                    this.SetDesktopLocation(this.Location.X - MOVE_STEP, this.Location.Y);
                    break;
                case WindowShortcutAction.MoveRight:
                    this.SetDesktopLocation(this.Location.X + MOVE_STEP, this.Location.Y);
                    break;
                case WindowShortcutAction.MoveUp:
                    this.SetDesktopLocation(this.Location.X, this.Location.Y - MOVE_STEP);
                    break;
                case WindowShortcutAction.MoveDown:
                    this.SetDesktopLocation(this.Location.X, this.Location.Y + MOVE_STEP);
                    break;
                case WindowShortcutAction.FastMoveLeft:
                    this.SetDesktopLocation(this.Location.X - SHIFT_MOVE_STEP, this.Location.Y);
                    break;
                case WindowShortcutAction.FastMoveRight:
                    this.SetDesktopLocation(this.Location.X + SHIFT_MOVE_STEP, this.Location.Y);
                    break;
                case WindowShortcutAction.FastMoveUp:
                    this.SetDesktopLocation(this.Location.X, this.Location.Y - SHIFT_MOVE_STEP);
                    break;
                case WindowShortcutAction.FastMoveDown:
                    this.SetDesktopLocation(this.Location.X, this.Location.Y + SHIFT_MOVE_STEP);
                    break;

                case WindowShortcutAction.DropShadow:
                    ToggleShadow(!this.WindowShadowEnabled);
                    break;
                case WindowShortcutAction.AlwaysOnTop:
                    afloatImage(this);
                    break;
                case WindowShortcutAction.HoverHighlight:
                    ToggleHoverHighlight(!this.isHighlightOnHover);
                    break;

                case WindowShortcutAction.Close:
                    closeImage(this);
                    break;

                case WindowShortcutAction.Save:
                    saveImage();
                    break;
                case WindowShortcutAction.Load:
                    loadImage();
                    break;
                case WindowShortcutAction.Open:
                    openImage();
                    break;
                case WindowShortcutAction.Annotation:
                    ToggleAnnotationMode();
                    break;

                case WindowShortcutAction.ZoomReset:
                    zoomOff();
                    break;
                case WindowShortcutAction.ZoomIn:
                    zoomIn();
                    break;
                case WindowShortcutAction.ZoomOut:
                    zoomOut();
                    break;
                case WindowShortcutAction.OriginalLocation:
                    initLocation();
                    break;

                case WindowShortcutAction.Paste:
                    openClipboard();
                    break;
                case WindowShortcutAction.Copy:
                    copyImage(this);
                    break;
                case WindowShortcutAction.Cut:
                    cutCtrlXToolStripMenuItem_Click(this, EventArgs.Empty);
                    break;
                case WindowShortcutAction.Ocr:
                    RunOcrOnCurrentImage();
                    break;
                case WindowShortcutAction.SelectText:
                    ToggleTextSelection();
                    break;
                case WindowShortcutAction.Print:
                    printImage();
                    break;
                case WindowShortcutAction.Minimize:
                    minimizeWindow();
                    break;
                case WindowShortcutAction.Preferences:
                    var pref = PrefForm.ShowSingleton(this.ma);
                    pref?.SetupHistoryTabIfNeededAndShow(HistoryBridge.GetSnapshot());
                    // PrefForm.ShowSingleton(this.ma);
                    break;

                default:
                    return false;
            }
            return true;
        }

        // Keep the displayed and actual native menu shortcuts aligned with dispatch.
        private void InitializeWindowShortcutMenus()
        {
            WindowShortcutMap.CommittedChanged += RefreshWindowShortcutMenus;
            rightContextMenuStrip.Opening += (_, __) => RefreshWindowShortcutMenus();
            RefreshWindowShortcutMenus();
        }

        private void RefreshWindowShortcutMenus()
        {
            if (IsDisposed || Disposing) return;
            if (InvokeRequired)
            {
                if (IsHandleCreated) BeginInvoke((Action)RefreshWindowShortcutMenus);
                return;
            }
            // Global capture shortcuts are owned by MainApplication's
            // registered WM_HOTKEY bindings, not this menu's legacy constants.
            var global = Properties.Settings.Default;
            SetGlobalMenuShortcut(captureToolStripMenuItem, global.HotkeyCapture, "Ctrl+Shift+5");
            SetGlobalMenuShortcut(captureOCRToolStripMenuItem, global.HotkeyOcr, "Ctrl+Shift+4");
            SetGlobalMenuShortcut(livePreviewToolStripMenuItem, global.HotkeyLive, "Ctrl+Shift+6");
            var map = WindowShortcutMap.Current;
            SetWindowMenuShortcut(closeESCToolStripMenuItem, map.GetKey(WindowShortcutAction.Close));
            SetWindowMenuShortcut(cutCtrlXToolStripMenuItem, map.GetKey(WindowShortcutAction.Cut));
            SetWindowMenuShortcut(copyCtrlCToolStripMenuItem, map.GetKey(WindowShortcutAction.Copy));
            SetWindowMenuShortcut(ocrCtrlTToolStripMenuItem, map.GetKey(WindowShortcutAction.Ocr));
            SetWindowMenuShortcut(_textSelectionMenu, map.GetKey(WindowShortcutAction.SelectText));
            SetWindowMenuShortcut(editPaintToolStripMenuItem, map.GetKey(WindowShortcutAction.Annotation));
            SetWindowMenuShortcut(saveImageToolStripMenuItem, map.GetKey(WindowShortcutAction.Save));
            SetWindowMenuShortcut(openImageToolStripMenuItem, map.GetKey(WindowShortcutAction.Open));
            SetWindowMenuShortcut(clipboardToolStripMenuItem, map.GetKey(WindowShortcutAction.Paste));
            SetWindowMenuShortcut(originalLocationToolStripMenuItem, map.GetKey(WindowShortcutAction.OriginalLocation));
            SetWindowMenuShortcut(originalSizeToolStripMenuItem, map.GetKey(WindowShortcutAction.ZoomReset));
            SetWindowMenuShortcut(zoomInToolStripMenuItem, map.GetKey(WindowShortcutAction.ZoomIn));
            SetWindowMenuShortcut(zoomOutToolStripMenuItem, map.GetKey(WindowShortcutAction.ZoomOut));
            SetWindowMenuShortcut(keepAfloatToolStripMenuItem, map.GetKey(WindowShortcutAction.AlwaysOnTop));
            SetWindowMenuShortcut(highlightToolStripMenuItem, map.GetKey(WindowShortcutAction.HoverHighlight));
            SetWindowMenuShortcut(dropShadowToolStripMenuItem, map.GetKey(WindowShortcutAction.DropShadow));
            SetWindowMenuShortcut(minimizeToolStripMenuItem, map.GetKey(WindowShortcutAction.Minimize));
            SetWindowMenuShortcut(preferencesToolStripMenuItem, map.GetKey(WindowShortcutAction.Preferences));
            SetWindowMenuShortcut(printToolStripMenuItem, map.GetKey(WindowShortcutAction.Print));
            RefreshAnnotationToolShortcutHints();
        }

        private static void SetGlobalMenuShortcut(ToolStripMenuItem item, string configured, string fallback)
        {
            if (item == null) return;
            item.ShortcutKeys = Keys.None;
            item.ShortcutKeyDisplayString = HotkeyUtil.TryParse(configured, out var spec)
                ? HotkeyUtil.ToText(spec) : fallback;
        }

        private void SetWindowMenuShortcut(ToolStripMenuItem item, Keys keyData)
        {
            if (item == null) return;
            // WinForms only accepts a subset of local keys on menu items. The window
            // dispatcher handles every supported key, including arrows and ordinary letters.
            // In text mode these keys belong to text selection, not native
            // menu accelerators. Explicit image copy via menu remains available.
            bool reserved = _textSelectionActive && (item == copyCtrlCToolStripMenuItem || item == cutCtrlXToolStripMenuItem ||
                keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.A) ||
                keyData == (Keys.Control | Keys.X) || keyData == Keys.Escape);
            item.ShortcutKeys = !reserved && ToolStripManager.IsValidShortcut(keyData) ? keyData : Keys.None;
            item.ShortcutKeyDisplayString = reserved ? string.Empty : WindowShortcutMap.ToDisplayText(keyData);
        }

        #endregion

    }
}





