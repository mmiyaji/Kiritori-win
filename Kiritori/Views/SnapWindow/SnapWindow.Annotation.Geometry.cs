using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class SnapWindow
    {
        private static class AnnotationDisplayGeometry
        {
            public static bool TryGetDisplayImageRect(PictureBox pictureBox, Bitmap source, out Rectangle displayRect)
            {
                displayRect = Rectangle.Empty;
                if (pictureBox == null || source == null) return false;

                var image = pictureBox.Image;
                if (image == null || image.Width <= 0 || image.Height <= 0) return false;
                var client = pictureBox.ClientRectangle;
                if (client.Width <= 0 || client.Height <= 0) return false;

                // Match PictureBox's actual image rectangle. After a resize commit,
                // Image is a resampled viewport bitmap in Normal mode; its dimensions
                // intentionally differ from the original annotation coordinate space.
                var padding = pictureBox.Padding;
                displayRect = new Rectangle(client.Left + padding.Left, client.Top + padding.Top,
                    client.Width - padding.Horizontal, client.Height - padding.Vertical);
                switch (pictureBox.SizeMode)
                {
                    case PictureBoxSizeMode.Normal:
                    case PictureBoxSizeMode.AutoSize:
                        displayRect.Size = image.Size;
                        break;
                    case PictureBoxSizeMode.CenterImage:
                        displayRect.X += (displayRect.Width - image.Width) / 2;
                        displayRect.Y += (displayRect.Height - image.Height) / 2;
                        displayRect.Size = image.Size;
                        break;
                    case PictureBoxSizeMode.Zoom:
                        // WinForms Zoom uses the full client rectangle and truncates
                        // the scaled dimensions, rather than rounding to nearest.
                        float scale = Math.Min((float)client.Width / image.Width, (float)client.Height / image.Height);
                        displayRect.Width = (int)(image.Width * scale);
                        displayRect.Height = (int)(image.Height * scale);
                        displayRect.X = (client.Width - displayRect.Width) / 2;
                        displayRect.Y = (client.Height - displayRect.Height) / 2;
                        break;
                    case PictureBoxSizeMode.StretchImage:
                        break;
                }
                return displayRect.Width > 0 && displayRect.Height > 0;
            }

            public static bool TryClientToImagePoint(Rectangle displayRect, Size sourceSize, Point clientPoint, out Point imagePoint)
            {
                imagePoint = Point.Empty;
                if (!displayRect.Contains(clientPoint)) return false;

                imagePoint = ClientToImagePointClamped(displayRect, sourceSize, clientPoint);
                return true;
            }

            public static Point ClientToImagePointClamped(Rectangle displayRect, Size sourceSize, Point clientPoint)
            {
                // Only use this after an in-image mouse down. Capture can deliver
                // continuation events outside the displayed image.
                int clientX = Math.Max(displayRect.Left, Math.Min(displayRect.Right - 1, clientPoint.X));
                int clientY = Math.Max(displayRect.Top, Math.Min(displayRect.Bottom - 1, clientPoint.Y));

                double ratioX = (double)(clientX - displayRect.X) / Math.Max(1, displayRect.Width);
                double ratioY = (double)(clientY - displayRect.Y) / Math.Max(1, displayRect.Height);
                int x = Math.Max(0, Math.Min(sourceSize.Width - 1, (int)Math.Round(ratioX * sourceSize.Width)));
                int y = Math.Max(0, Math.Min(sourceSize.Height - 1, (int)Math.Round(ratioY * sourceSize.Height)));
                return new Point(x, y);
            }

            public static Point ImagePointToClientPoint(Rectangle displayRect, Size sourceSize, Point imagePoint)
            {
                int x = displayRect.X + (int)Math.Round((double)imagePoint.X * displayRect.Width / Math.Max(1, sourceSize.Width));
                int y = displayRect.Y + (int)Math.Round((double)imagePoint.Y * displayRect.Height / Math.Max(1, sourceSize.Height));
                return new Point(x, y);
            }

            public static Rectangle ImageRectToClientRect(Rectangle displayRect, Size sourceSize, Rectangle imageRect)
            {
                // Round both edges, not width independently, so visible
                // handles stay on the transformed source-space boundaries.
                var leftTop = ImagePointToClientPoint(displayRect, sourceSize, imageRect.Location);
                var rightBottom = ImagePointToClientPoint(displayRect, sourceSize,
                    new Point(imageRect.Right, imageRect.Bottom));
                return new Rectangle(leftTop.X, leftTop.Y, Math.Max(1, rightBottom.X - leftTop.X),
                    Math.Max(1, rightBottom.Y - leftTop.Y));
            }

            public static PointF ImagePointToClientPointF(Rectangle displayRect, Size sourceSize, PointF point)
                => new PointF(displayRect.Left + point.X * displayRect.Width / Math.Max(1, sourceSize.Width),
                    displayRect.Top + point.Y * displayRect.Height / Math.Max(1, sourceSize.Height));

            public static int ScaleUiRadius(int logicalRadius, int dpi)
                => Math.Max(1, (int)Math.Round(logicalRadius * (dpi > 0 ? dpi : 96) / 96d));
        }

        private static class AnnotationShapeHitTester
        {
            public static AnnotationHandle HitTest(AnnotationShape shape, Point clientPoint,
                Rectangle displayRect, Size sourceSize, int handleRadius)
            {
                // Hit testing uses the real pointer in client pixels. A round
                // trip through integer source pixels is inaccurate at high zoom.
                if (shape.Kind == AnnotationShapeKind.Arrow)
                    return HitTestArrow(shape, clientPoint, displayRect, sourceSize, handleRadius);

                if (IsStrokeKind(shape.Kind))
                    return HitTestStroke(shape, clientPoint, displayRect, sourceSize, handleRadius);

                var rect = AnnotationDisplayGeometry.ImageRectToClientRect(displayRect, sourceSize, shape.Bounds);
                var hit = HitTestRectangle(rect, clientPoint, handleRadius);
                if (shape.Kind != AnnotationShapeKind.Ellipse || (hit != AnnotationHandle.Move && hit != AnnotationHandle.None))
                    return hit;
                return HitTestEllipseBody(shape, clientPoint, displayRect, sourceSize, handleRadius);
            }

            public static AnnotationHandle HitTestUnselected(AnnotationShape shape, Point clientPoint,
                Rectangle displayRect, Size sourceSize, int handleRadius)
            {
                // The bounding-box ellipse handles are visible only when selected.
                // Other existing tools retain their original hit behavior.
                return shape.Kind == AnnotationShapeKind.Ellipse
                    ? HitTestEllipseBody(shape, clientPoint, displayRect, sourceSize, handleRadius)
                    : HitTest(shape, clientPoint, displayRect, sourceSize, handleRadius);
            }

            private static AnnotationHandle HitTestEllipseBody(AnnotationShape shape, Point clientPoint,
                Rectangle displayRect, Size sourceSize, int handleRadius)
            {
                var rect = AnnotationDisplayGeometry.ImageRectToClientRect(displayRect, sourceSize, shape.Bounds);
                // Ellipse body follows the actual curved silhouette rather than
                // capturing large empty areas in the corners of its box.
                double radiusX = rect.Width / 2d + Math.Max(2, shape.StrokeWidth) * displayRect.Width / (2d * sourceSize.Width) + handleRadius / 3d;
                double radiusY = rect.Height / 2d + Math.Max(2, shape.StrokeWidth) * displayRect.Height / (2d * sourceSize.Height) + handleRadius / 3d;
                double dx = (clientPoint.X - rect.Left - rect.Width / 2d) / radiusX;
                double dy = (clientPoint.Y - rect.Top - rect.Height / 2d) / radiusY;
                return dx * dx + dy * dy <= 1d ? AnnotationHandle.Move : AnnotationHandle.None;
            }

            public static Dictionary<AnnotationHandle, Rectangle> GetRectangleHandleRects(Rectangle rect, int radius)
            {
                var size = radius * 2;
                var center = AnnotationGeometry.GetRectangleCenter(rect);
                return new Dictionary<AnnotationHandle, Rectangle>
                {
                    { AnnotationHandle.TopLeft, AnnotationGeometry.CreateHandleRect(rect.Left, rect.Top, radius, size) },
                    { AnnotationHandle.Top, AnnotationGeometry.CreateHandleRect(center.X, rect.Top, radius, size) },
                    { AnnotationHandle.TopRight, AnnotationGeometry.CreateHandleRect(rect.Right, rect.Top, radius, size) },
                    { AnnotationHandle.Right, AnnotationGeometry.CreateHandleRect(rect.Right, center.Y, radius, size) },
                    { AnnotationHandle.BottomRight, AnnotationGeometry.CreateHandleRect(rect.Right, rect.Bottom, radius, size) },
                    { AnnotationHandle.Bottom, AnnotationGeometry.CreateHandleRect(center.X, rect.Bottom, radius, size) },
                    { AnnotationHandle.BottomLeft, AnnotationGeometry.CreateHandleRect(rect.Left, rect.Bottom, radius, size) },
                    { AnnotationHandle.Left, AnnotationGeometry.CreateHandleRect(rect.Left, center.Y, radius, size) },
                };
            }

            private static AnnotationHandle HitTestStroke(AnnotationShape shape, Point point,
                Rectangle viewport, Size sourceSize, int handleRadius)
            {
                if (shape.StrokePoints == null || shape.StrokePoints.Count == 0) return AnnotationHandle.None;
                double sx = viewport.Width / (double)Math.Max(1, sourceSize.Width);
                double sy = viewport.Height / (double)Math.Max(1, sourceSize.Height);
                double radius = Math.Max(2, shape.StrokeWidth) / 2d;
                // Conservative hit tolerance for the transformed stroke and round caps.
                var tolerance = Math.Max(handleRadius, radius * Math.Max(sx, sy) + handleRadius * 0.3);
                var box = AnnotationDisplayGeometry.ImageRectToClientRect(viewport, sourceSize, shape.Bounds);
                box.Inflate((int)Math.Ceiling(tolerance), (int)Math.Ceiling(tolerance));
                if (!box.Contains(point)) return AnnotationHandle.None;
                PointF previous = PointF.Empty;
                for (int i = 0; i < shape.StrokePoints.Count; i++)
                {
                    var current = AnnotationDisplayGeometry.ImagePointToClientPointF(viewport, sourceSize,
                        AnnotationGeometry.OffsetPoint(shape.StrokePoints[i], shape.StrokeOffset));
                    if (i == 0 ? AnnotationGeometry.DistancePointSquared(point, current) <= tolerance * tolerance :
                        AnnotationGeometry.DistanceToSegmentSquared(point, previous, current) <= tolerance * tolerance)
                        return AnnotationHandle.Move;
                    previous = current;
                }
                return AnnotationHandle.None;
            }

            private static AnnotationHandle HitTestArrow(AnnotationShape shape, Point clientPoint,
                Rectangle displayRect, Size sourceSize, int handleRadius)
            {
                var start = AnnotationDisplayGeometry.ImagePointToClientPoint(displayRect, sourceSize, shape.Start);
                var end = AnnotationDisplayGeometry.ImagePointToClientPoint(displayRect, sourceSize, shape.End);
                bool nearStart = AnnotationGeometry.GetHandleRect(start, handleRadius).Contains(clientPoint);
                bool nearEnd = AnnotationGeometry.GetHandleRect(end, handleRadius).Contains(clientPoint);
                if (nearStart || nearEnd)
                    return nearStart && (!nearEnd || AnnotationGeometry.DistancePointSquared(clientPoint, start)
                        <= AnnotationGeometry.DistancePointSquared(clientPoint, end))
                        ? AnnotationHandle.ArrowStart : AnnotationHandle.ArrowEnd;

                var sourceStroke = Math.Max(2f, shape.StrokeWidth);
                var sx = displayRect.Width / (double)Math.Max(1, sourceSize.Width);
                var sy = displayRect.Height / (double)Math.Max(1, sourceSize.Height);
                var dx = (double)shape.End.X - shape.Start.X;
                var dy = (double)shape.End.Y - shape.Start.Y;
                var sourceLength = Math.Sqrt(dx * dx + dy * dy);
                var clientLength = Math.Sqrt(dx * dx * sx * sx + dy * dy * sy * sy);
                // Perpendicular stroke width under a non-uniform viewport
                // transform. Thick visible strokes remain clickable.
                var perpendicularScale = clientLength > 0
                    ? sx * sy * sourceLength / clientLength : Math.Max(sx, sy);
                var tolerance = Math.Max(handleRadius, sourceStroke * perpendicularScale / 2d + handleRadius * 0.3d);
                if (AnnotationGeometry.DistanceToSegmentSquared(clientPoint, start, end) <= tolerance * tolerance)
                    return AnnotationHandle.Move;

                // Include the rendered tapered polygon or the head(s) of a
                // regular capped arrow, not just its center line.
                PointF[] polygon;
                if (shape.ArrowStyle == AnnotationArrowStyle.Tapered || shape.ArrowStyle == AnnotationArrowStyle.Block)
                {
                    polygon = AnnotationGeometry.GetFilledArrowPoints(shape, shape.Start, shape.End);
                    if (ContainsTransformedPolygon(polygon, clientPoint, displayRect, sourceSize, handleRadius))
                        return AnnotationHandle.Move;
                }
                else if (shape.ArrowStyle == AnnotationArrowStyle.Single || shape.ArrowStyle == AnnotationArrowStyle.Double)
                {
                    polygon = AnnotationGeometry.GetArrowHeadPoints(shape.Start, shape.End, sourceStroke);
                    if (ContainsTransformedPolygon(polygon, clientPoint, displayRect, sourceSize, handleRadius))
                        return AnnotationHandle.Move;
                    if (shape.ArrowStyle == AnnotationArrowStyle.Double &&
                        ContainsTransformedPolygon(AnnotationGeometry.GetArrowHeadPoints(shape.End, shape.Start, sourceStroke),
                            clientPoint, displayRect, sourceSize, handleRadius))
                        return AnnotationHandle.Move;
                }
                return AnnotationHandle.None;
            }

            private static bool ContainsTransformedPolygon(PointF[] polygon, Point point, Rectangle displayRect,
                Size sourceSize, int radius)
            {
                if (polygon.Length < 3) return false;
                for (int i = 0; i < polygon.Length; i++)
                    polygon[i] = AnnotationDisplayGeometry.ImagePointToClientPointF(displayRect, sourceSize, polygon[i]);
                return AnnotationGeometry.IsPointInOrNearPolygon(point, polygon, radius * 0.35d);
            }

            private static AnnotationHandle HitTestRectangle(Rectangle rect, Point clientPoint, int handleRadius)
            {
                // At small zoom several hit areas may overlap. Choose the
                // nearest visible anchor rather than whichever was enumerated first.
                var nearest = AnnotationHandle.None;
                double bestDistance = double.MaxValue;
                foreach (var pair in GetRectangleHandleRects(rect, handleRadius))
                {
                    if (!pair.Value.Contains(clientPoint)) continue;
                    var center = AnnotationGeometry.GetRectangleCenter(pair.Value);
                    var distance = AnnotationGeometry.DistancePointSquared(clientPoint, center);
                    if (distance >= bestDistance) continue;
                    bestDistance = distance;
                    nearest = pair.Key;
                }
                if (nearest != AnnotationHandle.None) return nearest;
                return rect.Contains(clientPoint) ? AnnotationHandle.Move : AnnotationHandle.None;
            }
        }

        private static class AnnotationInteractionResolver
        {
            public static AnnotationInteraction GetInteractionForHit(AnnotationShapeKind kind, AnnotationHandle handle)
            {
                if (kind == AnnotationShapeKind.Arrow)
                {
                    if (handle == AnnotationHandle.ArrowStart) return AnnotationInteraction.EditArrowStart;
                    if (handle == AnnotationHandle.ArrowEnd) return AnnotationInteraction.EditArrowEnd;
                    return AnnotationInteraction.MoveArrow;
                }

                return IsStrokeKind(kind) || handle == AnnotationHandle.Move ? AnnotationInteraction.MoveRectangle : AnnotationInteraction.ResizeRectangle;
            }

            public static Cursor ResolveCursor(bool annotationMode, AnnotationTool tool, AnnotationHandle handle)
            {
                if (!annotationMode) return Cursors.Default;

                switch (handle)
                {
                    case AnnotationHandle.TopLeft:
                    case AnnotationHandle.BottomRight:
                        return Cursors.SizeNWSE;
                    case AnnotationHandle.TopRight:
                    case AnnotationHandle.BottomLeft:
                        return Cursors.SizeNESW;
                    case AnnotationHandle.Top:
                    case AnnotationHandle.Bottom:
                        return Cursors.SizeNS;
                    case AnnotationHandle.Left:
                    case AnnotationHandle.Right:
                        return Cursors.SizeWE;
                    case AnnotationHandle.Move:
                        return Cursors.SizeAll;
                    case AnnotationHandle.ArrowStart:
                    case AnnotationHandle.ArrowEnd:
                        return Cursors.Hand;
                    default:
                        return tool == AnnotationTool.Move ? Cursors.SizeAll : Cursors.Cross;
                }
            }
        }

        private static class AnnotationShapeMutator
        {
            public static void ApplyRectangleBounds(AnnotationShape shape, Rectangle bounds)
            {
                shape.Start = bounds.Location;
                shape.End = new Point(bounds.Right, bounds.Bottom);
            }

            public static Point GetDragOffset(Point origin, Point current)
            {
                return new Point(current.X - origin.X, current.Y - origin.Y);
            }

            public static void MoveArrow(AnnotationShape shape, Point originStart, Point originEnd, Point dragOffset)
            {
                shape.Start = AnnotationGeometry.OffsetPoint(originStart, dragOffset);
                shape.End = AnnotationGeometry.OffsetPoint(originEnd, dragOffset);
            }

            public static void SetArrowEndpoint(AnnotationShape shape, Point imagePoint, bool editStart)
            {
                if (editStart)
                    shape.Start = imagePoint;
                else
                    shape.End = imagePoint;
            }
        }

        private static class AnnotationSelectionState
        {
            public static int NormalizeIndex(int index, int count)
            {
                if (count <= 0) return -1;
                return index >= count ? count - 1 : index;
            }

            public static bool TryGetShape(IList<AnnotationShape> annotations, int index, out AnnotationShape shape)
            {
                shape = GetShapeOrNull(annotations, index);
                return shape != null;
            }

            public static AnnotationShape GetHoveredShape(IList<AnnotationShape> annotations, int hoverIndex, int selectedIndex)
            {
                if (hoverIndex == selectedIndex) return null;
                return GetShapeOrNull(annotations, hoverIndex);
            }

            public static AnnotationShape GetShapeOrNull(IList<AnnotationShape> annotations, int index)
            {
                if (annotations == null || index < 0 || index >= annotations.Count) return null;
                return annotations[index];
            }
        }

        private static class AnnotationGeometry
        {
            public static Rectangle GetMovedRectangleBounds(Rectangle originBounds, Point dragOffset)
            {
                return new Rectangle(originBounds.X + dragOffset.X, originBounds.Y + dragOffset.Y, originBounds.Width, originBounds.Height);
            }

            public static Rectangle GetResizedRectangleBounds(Rectangle originBounds, Point imagePoint, AnnotationHandle handle)
            {
                var left = originBounds.Left;
                var top = originBounds.Top;
                var right = originBounds.Right;
                var bottom = originBounds.Bottom;

                switch (handle)
                {
                    case AnnotationHandle.TopLeft:
                        left = imagePoint.X;
                        top = imagePoint.Y;
                        break;
                    case AnnotationHandle.Top:
                        top = imagePoint.Y;
                        break;
                    case AnnotationHandle.TopRight:
                        right = imagePoint.X;
                        top = imagePoint.Y;
                        break;
                    case AnnotationHandle.Right:
                        right = imagePoint.X;
                        break;
                    case AnnotationHandle.BottomRight:
                        right = imagePoint.X;
                        bottom = imagePoint.Y;
                        break;
                    case AnnotationHandle.Bottom:
                        bottom = imagePoint.Y;
                        break;
                    case AnnotationHandle.BottomLeft:
                        left = imagePoint.X;
                        bottom = imagePoint.Y;
                        break;
                    case AnnotationHandle.Left:
                        left = imagePoint.X;
                        break;
                }

                return Rectangle.FromLTRB(Math.Min(left, right), Math.Min(top, bottom), Math.Max(left, right), Math.Max(top, bottom));
            }

            public static Point OffsetPoint(Point point, Point offset)
            {
                return new Point(point.X + offset.X, point.Y + offset.Y);
            }

            public static bool IsPointNearSegment(Point point, Point start, Point end, int thresholdSquared)
            {
                return DistancePointToSegmentSquared(point, start, end) <= thresholdSquared;
            }

            public static Rectangle GetHandleRect(Point center, int radius)
            {
                return new Rectangle(center.X - radius, center.Y - radius, radius * 2, radius * 2);
            }

            public static Rectangle CreateHandleRect(int centerX, int centerY, int radius, int size)
            {
                return new Rectangle(centerX - radius, centerY - radius, size, size);
            }

            public static Point GetRectangleCenter(Rectangle rect)
            {
                return new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            }

            public static double DistancePointSquared(PointF a, PointF b)
            {
                double dx = (double)a.X - b.X, dy = (double)a.Y - b.Y;
                return dx * dx + dy * dy;
            }

            public static double DistanceToSegmentSquared(PointF point, PointF start, PointF end)
            {
                double dx = (double)end.X - start.X, dy = (double)end.Y - start.Y;
                double lengthSquared = dx * dx + dy * dy;
                if (lengthSquared <= 0d) return DistancePointSquared(point, start);
                double t = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / lengthSquared;
                t = Math.Max(0d, Math.Min(1d, t));
                double px = point.X - (start.X + t * dx), py = point.Y - (start.Y + t * dy);
                return px * px + py * py;
            }

            public static bool IsPointInOrNearPolygon(PointF point, PointF[] polygon, double margin)
            {
                bool inside = false;
                for (int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++)
                {
                    var a = polygon[j]; var b = polygon[i];
                    if (DistanceToSegmentSquared(point, a, b) <= margin * margin) return true;
                    if ((a.Y > point.Y) != (b.Y > point.Y) &&
                        point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                        inside = !inside;
                }
                return inside;
            }

            // These source-space points are also used by the actual tapered
            // renderer; hit geometry stays synchronized with the export.
            public static PointF[] GetFilledArrowPoints(AnnotationShape shape, Point start, Point end)
                => shape.ArrowStyle == AnnotationArrowStyle.Block ? GetBlockArrowPoints(shape, start, end) : GetTaperedArrowPoints(shape, start, end);

            private static PointF[] GetBlockArrowPoints(AnnotationShape shape, Point start, Point end)
            {
                double dx = (double)end.X - start.X, dy = (double)end.Y - start.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1d) return Array.Empty<PointF>();
                double ux = dx / length, uy = dy / length, nx = -uy, ny = ux;
                PointF P(double along, double side) => new PointF(
                    (float)(start.X + ux * along + nx * side), (float)(start.Y + uy * along + ny * side));
                double headLength = Math.Min(length * 0.36d, Math.Min(length * 0.28d, shape.StrokeWidth * 12d));
                double headStart = length - headLength;
                double headHalfWidth = Math.Min(shape.StrokeWidth * 3.5d, headLength * 0.65d);
                double bodyHalfWidth = Math.Min(shape.StrokeWidth * 1.45d, headHalfWidth * 0.48d);
                return new[] { P(0, -bodyHalfWidth), P(headStart, -bodyHalfWidth), P(headStart, -headHalfWidth),
                    P(length, 0), P(headStart, headHalfWidth), P(headStart, bodyHalfWidth), P(0, bodyHalfWidth) };
            }

            public static PointF[] GetTaperedArrowPoints(AnnotationShape shape, Point start, Point end)
            {
                double dx = (double)end.X - start.X, dy = (double)end.Y - start.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1d) return Array.Empty<PointF>();
                double ux = dx / length, uy = dy / length, nx = -uy, ny = ux;
                PointF P(double along, double side) => new PointF(
                    (float)(start.X + ux * along + nx * side), (float)(start.Y + uy * along + ny * side));
                double headLength = Math.Min(Math.Max(length * 0.22d, shape.StrokeWidth * 9.0d), length * 0.36d);
                double headStart = length - headLength;
                double bodyHalfWidthFront = Math.Min(Math.Max(length * 0.026d, shape.StrokeWidth * 2.2d), headLength * 0.22d);
                double notchDepth = Math.Min(Math.Max(length * 0.028d, shape.StrokeWidth * 1.8d), headLength * 0.16d);
                double barbOuter = Math.Min(Math.Max(length * 0.095d, shape.StrokeWidth * 5.0d), headLength * 0.42d);
                double barbAlong = headStart - notchDepth;
                return new[] { P(0, 0), P(headStart, -bodyHalfWidthFront), P(barbAlong, -barbOuter),
                    P(length, 0), P(barbAlong, barbOuter), P(headStart, bodyHalfWidthFront) };
            }

            public static PointF[] GetArrowHeadPoints(Point start, Point tip, float stroke)
            {
                double dx = (double)tip.X - start.X, dy = (double)tip.Y - start.Y;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1d) return Array.Empty<PointF>();
                double ux = dx / length, uy = dy / length;
                // Matches AdjustableArrowCap(4, 6, true) in source pen units.
                double depth = 6d * stroke, halfWidth = 2d * stroke;
                double x = tip.X - ux * depth, y = tip.Y - uy * depth;
                return new[] { new PointF(tip.X, tip.Y),
                    new PointF((float)(x - uy * halfWidth), (float)(y + ux * halfWidth)),
                    new PointF((float)(x + uy * halfWidth), (float)(y - ux * halfWidth)) };
            }

            public static int DistanceSquared(Point a, Point b)
            {
                var dx = a.X - b.X;
                var dy = a.Y - b.Y;
                return (dx * dx) + (dy * dy);
            }

            private static int DistancePointToSegmentSquared(Point point, Point start, Point end)
            {
                var dx = end.X - start.X;
                var dy = end.Y - start.Y;
                if (dx == 0 && dy == 0) return DistanceSquared(point, start);

                var t = ((point.X - start.X) * dx + (point.Y - start.Y) * dy) / (double)((dx * dx) + (dy * dy));
                t = Math.Max(0d, Math.Min(1d, t));
                var projX = start.X + (t * dx);
                var projY = start.Y + (t * dy);
                var px = point.X - projX;
                var py = point.Y - projY;
                return (int)Math.Round((px * px) + (py * py));
            }
        }
    }
}
