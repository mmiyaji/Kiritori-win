using System;
using System.Drawing;

namespace Kiritori
{
    public partial class SnapWindow
    {
        private static class AnnotationShapeRenderer
        {
            public static void DrawHoverOverlay(Graphics g, Pen pen, AnnotationShape shape, Rectangle displayRect, Size sourceSize, Func<AnnotationShape, Rectangle?, Size, Rectangle> getShapeRect, GetShapeLineDelegate getShapeLine)
            {
                if (shape.Kind != AnnotationShapeKind.Arrow)
                {
                    var rect = getShapeRect(shape, displayRect, sourceSize);
                    if (IsStrokeKind(shape.Kind))
                        rect.Inflate(Math.Max(2, (int)Math.Ceiling(shape.StrokeWidth * displayRect.Width / (2d * sourceSize.Width))),
                            Math.Max(2, (int)Math.Ceiling(shape.StrokeWidth * displayRect.Height / (2d * sourceSize.Height))));
                    if (rect.Width <= 0 || rect.Height <= 0) return;
                    g.DrawRectangle(pen, rect);
                    return;
                }

                getShapeLine(shape, displayRect, sourceSize, out var start, out var end);
                g.DrawLine(pen, start, end);
            }

            public static void DrawSelectionOverlay(Graphics g, Pen dashPen, Brush handleBrush, Pen handlePen, AnnotationShape shape, Rectangle displayRect, Size sourceSize, Func<AnnotationShape, Rectangle?, Size, Rectangle> getShapeRect, GetShapeLineDelegate getShapeLine, DrawArrowHandleDelegate drawArrowHandle, int handleRadius)
            {
                if (shape.Kind != AnnotationShapeKind.Arrow)
                {
                    var rect = getShapeRect(shape, displayRect, sourceSize);
                    if (IsStrokeKind(shape.Kind))
                        rect.Inflate(Math.Max(2, (int)Math.Ceiling(shape.StrokeWidth * displayRect.Width / (2d * sourceSize.Width))),
                            Math.Max(2, (int)Math.Ceiling(shape.StrokeWidth * displayRect.Height / (2d * sourceSize.Height))));
                    if (rect.Width <= 0 || rect.Height <= 0) return;
                    g.DrawRectangle(dashPen, rect);

                    if (IsStrokeKind(shape.Kind)) return; // Freehand selection supports moving, not destructive resampling.
                    foreach (var pair in AnnotationShapeHitTester.GetRectangleHandleRects(rect, handleRadius))
                    {
                        g.FillRectangle(handleBrush, pair.Value);
                        g.DrawRectangle(handlePen, pair.Value);
                    }
                    return;
                }

                getShapeLine(shape, displayRect, sourceSize, out var start, out var end);
                g.DrawLine(dashPen, start, end);
                drawArrowHandle(g, handleBrush, handlePen, start);
                drawArrowHandle(g, handleBrush, handlePen, end);
            }

            public static void DrawShape(Graphics g, AnnotationShape shape, Rectangle? displayRect, Size sourceSize, DrawShapeDelegate drawRectangle, DrawShapeDelegate drawArrow)
            {
                if (IsRectangleLike(shape.Kind))
                {
                    drawRectangle(g, shape, displayRect, sourceSize);
                    return;
                }

                drawArrow(g, shape, displayRect, sourceSize);
            }

            public static void DrawRectangle(Graphics g, AnnotationShape shape, Rectangle? displayRect, Size sourceSize, Func<AnnotationShape, Rectangle?, Size, Rectangle> getShapeRect, Func<Rectangle, bool> isDrawableRect, Func<AnnotationShape, Pen> createShapePen)
            {
                using (var pen = createShapePen(shape))
                using (var brush = new SolidBrush(shape.FillColor))
                {
                    var rect = getShapeRect(shape, displayRect, sourceSize);
                    if (!isDrawableRect(rect)) return;
                    if (shape.Kind == AnnotationShapeKind.Ellipse)
                    {
                        if (shape.RectangleStyle != AnnotationRectangleStyle.Outline) g.FillEllipse(brush, rect);
                        g.DrawEllipse(pen, rect);
                    }
                    else
                    {
                        if (shape.RectangleStyle != AnnotationRectangleStyle.Outline) g.FillRectangle(brush, rect);
                        g.DrawRectangle(pen, rect);
                    }
                }
            }

            public static void DrawArrow(Graphics g, AnnotationShape shape, Rectangle? displayRect, Size sourceSize, GetShapeLineDelegate getShapeLine, DrawFilledArrowDelegate drawFilledArrow, Func<AnnotationShape, Pen> createShapePen)
            {
                getShapeLine(shape, displayRect, sourceSize, out var start, out var end);
                if (shape.ArrowStyle == AnnotationArrowStyle.Tapered || shape.ArrowStyle == AnnotationArrowStyle.Block)
                {
                    drawFilledArrow(g, shape, start, end);
                    return;
                }

                using (var pen = createShapePen(shape))
                {
                    g.DrawLine(pen, start, end);
                }
            }
        }
    }
}
