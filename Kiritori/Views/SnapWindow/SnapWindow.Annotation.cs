using Kiritori.Helpers;
using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class SnapWindow
    {
        private const int AnnotationHandleHitRadiusLogical = 10;
        private const int AnnotationHandleVisualRadiusLogical = 4;
        private enum AnnotationTool
        {
            Move,
            Rectangle,
            Arrow,
            Text,
            Step,
            Mosaic,
            Ellipse,
            Pen,
            Highlighter,
        }

        private enum AnnotationArrowStyle
        {
            Single,
            Double,
            Line,
            Tapered,
            Block,
        }
        private enum AnnotationRectangleStyle
        {
            Filled,
            Outline,
        }

        private enum AnnotationShapeKind
        {
            Rectangle,
            Arrow,
            Text,
            Step,
            Mosaic,
            Ellipse,
            Pen,
            Highlighter,
        }

        private enum AnnotationInteraction
        {
            None,
            Create,
            MoveRectangle,
            ResizeRectangle,
            MoveArrow,
            EditArrowStart,
            EditArrowEnd,
        }

        private enum AnnotationHandle
        {
            None,
            Move,
            TopLeft,
            Top,
            TopRight,
            Right,
            BottomRight,
            Bottom,
            BottomLeft,
            Left,
            ArrowStart,
            ArrowEnd,
        }

        private readonly List<AnnotationShape> _annotations = new List<AnnotationShape>();
        private bool _annotationMode;
        private bool _annotationDragging;
        private bool _annotationFeatureInitialized;
        private bool _standardMouseHandlersDetached;
        private Point _annotationStartImage;
        private AnnotationShape _annotationPreview;
        private AnnotationTool _annotationTool = AnnotationTool.Rectangle;
        private AnnotationInteraction _annotationInteraction = AnnotationInteraction.None;
        private AnnotationHandle _annotationHandle = AnnotationHandle.None;
        private int _selectedAnnotationIndex = -1;
        private int _hoverAnnotationIndex = -1;
        private Point _annotationDragOriginImage;
        private Rectangle _annotationEditOriginBounds = Rectangle.Empty;
        private int _annotationEditOriginFontSize;
        private Point _annotationEditOriginStart;
        private Point _annotationEditOriginEnd;
        private Point _annotationEditOriginStrokeOffset;
        private ToolStripMenuItem _annotationModeMenuItem;
        private ToolStripMenuItem _annotationClearMenuItem;
        private ToolStripMenuItem _annotationUndoMenuItem;
        private AnnotationPaletteWindow _annotationPalette;
        private RadioButton[] _annotationToolButtons;
        private RadioButton[] _annotationColorButtons;
        private Button _annotationColorMenuButton;
        private ContextMenuStrip _annotationColorMenu;
        private readonly List<Bitmap> _annotationColorSwatches = new List<Bitmap>();
        private Button _annotationStyleButton;
        private ContextMenuStrip _annotationStyleMenu;
        private NumericUpDown _annotationWidthInput;
        private Button _annotationUndoButton;
        private Button _annotationClearButton;
        private Button _annotationDoneButton;
        private FlowLayoutPanel[] _annotationPaletteRows;
        private ToolTip _annotationPaletteTips;
        private bool _updatingAnnotationPalette;
        private bool _positioningAnnotationPalette;
        private int _annotationStrokeWidth = 2;
        private Color _annotationStrokeColor = Color.FromArgb(255, 255, 138, 61);
        private Color _annotationFillColor = Color.FromArgb(48, 255, 138, 61);
        private AnnotationArrowStyle _annotationArrowStyle = ReadAnnotationArrowStyle();

        private static AnnotationArrowStyle ReadAnnotationArrowStyle()
        {
            var raw = Properties.Settings.Default.AnnotationArrowStyle;
            return Enum.TryParse(raw, out AnnotationArrowStyle style) && Enum.IsDefined(typeof(AnnotationArrowStyle), style)
                ? style : AnnotationArrowStyle.Tapered;
        }

        private static void RememberAnnotationArrowStyle(AnnotationArrowStyle style)
        {
            try
            {
                var settings = Properties.Settings.Default;
                var value = style.ToString();
                if (settings.AnnotationArrowStyle == value) return;
                settings.AnnotationArrowStyle = value;
                settings.Save();
            }
            catch (Exception ex) { Log.Warn("Could not remember annotation arrow style: " + ex.Message, "Annotation"); }
        }
        private AnnotationRectangleStyle _annotationRectangleStyle = AnnotationRectangleStyle.Filled;

        private void ResetAnnotations()
        {
            ReleaseResizePreviewCache(restoreSource: true);
            RemoveInlineTextEditor();
            CancelAnnotationDrag();
            _annotations.Clear();
            ClearAnnotationHistory();
            _selectedAnnotationIndex = -1;
            ResetTransientAnnotationState();
            ExitAnnotationMode(silent: true);
            DisposeExtendedAnnotationResources();
            UpdateAnnotationMenuState();
            pictureBox1?.Invalidate();
        }

        private Bitmap CloneCurrentBitmapWithAnnotations(Bitmap source)
        {
            if (source == null) return null;
            var clone = new Bitmap(source);
            if (_annotations.Count == 0) return clone;

            try
            {
                using (var g = Graphics.FromImage(clone))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    RenderAnnotationsToImage(g, includePreview: false);
                }
                return clone;
            }
            catch { clone.Dispose(); throw; }
        }

        private void ToggleAnnotationMode()
        {
            if (_annotationMode) ExitAnnotationMode();
            else EnterAnnotationMode();
        }

        private void EnterAnnotationMode()
        {
            if (_isResizing || _isResizeInteractive) return;
            EndTextSelection();
            _annotationMode = true;
            ResetHoverAction();
            ResetTransientAnnotationState();
            DetachStandardMouseHandlers();
            SetAnnotationPaletteVisible(true);
            RepositionAnnotationPalette();
            UpdateAnnotationMenuState();
            UpdateAnnotationCursor();

            pictureBox1?.Invalidate();
        }

        private void ExitAnnotationMode(bool silent = false)
        {
            if (silent) RemoveInlineTextEditor();
            else if (!CommitInlineText()) return;
            CancelAnnotationDrag();
            _annotationMode = false;
            ResetTransientAnnotationState();
            _selectedAnnotationIndex = -1;
            if (pictureBox1 != null) pictureBox1.Capture = false;
            ResetStandardDragState();
            RestoreStandardMouseHandlers();
            SetAnnotationPaletteVisible(false);
            UpdateAnnotationMenuState();
            UpdateAnnotationCursor();

            pictureBox1?.Invalidate();
        }

        private void ResetStandardDragState()
        {
            _isDragging = false;
            _isResizing = false;
            _imgAspect = null;
            this.Opacity = this.WindowOpacityPercent;
        }

        private void SetAnnotationTool(AnnotationTool tool)
        {
            if (!CommitInlineText()) { RefreshAnnotationUi(); return; }
            CancelAnnotationDrag();
            _annotationTool = tool;
            _selectedAnnotationIndex = -1;
            ClearHoveredAnnotation();
            _annotationPreview = null;
            UpdateAnnotationCursor();
            RefreshAnnotationUi();
        }

        private void ResetTransientAnnotationState()
        {
            _annotationDragging = false;
            _annotationPreview = null;
            _annotationInteraction = AnnotationInteraction.None;
            _annotationHandle = AnnotationHandle.None;
        }

        private void UpdateAnnotationCursor()
        {
            if (!_annotationMode)
            {
                Cursor = Cursors.Default;
                return;
            }

            Cursor = _annotationTool == AnnotationTool.Move ? Cursors.SizeAll : Cursors.Cross;
        }

        private void SetAnnotationColor(Color strokeColor, Color fillColor)
        {
            if (!CommitInlineText()) return;
            BeginAnnotationHistoryChange();
            var selected = GetSelectedAnnotation();
            if (selected != null)
            {
                selected.StrokeColor = strokeColor;
                selected.FillColor = ResolveShapeFillColor(selected, fillColor);
            }
            _annotationStrokeColor = strokeColor;
            _annotationFillColor = ResolveDefaultFillColor(fillColor);

            ApplyToPreviewShape(preview =>
            {
                preview.StrokeColor = strokeColor;
                preview.FillColor = ResolveShapeFillColor(preview, fillColor);
            });

            CommitAnnotationHistoryChange();
            RefreshAnnotationUi();
        }

        private void SetAnnotationArrowStyle(AnnotationArrowStyle style)
        {
            BeginAnnotationHistoryChange();
            ApplyToSelectedShapeOrDefaults(
                selected =>
                {
                    if (selected.Kind == AnnotationShapeKind.Arrow)
                        selected.ArrowStyle = style;
                },
                () => _annotationArrowStyle = style);
            // Explicit choice also becomes the last drawing style for this editor.
            _annotationArrowStyle = style;

            ApplyToPreviewShape(preview =>
            {
                if (preview.Kind == AnnotationShapeKind.Arrow)
                    preview.ArrowStyle = style;
            });

            CommitAnnotationHistoryChange();
            RefreshAnnotationUi();
        }

        private void SetAnnotationRectangleStyle(AnnotationRectangleStyle style)
        {
            BeginAnnotationHistoryChange();
            ApplyToSelectedShapeOrDefaults(
                selected =>
                {
                    if (!IsRectangleLike(selected.Kind)) return;
                    selected.RectangleStyle = style;
                    selected.FillColor = ResolveRectangleFillColor(style, selected.StrokeColor);
                },
                () =>
                {
                    _annotationRectangleStyle = style;
                    _annotationFillColor = ResolveRectangleFillColor(style, _annotationStrokeColor);
                });

            ApplyToPreviewShape(preview =>
            {
                if (!IsRectangleLike(preview.Kind)) return;
                preview.RectangleStyle = style;
                preview.FillColor = ResolveRectangleFillColor(style, preview.StrokeColor);
            });

            CommitAnnotationHistoryChange();
            RefreshAnnotationUi();
        }

        private void ClearAnnotations()
        {
            CancelInlineText();
            CancelAnnotationDrag();
            if (_annotations.Count == 0) return;
            BeginAnnotationHistoryChange();
            _annotations.Clear();
            _selectedAnnotationIndex = -1;
            _annotationPreview = null;
            CommitAnnotationHistoryChange();
            RefreshAnnotationUi();
        }

        private void DeleteSelectedAnnotation()
        {
            CancelInlineText();
            if (_annotationDragging) CancelAnnotationDrag();
            if (_selectedAnnotationIndex < 0 || _selectedAnnotationIndex >= _annotations.Count) return;
            BeginAnnotationHistoryChange();
            _annotations.RemoveAt(_selectedAnnotationIndex);
            _selectedAnnotationIndex = -1;
            CommitAnnotationHistoryChange();
            RefreshAnnotationUi();
        }

        private void DetachStandardMouseHandlers()
        {
            if (_standardMouseHandlersDetached || pictureBox1 == null) return;
            pictureBox1.MouseDown -= pictureBox1_MouseDown;
            pictureBox1.MouseMove -= pictureBox1_MouseMove;
            pictureBox1.MouseUp -= pictureBox1_MouseUp;
            _standardMouseHandlersDetached = true;
        }

        private void RestoreStandardMouseHandlers()
        {
            if (!_standardMouseHandlersDetached || pictureBox1 == null || pictureBox1.IsDisposed) return;
            pictureBox1.MouseDown += pictureBox1_MouseDown;
            pictureBox1.MouseMove += pictureBox1_MouseMove;
            pictureBox1.MouseUp += pictureBox1_MouseUp;
            _standardMouseHandlersDetached = false;
        }

        private void SyncAnnotationDefaultsFromShape(AnnotationShape shape)
        {
            if (shape == null) return;
            _annotationStrokeWidth = shape.StrokeWidth;
            _annotationStrokeColor = shape.StrokeColor;
            _annotationFillColor = shape.FillColor;
            if (shape.Kind == AnnotationShapeKind.Arrow)
                _annotationArrowStyle = shape.ArrowStyle;
            else if (IsRectangleLike(shape.Kind))
                _annotationRectangleStyle = shape.RectangleStyle;
            else if (shape.Kind == AnnotationShapeKind.Text)
            {
                _annotationFontSize = shape.FontSize;
                _annotationFontFamily = string.IsNullOrWhiteSpace(shape.FontFamily) ? "Segoe UI" : shape.FontFamily;
                _annotationTextOutlineColor = shape.TextOutlineColor.IsEmpty ? Color.Black : shape.TextOutlineColor;
                _annotationTextBackground = shape.TextBackground;
            }
            else if (shape.Kind == AnnotationShapeKind.Step)
                _annotationFontSize = shape.FontSize;
            else if (shape.Kind == AnnotationShapeKind.Mosaic)
                _annotationMosaicBlockSize = shape.MosaicBlockSize;
        }

        private void ApplyToSelectedShapeOrDefaults(Action<AnnotationShape> applyToSelected, Action applyToDefaults)
        {
            if (TryGetSelectedShape(out var selected))
            {
                applyToSelected(selected);
                return;
            }

            applyToDefaults();
        }

        private void ApplyToPreviewShape(Action<AnnotationShape> applyToPreview)
        {
            if (_annotationPreview == null) return;
            applyToPreview(_annotationPreview);
        }

        private Color ResolveShapeFillColor(AnnotationShape shape, Color requestedFillColor)
        {
            return IsRectangleLike(shape.Kind) && shape.RectangleStyle == AnnotationRectangleStyle.Outline
                ? Color.Transparent
                : requestedFillColor;
        }

        private Color ResolveDefaultFillColor(Color requestedFillColor)
        {
            return _annotationRectangleStyle == AnnotationRectangleStyle.Outline
                ? Color.Transparent
                : requestedFillColor;
        }

        private Color ResolveRectangleFillColor(AnnotationRectangleStyle style, Color strokeColor)
        {
            return style == AnnotationRectangleStyle.Outline
                ? Color.Transparent
                : CreateFillColorFromStroke(strokeColor);
        }

        private void RefreshAnnotationUi()
        {
            PruneMosaicCache();
            UpdateAnnotationMenuState();
            pictureBox1?.Invalidate();
        }

        private void UpdateAnnotationMenuState()
        {
            if (_annotationModeMenuItem != null)
            {
                _annotationModeMenuItem.Checked = _annotationMode;
                _annotationModeMenuItem.Text = SR.T(_annotationMode ? "Annotation.Done" : "Menu.EditAnnotations");
            }
            var hasAnnotations = _annotations.Count > 0;
            if (_annotationClearMenuItem != null) _annotationClearMenuItem.Enabled = hasAnnotations;
            if (_annotationUndoMenuItem != null) _annotationUndoMenuItem.Enabled = CanUndoAnnotations;
            UpdateImageEffectMenuState();
            UpdateAnnotationPaletteState();
        }

        private Color CreateFillColorFromStroke(Color strokeColor)
        {
            return Color.FromArgb(48, strokeColor.R, strokeColor.G, strokeColor.B);
        }
        private void PictureBox1_MouseDownAnnotations(object sender, MouseEventArgs e)
        {
            if (!_annotationMode || e.Button != MouseButtons.Left) return;

            HandleAnnotationMouseDown(sender, e);
        }

        private void HandleAnnotationMouseDown(object sender, MouseEventArgs e)
        {
            // Clicking outside completes text; a second deliberate click starts drawing.
            if (_inlineTextEditor != null) { CommitInlineText(); return; }
            StopZoomForPointerGesture();
            Point imagePoint;
            bool inImage = TryClientToImagePoint(e.Location, out imagePoint);
            if (_annotationTool == AnnotationTool.Move)
            {
                if (TryHitAnnotation(e.Location, out int hitIndex, out AnnotationHandle hitHandle))
                {
                    // Selected handles may extend into a letterbox margin.
                    if (inImage || TryClientToImagePointClamped(e.Location, out imagePoint))
                        BeginAnnotationEdit(hitIndex, hitHandle, imagePoint);
                    return;
                }
                if (inImage)
                {
                    _selectedAnnotationIndex = -1;
                    RefreshAnnotationUi();
                }
                pictureBox1_MouseDown(sender, e);
                return;
            }

            // Drawing tools retain their intent even when the new shape overlaps
            // an existing annotation. Only Select mode manipulates existing shapes.
            if (!inImage) return;
            _selectedAnnotationIndex = -1;
            if (TryHandleSpecialAnnotationMouseDown(imagePoint))
            {
                _selectedAnnotationIndex = -1;
                RefreshAnnotationUi();
                return;
            }
            BeginAnnotationCreate(imagePoint);
        }

        private void PictureBox1_MouseMoveAnnotations(object sender, MouseEventArgs e)
        {
            if (!_annotationMode) return;

            HandleAnnotationMouseMove(sender, e);
        }

        private void HandleAnnotationMouseMove(object sender, MouseEventArgs e)
        {
            ForwardStandardMoveIfNeeded(sender, e);
            if (_annotationDragging)
            {
                UpdateAnnotationDrag(e.Location);
                return;
            }

            UpdateAnnotationHoverState(e.Location);
        }

        private void PictureBox1_MouseUpAnnotations(object sender, MouseEventArgs e)
        {
            if (!_annotationMode) return;

            HandleAnnotationMouseUp(sender, e);
        }

        private void HandleAnnotationMouseUp(object sender, MouseEventArgs e)
        {
            if (_annotationTool == AnnotationTool.Move && !_annotationDragging)
            {
                pictureBox1_MouseUp(sender, e);
                return;
            }

            if (!_annotationDragging || e.Button != MouseButtons.Left) return;

            FinishAnnotationDrag(e.Location);
        }

        private void BeginAnnotationEdit(int hitIndex, AnnotationHandle hitHandle, Point imagePoint)
        {
            BeginAnnotationHistoryChange(includeDefaults: false);
            var shape = _annotations[hitIndex];
            _selectedAnnotationIndex = hitIndex;
            SyncAnnotationDefaultsFromShape(shape);
            BeginAnnotationDrag(GetInteractionForHit(shape, hitHandle), hitHandle, imagePoint);
            _annotationEditOriginBounds = shape.Bounds;
            _annotationEditOriginFontSize = shape.FontSize;
            _annotationEditOriginStart = shape.Start;
            _annotationEditOriginEnd = shape.End;
            _annotationEditOriginStrokeOffset = shape.StrokeOffset;
            UpdateAnnotationMenuState();
        }

        private void BeginAnnotationCreate(Point imagePoint)
        {
            BeginAnnotationHistoryChange(includeDefaults: false);
            _selectedAnnotationIndex = -1;
            _annotationStartImage = imagePoint;
            _annotationPreview = CreateAnnotationShape(_annotationTool, imagePoint, imagePoint);
            BeginAnnotationDrag(AnnotationInteraction.Create, AnnotationHandle.None, imagePoint);
            UpdateAnnotationMenuState();
        }

        private void BeginAnnotationDrag(AnnotationInteraction interaction, AnnotationHandle handle, Point imagePoint)
        {
            _annotationDragging = true;
            _annotationInteraction = interaction;
            _annotationHandle = handle;
            _annotationDragOriginImage = imagePoint;
            pictureBox1.Capture = true;
            UpdateAnnotationCursor(handle);
            pictureBox1.Invalidate();
        }

        private void CompleteAnnotationCreate()
        {
            if (_annotationPreview != null && IsAnnotationShapeUsable(_annotationPreview))
            {
                if (_annotationPreview.StrokePoints is List<Point> points)
                    _annotationPreview.StrokePoints = points.ToArray();
                FinalizeCreatedAnnotation(_annotationPreview);
            }

            _annotationPreview = null;
        }

        private void FinalizeCreatedAnnotation(AnnotationShape shape)
        {
            _annotations.Add(shape);
            _selectedAnnotationIndex = -1;
            UpdateAnnotationMenuState();
            // The drawn annotation is immediate feedback; keep the canvas unobscured.
            Log.Info("Annotation added: " + shape.Kind, "SnapWindow");
        }

        private void UpdateHoveredAnnotation(int annotationIndex)
        {
            if (_hoverAnnotationIndex == annotationIndex) return;
            _hoverAnnotationIndex = annotationIndex;
            pictureBox1?.Invalidate();
        }

        private void ClearHoveredAnnotation()
        {
            if (_hoverAnnotationIndex == -1) return;
            _hoverAnnotationIndex = -1;
            pictureBox1?.Invalidate();
        }

        private void ForwardStandardMoveIfNeeded(object sender, MouseEventArgs e)
        {
            if (_annotationTool == AnnotationTool.Move && !_annotationDragging)
                pictureBox1_MouseMove(sender, e);
        }

        private void UpdateAnnotationDrag(Point clientPoint)
        {
            Point imagePoint;
            if (!TryClientToImagePointClamped(clientPoint, out imagePoint)) return;

            ApplyAnnotationDrag(imagePoint);
            pictureBox1.Invalidate();
        }

        private void ApplyAnnotationDrag(Point imagePoint)
        {
            if (TryApplyAnnotationCreateDrag(imagePoint)) return;
            if (TryApplyRectangleDrag(imagePoint)) return;

            ApplyArrowDrag(imagePoint);
        }

        private bool TryApplyAnnotationCreateDrag(Point imagePoint)
        {
            if (_annotationInteraction != AnnotationInteraction.Create) return false;
            if (_annotationPreview != null)
            {
                if (IsStrokeKind(_annotationPreview.Kind))
                {
                    if (!AppendStrokePoint(_annotationPreview, imagePoint))
                    {
                        // The bounded stroke has been committed at this exact
                        // endpoint. A new mouse-down is required to continue.
                        CompleteAnnotationCreate();
                        EndAnnotationDragState();
                        CommitAnnotationHistoryChange();
                        RefreshAnnotationUi();
                        ShowAnnotationFeedback(SR.T("Annotation.StrokeLimitReached", "Stroke completed. Start another to continue."));
                    }
                }
                else _annotationPreview.End = imagePoint;
            }
            return true;
        }

        private bool TryApplyRectangleDrag(Point imagePoint)
        {
            switch (_annotationInteraction)
            {
                case AnnotationInteraction.MoveRectangle:
                    MoveSelectedRectangle(imagePoint);
                    return true;
                case AnnotationInteraction.ResizeRectangle:
                    ResizeSelectedRectangle(imagePoint);
                    return true;
                default:
                    return false;
            }
        }

        private void ApplyArrowDrag(Point imagePoint)
        {
            switch (_annotationInteraction)
            {
                case AnnotationInteraction.MoveArrow:
                    MoveSelectedArrow(imagePoint);
                    break;
                case AnnotationInteraction.EditArrowStart:
                    EditSelectedArrowEndpoint(imagePoint, true);
                    break;
                case AnnotationInteraction.EditArrowEnd:
                    EditSelectedArrowEndpoint(imagePoint, false);
                    break;
            }
        }

        private void UpdateAnnotationHoverState(Point clientPoint)
        {
            int hitIndex;
            AnnotationHandle hitHandle;
            if (!TryResolveAnnotationHover(clientPoint, out hitIndex, out hitHandle))
            {
                ClearAnnotationHoverState();
                return;
            }

            ApplyAnnotationHoverState(hitIndex, hitHandle);
        }

        private bool TryResolveAnnotationHover(Point clientPoint, out int hitIndex, out AnnotationHandle hitHandle)
        {
            hitIndex = -1;
            hitHandle = AnnotationHandle.None;
            if (_annotationTool != AnnotationTool.Move) return false;
            return TryHitAnnotation(clientPoint, out hitIndex, out hitHandle);
        }

        private void ApplyAnnotationHoverState(int hitIndex, AnnotationHandle hitHandle)
        {
            UpdateHoveredAnnotation(hitIndex);
            UpdateAnnotationCursor(hitHandle);
        }

        private void ClearAnnotationHoverState()
        {
            ClearHoveredAnnotation();
            UpdateAnnotationCursor(AnnotationHandle.None);
        }

        private void FinishAnnotationDrag(Point clientPoint)
        {
            UpdateAnnotationDrag(clientPoint);
            if (!_annotationDragging) return; // Long stroke may have auto-completed.
            if (_annotationInteraction == AnnotationInteraction.Create)
                CompleteAnnotationCreate();
            else if (TryGetSelectedShape(out var selected) && !IsAnnotationShapeUsable(selected))
            {
                // Invalid resizing is an aborted edit, not a hidden Delete.
                // Restore the previously committed shape and keep redo intact.
                CancelAnnotationDrag();
                ShowOverlay(SR.T("Annotation.InvalidResizeRestored", "Resize cancelled: shape is too small."));
                return;
            }
            EndAnnotationDragState();
            CommitAnnotationHistoryChange();
            RefreshAnnotationUi();
        }

        private void CancelAnnotationDrag()
        {
            if (!_annotationDragging) return;
            // Clear the flag first: releasing capture raises CaptureChanged.
            _annotationDragging = false;
            _annotationInteraction = AnnotationInteraction.None;
            _annotationHandle = AnnotationHandle.None;
            CancelAnnotationHistoryChange(restore: true);
            _annotationPreview = null;
            if (pictureBox1 != null && !pictureBox1.IsDisposed) pictureBox1.Capture = false;
            UpdateAnnotationCursor();
            RefreshAnnotationUi();
        }

        private void EndAnnotationDragState()
        {
            _annotationDragging = false;
            pictureBox1.Capture = false;
            _annotationInteraction = AnnotationInteraction.None;
            _annotationHandle = AnnotationHandle.None;
            UpdateAnnotationCursor(AnnotationHandle.None);
        }

        private void MoveSelectedRectangle(Point imagePoint)
        {
            if (!TryGetSelectedRectangle(out var shape)) return;

            AnnotationShapeMutator.ApplyRectangleBounds(shape, GetMovedRectangleBounds(imagePoint));
            if (IsStrokeKind(shape.Kind))
                shape.StrokeOffset = AnnotationGeometry.OffsetPoint(_annotationEditOriginStrokeOffset, GetAnnotationDragOffset(imagePoint));
        }

        private void ResizeSelectedRectangle(Point imagePoint)
        {
            if (!TryGetSelectedRectangle(out var shape)) return;

            var newBounds = GetResizedRectangleBounds(imagePoint);
            AnnotationShapeMutator.ApplyRectangleBounds(shape, newBounds);
            if (shape.Kind == AnnotationShapeKind.Text)
                ResizeTextAnnotationShape(shape, newBounds, _annotationEditOriginBounds, _annotationEditOriginFontSize);
        }

        private Rectangle GetMovedRectangleBounds(Point imagePoint)
        {
            return AnnotationGeometry.GetMovedRectangleBounds(_annotationEditOriginBounds, GetAnnotationDragOffset(imagePoint));
        }

        private Rectangle GetResizedRectangleBounds(Point imagePoint)
        {
            return AnnotationGeometry.GetResizedRectangleBounds(_annotationEditOriginBounds, imagePoint, _annotationHandle);
        }

        private Point GetAnnotationDragOffset(Point imagePoint)
        {
            return AnnotationShapeMutator.GetDragOffset(_annotationDragOriginImage, imagePoint);
        }

        private AnnotationInteraction GetInteractionForHit(AnnotationShape shape, AnnotationHandle handle)
        {
            return AnnotationInteractionResolver.GetInteractionForHit(shape.Kind, handle);
        }

        private void MoveSelectedArrow(Point imagePoint)
        {
            if (!TryGetSelectedArrow(out var shape)) return;

            AnnotationShapeMutator.MoveArrow(shape, _annotationEditOriginStart, _annotationEditOriginEnd, GetAnnotationDragOffset(imagePoint));
        }

        private void EditSelectedArrowEndpoint(Point imagePoint, bool editStart)
        {
            if (!TryGetSelectedArrow(out var shape)) return;
            AnnotationShapeMutator.SetArrowEndpoint(shape, imagePoint, editStart);
        }
        private bool TryGetSelectedArrow(out AnnotationShape shape)
        {
            return TryGetSelectedShapeOfKind(AnnotationShapeKind.Arrow, out shape);
        }

        private bool TryGetSelectedRectangle(out AnnotationShape shape)
        {
            shape = null;
            return TryGetSelectedShape(out shape) && shape.Kind != AnnotationShapeKind.Arrow;
        }

        private bool TryGetSelectedShape(out AnnotationShape shape)
        {
            shape = null;
            if (_selectedAnnotationIndex < 0 || _selectedAnnotationIndex >= _annotations.Count) return false;
            shape = _annotations[_selectedAnnotationIndex];
            return true;
        }

        private bool TryGetSelectedShapeOfKind(AnnotationShapeKind kind, out AnnotationShape shape)
        {
            shape = null;
            if (!TryGetSelectedShape(out shape)) return false;
            return shape.Kind == kind;
        }

        private int AnnotationHandleVisualRadius => AnnotationDisplayGeometry.ScaleUiRadius(
            AnnotationHandleVisualRadiusLogical, pictureBox1.DeviceDpi);

        private int AnnotationHandleHitRadius => AnnotationDisplayGeometry.ScaleUiRadius(
            AnnotationHandleHitRadiusLogical, pictureBox1.DeviceDpi);

        private bool TryHitAnnotation(Point clientPoint, out int index, out AnnotationHandle handle)
        {
            if (TryGetDisplayImageRect(out Rectangle displayRect, out Bitmap source))
            {
                int hitRadius = AnnotationHandleHitRadius;
                // The selected shape's handles are painted above every shape.
                // Give those handles priority over an overlapping shape body.
                if (_selectedAnnotationIndex >= 0 && _selectedAnnotationIndex < _annotations.Count)
                {
                    handle = AnnotationShapeHitTester.HitTest(_annotations[_selectedAnnotationIndex],
                        clientPoint, displayRect, source.Size, hitRadius);
                    if (handle != AnnotationHandle.None && handle != AnnotationHandle.Move)
                    {
                        index = _selectedAnnotationIndex;
                        return true;
                    }
                }
                // Margins are not image content; only a visible selected
                // handle may receive a hit from outside the viewport.
                if (displayRect.Contains(clientPoint))
                {
                    for (int i = _annotations.Count - 1; i >= 0; i--)
                    {
                        var shape = _annotations[i];
                        handle = AnnotationShapeHitTester.HitTestUnselected(shape, clientPoint, displayRect, source.Size, hitRadius);
                        if (handle == AnnotationHandle.None) continue;
                        index = i;
                        return true;
                    }
                }
            }
            index = -1;
            handle = AnnotationHandle.None;
            return false;
        }

        private void UpdateAnnotationCursor(AnnotationHandle handle)
        {
            Cursor = AnnotationInteractionResolver.ResolveCursor(_annotationMode, _annotationTool, handle);
        }
        private void PictureBox1_PaintAnnotations(object sender, PaintEventArgs e)
        {
            if (HasCompositedResizePreview) return;
            Rectangle displayRect;
            Bitmap source;
            if (!TryGetDisplayImageRect(out displayRect, out source)) return;

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RenderAnnotationsToClient(e.Graphics, displayRect, source.Size, includePreview: true);
            if (_inlineTextEditor == null)
            {
                DrawHoverOverlay(e.Graphics, displayRect, source.Size);
                DrawSelectionOverlay(e.Graphics, displayRect, source.Size);
            }
        }

        private void RenderAnnotationsToImage(Graphics g, bool includePreview)
        {
            RenderAnnotationSequence(includePreview, shape => DrawAnnotationShape(g, shape, null, Size.Empty));
        }

        private void RenderAnnotationsToClient(Graphics g, Rectangle displayRect, Size sourceSize, bool includePreview)
        {
            var state = g.Save();
            try
            {
                // Export is clipped naturally by the source bitmap. Preview
                // must not paint annotations into letterbox/resize margins.
                g.SetClip(displayRect, CombineMode.Intersect);
                RenderAnnotationSequence(includePreview, shape =>
                {
                    if (!ReferenceEquals(shape, _inlineTextTarget)) DrawAnnotationShape(g, shape, displayRect, sourceSize);
                });
            }
            finally { g.Restore(state); }
        }

        private void RenderAnnotationSequence(bool includePreview, Action<AnnotationShape> renderShape)
        {
            foreach (var shape in _annotations)
                renderShape(shape);

            if (includePreview && _annotationPreview != null)
                renderShape(_annotationPreview);
        }
        private void DrawHoverOverlay(Graphics g, Rectangle displayRect, Size sourceSize)
        {
            if (!_annotationMode) return;
            if (_annotationDragging) return;
            var shape = GetHoveredAnnotation();
            if (shape == null) return;
            using (var pen = new Pen(Color.FromArgb(210, 255, 255, 255), 1.5f))
            {
                pen.DashStyle = DashStyle.Dot;
                DrawHoverShapeOverlay(g, pen, shape, displayRect, sourceSize);
            }
        }

        private void DrawSelectionOverlay(Graphics g, Rectangle displayRect, Size sourceSize)
        {
            if (!_annotationMode) return;
            var shape = GetSelectedAnnotation();
            if (shape == null) return;

            using (var dashPen = new Pen(Color.FromArgb(255, 255, 255, 255), 1f))
            using (var handleBrush = new SolidBrush(Color.White))
            using (var handlePen = new Pen(Color.FromArgb(255, 255, 138, 61), 1f))
            {
                dashPen.DashStyle = DashStyle.Dash;
                DrawSelectionShapeOverlay(g, dashPen, handleBrush, handlePen, shape, displayRect, sourceSize);
            }
        }

        private void DrawArrowHandle(Graphics g, Brush fill, Pen border, Point point)
        {
            var rect = AnnotationGeometry.GetHandleRect(point, AnnotationHandleVisualRadius);
            g.FillEllipse(fill, rect);
            g.DrawEllipse(border, rect);
        }

        private void DrawAnnotationShape(Graphics g, AnnotationShape shape, Rectangle? displayRect, Size sourceSize)
        {
            if (shape == null) return;
            if (displayRect.HasValue && shape.Kind != AnnotationShapeKind.Mosaic)
            {
                if (sourceSize.Width <= 0 || sourceSize.Height <= 0) return;
                // One source-space renderer is used for both export and the
                // vector preview, including pen widths and custom arrow caps.
                // Non-uniform resize applies the exact viewport transform too.
                var state = g.Save();
                try
                {
                    var viewport = displayRect.Value;
                    using (var transform = new Matrix(
                        viewport.Width / (float)sourceSize.Width, 0, 0,
                        viewport.Height / (float)sourceSize.Height, viewport.Left, viewport.Top))
                        g.MultiplyTransform(transform, MatrixOrder.Prepend);
                    DrawAnnotationShape(g, shape, null, Size.Empty);
                }
                finally { g.Restore(state); }
                return;
            }
            // Mosaic owns its own viewport sampling/compositing path.
            if (DrawExtendedAnnotationShape(g, shape, displayRect, sourceSize)) return;
            if (IsStrokeKind(shape.Kind))
            {
                DrawStrokeShape(g, shape);
                return;
            }
            AnnotationShapeRenderer.DrawShape(g, shape, displayRect, sourceSize, DrawRectangleAnnotationShape, DrawArrowAnnotationShape);
        }

        private AnnotationShape GetHoveredAnnotation()
        {
            if (_hoverAnnotationIndex < 0 || _hoverAnnotationIndex >= _annotations.Count) return null;
            if (_hoverAnnotationIndex == _selectedAnnotationIndex) return null;
            return _annotations[_hoverAnnotationIndex];
        }

        private AnnotationShape GetSelectedAnnotation()
        {
            if (_selectedAnnotationIndex < 0 || _selectedAnnotationIndex >= _annotations.Count) return null;
            return _annotations[_selectedAnnotationIndex];
        }

        private void DrawHoverShapeOverlay(Graphics g, Pen pen, AnnotationShape shape, Rectangle displayRect, Size sourceSize)
        {
            AnnotationShapeRenderer.DrawHoverOverlay(g, pen, shape, displayRect, sourceSize, GetShapeRect, GetShapeLine);
        }
        private void DrawSelectionShapeOverlay(Graphics g, Pen dashPen, Brush handleBrush, Pen handlePen, AnnotationShape shape, Rectangle displayRect, Size sourceSize)
        {
            AnnotationShapeRenderer.DrawSelectionOverlay(g, dashPen, handleBrush, handlePen, shape, displayRect, sourceSize, GetShapeRect, GetShapeLine, DrawArrowHandle, AnnotationHandleVisualRadius);
        }
        private void DrawRectangleAnnotationShape(Graphics g, AnnotationShape shape, Rectangle? displayRect, Size sourceSize)
        {
            AnnotationShapeRenderer.DrawRectangle(g, shape, displayRect, sourceSize, GetShapeRect, IsDrawableRect, CreateShapePen);
        }
        private void DrawArrowAnnotationShape(Graphics g, AnnotationShape shape, Rectangle? displayRect, Size sourceSize)
        {
            AnnotationShapeRenderer.DrawArrow(g, shape, displayRect, sourceSize, GetShapeLine, DrawFilledArrow, CreateShapePen);
        }
        private Rectangle GetShapeRect(AnnotationShape shape, Rectangle? displayRect, Size sourceSize)
        {
            return displayRect.HasValue
                ? ImageRectToClientRect(displayRect.Value, sourceSize, shape.Bounds)
                : shape.Bounds;
        }

        private void GetShapeLine(AnnotationShape shape, Rectangle? displayRect, Size sourceSize, out Point start, out Point end)
        {
            start = displayRect.HasValue
                ? ImagePointToClientPoint(displayRect.Value, sourceSize, shape.Start)
                : shape.Start;
            end = displayRect.HasValue
                ? ImagePointToClientPoint(displayRect.Value, sourceSize, shape.End)
                : shape.End;
        }

        private bool IsDrawableRect(Rectangle rect)
        {
            return rect.Width > 0 && rect.Height > 0;
        }

        private Pen CreateShapePen(AnnotationShape shape)
        {
            var pen = new Pen(shape.StrokeColor, Math.Max(2f, shape.StrokeWidth))
            {
                LineJoin = LineJoin.Round,
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };

            if (shape.Kind == AnnotationShapeKind.Arrow)
            {
                switch (shape.ArrowStyle)
                {
                    case AnnotationArrowStyle.Single:
                        pen.CustomEndCap = new AdjustableArrowCap(4, 6, true);
                        break;
                    case AnnotationArrowStyle.Double:
                        pen.CustomStartCap = new AdjustableArrowCap(4, 6, true);
                        pen.CustomEndCap = new AdjustableArrowCap(4, 6, true);
                        break;
                    case AnnotationArrowStyle.Line:
                    case AnnotationArrowStyle.Tapered:
                    case AnnotationArrowStyle.Block:
                        break;
                }
            }

            return pen;
        }

        private AnnotationShape CreateAnnotationShape(AnnotationTool tool, Point start, Point end)
        {
            var kind = tool == AnnotationTool.Arrow ? AnnotationShapeKind.Arrow :
                tool == AnnotationTool.Mosaic ? AnnotationShapeKind.Mosaic :
                tool == AnnotationTool.Ellipse ? AnnotationShapeKind.Ellipse :
                tool == AnnotationTool.Pen ? AnnotationShapeKind.Pen :
                tool == AnnotationTool.Highlighter ? AnnotationShapeKind.Highlighter : AnnotationShapeKind.Rectangle;
            return new AnnotationShape
            {
                Kind = kind,
                Start = start,
                End = end,
                StrokeColor = _annotationStrokeColor,
                FillColor = IsRectangleLike(kind) && _annotationRectangleStyle == AnnotationRectangleStyle.Outline ? Color.Transparent : _annotationFillColor,
                ArrowStyle = _annotationArrowStyle,
                RectangleStyle = _annotationRectangleStyle,
                StrokeWidth = _annotationStrokeWidth,
                FontSize = _annotationFontSize,
                FontFamily = _annotationFontFamily,
                TextOutlineColor = _annotationTextOutlineColor,
                TextBackground = _annotationTextBackground,
                StrokePoints = IsStrokeKind(kind) ? new List<Point> { start } : null,
                MosaicBlockSize = _annotationMosaicBlockSize
            };
        }

        private const int MaxStrokePoints = 4096;
        private const int MaxHighlighterPoints = 1024;
        private static bool IsStrokeKind(AnnotationShapeKind kind)
            => kind == AnnotationShapeKind.Pen || kind == AnnotationShapeKind.Highlighter;

        private static bool IsRectangleLike(AnnotationShapeKind kind)
            => kind == AnnotationShapeKind.Rectangle || kind == AnnotationShapeKind.Ellipse;

        // Returns false when the current gesture should finish. At the hard
        // cap the accepted endpoint is still drawn; later movement is ignored
        // until a new down event. Never silently discard geometric extrema.
        private static bool AppendStrokePoint(AnnotationShape shape, Point point)
        {
            var points = shape.StrokePoints as List<Point>;
            int limit = shape.Kind == AnnotationShapeKind.Highlighter ? MaxHighlighterPoints : MaxStrokePoints;
            if (points == null || points.Count >= limit) return false;
            if (points[points.Count - 1] == point) return true;
            if (points.Count >= 2 && IsCollinearContinuation(points[points.Count - 2], points[points.Count - 1], point))
                points.RemoveAt(points.Count - 1);
            if (points.Count >= limit - 1)
            {
                // Simplify only fresh, untouched samples. Thin lines keep
                // subpixel geometry. A thick translucent marker can safely
                // suppress 1–2 source pixels of jitter along a smooth trace.
                int frozen = Math.Min(shape.StrokeSimplifiedPrefix, points.Count - 1);
                if (shape.Kind == AnnotationShapeKind.Highlighter && shape.StrokeWidth >= 8)
                    SimplifyHighlighterTail(points, frozen, Math.Min(2d, shape.StrokeWidth / 8d));
                else
                {
                    int write = Math.Min(Math.Max(1, frozen + 1), points.Count);
                    int read = write;
                    while (read < points.Count)
                    {
                        if (read + 1 < points.Count &&
                            CanSimplifyStrokePoint(points[write - 1], points[read], points[read + 1]))
                        {
                            read++;
                            points[write++] = points[read++];
                        }
                        else points[write++] = points[read++];
                    }
                    if (write < points.Count) points.RemoveRange(write, points.Count - write);
                }
                // A prior simplified segment is never simplified again.
                shape.StrokeSimplifiedPrefix = points.Count - 1;
                shape.Start = shape.End = points[0];
                foreach (var retained in points)
                {
                    shape.Start = new Point(Math.Min(shape.Start.X, retained.X), Math.Min(shape.Start.Y, retained.Y));
                    shape.End = new Point(Math.Max(shape.End.X, retained.X), Math.Max(shape.End.Y, retained.Y));
                }
            }
            points.Add(point);
            shape.Start = new Point(Math.Min(shape.Start.X, point.X), Math.Min(shape.Start.Y, point.Y));
            shape.End = new Point(Math.Max(shape.End.X, point.X), Math.Max(shape.End.Y, point.Y));
            return points.Count < limit;
        }

        // Bounded Ramer-Douglas-Peucker over just the unsimplified suffix.
        // Every accepted segment is within tolerance of all its source
        // samples; a frozen prefix prevents accumulating approximation error.
        // Iterative traversal avoids recursive stack growth on a zigzag.
        private static void SimplifyHighlighterTail(List<Point> points, int frozen, double tolerance)
        {
            int count = points.Count - frozen;
            if (count < 3) return;
            var retain = new bool[count];
            retain[0] = retain[count - 1] = true;
            var ranges = new Stack<(int First, int Last)>(count);
            double threshold = tolerance * tolerance;
            // Keep meaningful local turns as mandatory anchors even if a
            // later global segment is nearly parallel to a repeated zigzag.
            // This both preserves extrema and avoids quadratic splitting of
            // the adversarial alternating path.
            int anchor = 0;
            for (int i = 1; i < count - 1; i++)
            {
                if (AnnotationGeometry.DistanceToSegmentSquared(points[frozen + i],
                    points[frozen + i - 1], points[frozen + i + 1]) <= threshold) continue;
                retain[i] = true;
                if (i - anchor > 1) ranges.Push((anchor, i));
                anchor = i;
            }
            if (count - 1 - anchor > 1) ranges.Push((anchor, count - 1));
            while (ranges.Count > 0)
            {
                var range = ranges.Pop();
                if (range.Last - range.First < 2) continue;
                int split = -1;
                double largest = threshold;
                var start = points[frozen + range.First];
                var end = points[frozen + range.Last];
                for (int i = range.First + 1; i < range.Last; i++)
                {
                    double distance = AnnotationGeometry.DistanceToSegmentSquared(points[frozen + i], start, end);
                    if (distance > largest) { largest = distance; split = i; }
                }
                if (split < 0) continue;
                retain[split] = true;
                ranges.Push((range.First, split));
                ranges.Push((split, range.Last));
            }
            int write = frozen + 1;
            for (int i = 1; i < count; i++)
                if (retain[i]) points[write++] = points[frozen + i];
            if (write < points.Count) points.RemoveRange(write, points.Count - write);
        }

        private static bool CanSimplifyStrokePoint(Point a, Point b, Point c)
        {
            double dx1 = (double)b.X - a.X, dy1 = (double)b.Y - a.Y;
            double dx2 = (double)c.X - b.X, dy2 = (double)c.Y - b.Y;
            if (dx1 * dx2 + dy1 * dy2 <= 0) return false; // Never remove a turn/reversal.
            return AnnotationGeometry.DistanceToSegmentSquared(b, a, c) <= 0.25;
        }

        private static bool IsCollinearContinuation(Point a, Point b, Point c)
        {
            long dx1 = (long)b.X - a.X, dy1 = (long)b.Y - a.Y;
            long dx2 = (long)c.X - b.X, dy2 = (long)c.Y - b.Y;
            return dx1 * dy2 == dy1 * dx2 && dx1 * dx2 + dy1 * dy2 > 0;
        }

        private static void DrawStrokeShape(Graphics g, AnnotationShape shape)
        {
            if (shape.StrokePoints == null || shape.StrokePoints.Count == 0) return;
            var points = shape.StrokePoints;
            float width = Math.Max(2, shape.StrokeWidth);
            var reduced = new List<Point>(points.Count);
            foreach (var point in points)
            {
                if (reduced.Count > 0 && reduced[reduced.Count-1] == point) continue;
                if (reduced.Count >= 2)
                {
                    var a = reduced[reduced.Count - 2];
                    var b = reduced[reduced.Count - 1];
                    if (IsCollinearContinuation(a, b, point))
                        reduced.RemoveAt(reduced.Count-1);
                }
                reduced.Add(point);
            }
            var color = shape.Kind == AnnotationShapeKind.Highlighter
                ? Color.FromArgb(95, shape.StrokeColor) : shape.StrokeColor;
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, width) { StartCap=LineCap.Round, EndCap=LineCap.Round, LineJoin=LineJoin.Round })
            {
                if(reduced.Count == 1)
                {
                    var p=AnnotationGeometry.OffsetPoint(reduced[0],shape.StrokeOffset);
                    g.FillEllipse(brush,p.X-width/2,p.Y-width/2,width,width);
                    return;
                }
                var line = new Point[reduced.Count];
                for(int i=0;i<line.Length;i++) line[i]=AnnotationGeometry.OffsetPoint(reduced[i],shape.StrokeOffset);
                if (shape.Kind == AnnotationShapeKind.Pen)
                {
                    g.DrawLines(pen,line);
                    return;
                }
                using (var path = new GraphicsPath(FillMode.Winding))
                {
                    path.AddLines(line);
                    path.Widen(pen);
                    path.FillMode=FillMode.Winding;
                    g.FillPath(brush,path);
                }
            }
        }

        private void DrawFilledArrow(Graphics g, AnnotationShape shape, Point start, Point end)
        {
            var points = AnnotationGeometry.GetFilledArrowPoints(shape, start, end);
            if (points.Length < 3) return;

            var oldSmoothing = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

            using (var brush = new SolidBrush(shape.StrokeColor))
            using (var pen = new Pen(shape.StrokeColor, 1.5f))
            using (var path = new System.Drawing.Drawing2D.GraphicsPath(
                System.Drawing.Drawing2D.FillMode.Winding))
            {
                pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                path.AddPolygon(points);

                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            g.SmoothingMode = oldSmoothing;
        }
        private bool IsAnnotationShapeUsable(AnnotationShape shape)
        {
            if (shape == null) return false;
            if (IsStrokeKind(shape.Kind)) return shape.StrokePoints != null && shape.StrokePoints.Count > 0;
            if (shape.Kind != AnnotationShapeKind.Arrow && !IsRectangleLike(shape.Kind))
                return IsExtendedAnnotationShapeUsable(shape);
            if (shape.Kind == AnnotationShapeKind.Arrow)
                return DistanceSquared(shape.Start, shape.End) >= 144;

            var bounds = shape.Bounds;
            return bounds.Width >= 8 && bounds.Height >= 8;
        }

        private static int DistanceSquared(Point a, Point b)
        {
            return AnnotationGeometry.DistanceSquared(a, b);
        }

        private bool TryGetDisplayImageRect(out Rectangle displayRect, out Bitmap source)
        {
            source = main_image ?? _originalImage as Bitmap;
            return AnnotationDisplayGeometry.TryGetDisplayImageRect(pictureBox1, source, out displayRect);
        }

        private bool TryClientToImagePoint(Point clientPoint, out Point imagePoint)
        {
            imagePoint = Point.Empty;
            Rectangle displayRect;
            Bitmap source;
            if (!TryGetDisplayImageRect(out displayRect, out source)) return false;
            return AnnotationDisplayGeometry.TryClientToImagePoint(displayRect, source.Size, clientPoint, out imagePoint);
        }

        private bool TryClientToImagePointClamped(Point clientPoint, out Point imagePoint)
        {
            imagePoint = Point.Empty;
            Rectangle displayRect;
            Bitmap source;
            if (!TryGetDisplayImageRect(out displayRect, out source)) return false;
            imagePoint = AnnotationDisplayGeometry.ClientToImagePointClamped(displayRect, source.Size, clientPoint);
            return true;
        }

        private Point ImagePointToClientPoint(Rectangle displayRect, Size sourceSize, Point imagePoint)
        {
            return AnnotationDisplayGeometry.ImagePointToClientPoint(displayRect, sourceSize, imagePoint);
        }

        private Rectangle ImageRectToClientRect(Rectangle displayRect, Size sourceSize, Rectangle imageRect)
        {
            return AnnotationDisplayGeometry.ImageRectToClientRect(displayRect, sourceSize, imageRect);
        }

    }
}

