using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Kiritori.Helpers
{
    // All application line icons share a 24-unit view box. Size is supplied by
    // the caller in physical pixels (16/18/20 DIP at the current window DPI).
    // The caller owns color and interaction state; there are no cached GDI objects.
    internal enum UiIconKind
    {
        None, Settings, Capture, Monitor, Video, Keyboard, History, Puzzle,
        Refresh, Sliders, Log, OpenImage, Folder, Copy, Delete, ScanText, Image,
        ImageMissing, Move, Rectangle, RectangleFilled, Ellipse, EllipseFilled,
        Arrow, ArrowDouble, ArrowLine, ArrowTapered, ArrowBlock, Text, TextOutline,
        TextBackground, Step, Mosaic, MosaicFine, MosaicMedium, MosaicCoarse,
        Pen, Highlighter, Save, More, Done, Undo, Redo, ChevronDown, Close, Info, Warning, Magnify, Exit, ExternalLink
    }

    internal static class UiIcon
    {
        private const float ViewBox = 24f;

        internal static void Draw(Graphics g, Rectangle bounds, UiIconKind kind, Color color, int sizePx)
        {
            if (g == null) throw new ArgumentNullException(nameof(g));
            if (kind == UiIconKind.None || sizePx <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return;
            int side = Math.Min(sizePx, Math.Min(bounds.Width, bounds.Height));
            float scale = side / ViewBox;
            var state = g.Save();
            try
            {
                g.TranslateTransform(bounds.Left + (bounds.Width - side) / 2f,
                    bounds.Top + (bounds.Height - side) / 2f);
                g.ScaleTransform(scale, scale);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var pen = new Pen(color, 2.05f)
                { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var brush = new SolidBrush(color))
                {
                    switch (kind)
                    {
                        case UiIconKind.Exit:
                            // Open-door exit arrow, not a system power action.
                            Lines(g, pen, 10, 3.5f, 4, 3.5f, 4, 20.5f, 10, 20.5f);
                            Lines(g, pen, 9, 12, 21, 12);
                            Lines(g, pen, 16.5f, 7.5f, 21, 12, 16.5f, 16.5f);
                            break;
                        case UiIconKind.Settings:
                            DrawGear(g, pen);
                            break;
                        case UiIconKind.Capture:
                            // Retain the user's dashed region and lower-right crosshair.
                            pen.DashPattern = new[] { 1.9f, 1.55f };
                            RoundRect(g, pen, 3, 3, 15, 15, 2);
                            pen.DashStyle = DashStyle.Solid;
                            Lines(g, pen, 19, 15, 19, 22);
                            Lines(g, pen, 15.5f, 18.5f, 22.5f, 18.5f);
                            break;
                        case UiIconKind.Monitor:
                            RoundRect(g, pen, 3, 4.5f, 18, 12.5f, 1.2f);
                            Lines(g, pen, 12, 17, 12, 21);
                            Lines(g, pen, 7.5f, 21, 16.5f, 21);
                            break;
                        case UiIconKind.Video:
                            RoundRect(g, pen, 3, 6, 13, 12, 1.4f);
                            Lines(g, pen, 16, 10, 21, 7, 21, 17, 16, 14);
                            break;
                        case UiIconKind.Keyboard:
                            RoundRect(g, pen, 2.5f, 5.5f, 19, 13, 2);
                            using (var keyPen = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            {
                                for (int row = 0; row < 2; row++)
                                    for (int col = 0; col < 5; col++)
                                        g.DrawLine(keyPen, 6 + col * 3, 9 + row * 3, 6.5f + col * 3, 9 + row * 3);
                                Lines(g, keyPen, 8.5f, 15.5f, 15.5f, 15.5f);
                            }
                            break;
                        case UiIconKind.History:
                            g.DrawArc(pen, 3.5f, 3.5f, 17, 17, 215, 320);
                            Lines(g, pen, 3.5f, 4.5f, 3.5f, 10, 9, 10);
                            Lines(g, pen, 12, 7, 12, 12, 15.5f, 14.5f);
                            break;
                        case UiIconKind.Puzzle:
                            // Single sturdy outline: jigsaw connector at top and right.
                            using (var path = new GraphicsPath())
                            {
                                path.AddLines(Points(4, 4, 9, 4));
                                path.AddBezier(9, 4, 8, 0.8f, 16, 0.8f, 15, 4);
                                path.AddLines(Points(15, 4, 20, 4, 20, 9));
                                path.AddBezier(20, 9, 23.2f, 8, 23.2f, 16, 20, 15);
                                path.AddLines(Points(20, 15, 20, 20, 15, 20));
                                path.AddBezier(15, 20, 16, 16.2f, 8, 16.2f, 9, 20);
                                path.AddLines(Points(9, 20, 4, 20, 4, 15));
                                path.AddBezier(4, 15, 7.8f, 16, 7.8f, 8, 4, 9);
                                path.CloseFigure();
                                g.DrawPath(pen, path);
                            }
                            break;
                        case UiIconKind.Refresh:
                            g.DrawArc(pen, 3.5f, 3.5f, 17, 17, 210, 140);
                            g.DrawArc(pen, 3.5f, 3.5f, 17, 17, 30, 140);
                            Lines(g, pen, 20, 3.5f, 20, 10, 13.5f, 10);
                            Lines(g, pen, 4, 20.5f, 4, 14, 10.5f, 14);
                            break;
                        case UiIconKind.Sliders:
                            Lines(g, pen, 3, 5, 8, 5); Lines(g, pen, 12, 5, 21, 5);
                            Lines(g, pen, 3, 12, 14, 12); Lines(g, pen, 18, 12, 21, 12);
                            Lines(g, pen, 3, 19, 6, 19); Lines(g, pen, 10, 19, 21, 19);
                            g.DrawEllipse(pen, 8, 3, 4, 4);
                            g.DrawEllipse(pen, 14, 10, 4, 4);
                            g.DrawEllipse(pen, 6, 17, 4, 4);
                            break;
                        case UiIconKind.Log:
                            Polygon(g, pen, 4.5f, 3, 14, 3, 19.5f, 8.5f, 19.5f, 21, 4.5f, 21);
                            Lines(g, pen, 14, 3, 14, 8.5f, 19.5f, 8.5f);
                            Lines(g, pen, 8, 12, 16, 12); Lines(g, pen, 8, 16, 15, 16);
                            break;
                        case UiIconKind.ExternalLink:
                            // External destination: open square and a northeast arrow.
                            Lines(g, pen, 11, 4, 4, 4, 4, 20, 20, 20, 20, 13);
                            Lines(g, pen, 11, 13, 21, 3);
                            Lines(g, pen, 14, 3, 21, 3, 21, 10);
                            break;
                        case UiIconKind.OpenImage:
                            // Distinct from Folder: picture frame with outgoing arrow.
                            Lines(g, pen, 12, 4, 3, 4, 3, 21, 20, 21, 20, 12);
                            Lines(g, pen, 13, 11, 21, 3);
                            Lines(g, pen, 15, 3, 21, 3, 21, 9);
                            g.FillEllipse(brush, 6.5f, 7, 3, 3);
                            Lines(g, pen, 3, 18, 8, 13, 12, 16.5f, 15.5f, 13.5f, 20, 18);
                            break;
                        case UiIconKind.Folder:
                            Polygon(g, pen, 3, 5, 9, 5, 11, 8, 21, 8, 21, 20, 3, 20);
                            break;
                        case UiIconKind.Copy:
                            Lines(g, pen, 8, 17, 3.5f, 17, 3.5f, 3.5f, 16, 3.5f, 16, 7.5f);
                            RoundRect(g, pen, 8, 8, 12.5f, 12.5f, 1.5f);
                            break;
                        case UiIconKind.Delete:
                            Lines(g, pen, 3.5f, 6, 20.5f, 6);
                            Lines(g, pen, 8, 6, 8, 3, 16, 3, 16, 6);
                            Lines(g, pen, 5.5f, 9, 6.5f, 21, 17.5f, 21, 18.5f, 9);
                            Lines(g, pen, 10, 10, 10, 17);
                            Lines(g, pen, 14, 10, 14, 17);
                            break;
                        case UiIconKind.ScanText:
                            Lines(g, pen, 3, 8, 3, 3, 8, 3);
                            Lines(g, pen, 16, 3, 21, 3, 21, 8);
                            Lines(g, pen, 21, 16, 21, 21, 16, 21);
                            Lines(g, pen, 8, 21, 3, 21, 3, 16);
                            Lines(g, pen, 8, 17, 12, 7, 16, 17);
                            Lines(g, pen, 9.5f, 13.5f, 14.5f, 13.5f);
                            break;
                        case UiIconKind.Image:
                        case UiIconKind.ImageMissing:
                            RoundRect(g, pen, 3, 4.5f, 18, 15, 2);
                            g.FillEllipse(brush, 6, 7, 3, 3);
                            Lines(g, pen, 3, 16, 8.5f, 11.5f, 12.5f, 15, 16, 11.5f, 21, 16);
                            if (kind == UiIconKind.ImageMissing) Lines(g, pen, 3, 21, 21, 3);
                            break;
                        case UiIconKind.Move:
                            Lines(g, pen, 12, 3, 12, 21); Lines(g, pen, 3, 12, 21, 12);
                            Lines(g, pen, 8.5f, 6.5f, 12, 3, 15.5f, 6.5f);
                            Lines(g, pen, 8.5f, 17.5f, 12, 21, 15.5f, 17.5f);
                            Lines(g, pen, 6.5f, 8.5f, 3, 12, 6.5f, 15.5f);
                            Lines(g, pen, 17.5f, 8.5f, 21, 12, 17.5f, 15.5f);
                            break;
                        case UiIconKind.Rectangle:
                        case UiIconKind.RectangleFilled:
                            if (kind == UiIconKind.RectangleFilled) g.FillRectangle(brush, 3.5f, 5, 17, 14);
                            else RoundRect(g, pen, 3.5f, 5, 17, 14, 0.8f);
                            break;
                        case UiIconKind.Ellipse:
                        case UiIconKind.EllipseFilled:
                            if (kind == UiIconKind.EllipseFilled) g.FillEllipse(brush, 3.5f, 5, 17, 14);
                            else g.DrawEllipse(pen, 3.5f, 5, 17, 14);
                            break;
                        case UiIconKind.Arrow:
                        case UiIconKind.ArrowDouble:
                        case UiIconKind.ArrowLine:
                            Lines(g, pen, 4, 20, 20, 4);
                            if (kind != UiIconKind.ArrowLine) Lines(g, pen, 12, 4, 20, 4, 20, 12);
                            if (kind == UiIconKind.ArrowDouble) Lines(g, pen, 4, 12, 4, 20, 12, 20);
                            break;
                        case UiIconKind.ArrowTapered:
                            g.FillPolygon(brush, Points(3, 21, 11, 10, 8, 7, 21, 3, 17, 16, 14, 13));
                            break;
                        case UiIconKind.ArrowBlock:
                            g.FillPolygon(brush, Points(2.5f, 18, 12, 8.5f, 8.5f, 5, 21, 3, 19, 15.5f, 15.5f, 12, 6, 21.5f));
                            break;
                        case UiIconKind.Text:
                            DrawText(g, pen, 0);
                            break;
                        case UiIconKind.TextOutline:
                            // Outlined letter, without a surrounding box (which means background).
                            Polygon(g, pen, 4, 5, 20, 5, 20, 9, 14.5f, 9,
                                14.5f, 20, 9.5f, 20, 9.5f, 9, 4, 9);
                            break;
                        case UiIconKind.TextBackground:
                            // Filled plate with a transparent letter, so it works with any theme color.
                            using (var plate = new GraphicsPath(FillMode.Alternate))
                            {
                                plate.AddRectangle(new RectangleF(3, 3, 18, 18));
                                plate.AddPolygon(Points(6, 6, 18, 6, 18, 9, 13.75f, 9,
                                    13.75f, 18, 10.25f, 18, 10.25f, 9, 6, 9));
                                g.FillPath(brush, plate);
                            }
                            break;
                        case UiIconKind.Step:
                            g.DrawEllipse(pen, 3, 3, 18, 18);
                            Lines(g, pen, 9, 9, 12, 7, 12, 17);
                            Lines(g, pen, 9, 17, 15, 17);
                            break;
                        case UiIconKind.Mosaic:
                        case UiIconKind.MosaicMedium:
                        case UiIconKind.MosaicFine:
                        case UiIconKind.MosaicCoarse:
                            int grid = kind == UiIconKind.MosaicCoarse ? 2 : kind == UiIconKind.MosaicFine ? 4 : 3;
                            float cell = 18f / grid;
                            for (int y = 0; y < grid; y++)
                                for (int x = 0; x < grid; x++)
                                    if ((x + y) % 2 == 0) g.FillRectangle(brush, 3 + x * cell, 3 + y * cell, cell, cell);
                            g.DrawRectangle(pen, 3, 3, 18, 18);
                            break;
                        case UiIconKind.Pen:
                            Polygon(g, pen, 3.5f, 20.5f, 5, 14.5f, 16.5f, 3, 21, 7.5f, 9.5f, 19);
                            Lines(g, pen, 14, 5.5f, 18.5f, 10);
                            break;
                        case UiIconKind.Highlighter:
                            Polygon(g, pen, 4, 21, 5, 16, 12.5f, 5.5f, 17, 2.5f, 21, 6.5f, 18, 11, 10, 18);
                            Lines(g, pen, 5, 16, 10, 18);
                            Lines(g, pen, 4, 21, 15, 21);
                            break;
                        case UiIconKind.Save:
                            Polygon(g, pen, 4, 3, 16, 3, 21, 8, 21, 21, 4, 21);
                            Lines(g, pen, 8, 3, 8, 9, 16, 9, 16, 3);
                            Lines(g, pen, 8, 21, 8, 14, 17, 14, 17, 21);
                            break;
                        case UiIconKind.More:
                            for (int i = 0; i < 3; i++) g.FillEllipse(brush, 4 + i * 7, 10.5f, 3, 3);
                            break;
                        case UiIconKind.Done:
                            Lines(g, pen, 4, 12, 9.5f, 17.5f, 20, 7);
                            break;
                        case UiIconKind.Undo:
                        case UiIconKind.Redo:
                            if (kind == UiIconKind.Redo)
                            {
                                g.TranslateTransform(ViewBox, 0);
                                g.ScaleTransform(-1, 1);
                            }
                            Lines(g, pen, 9, 4.5f, 3.5f, 10, 9, 15.5f);
                            using (var p = new GraphicsPath())
                            {
                                p.AddLine(4, 10, 14.5f, 10);
                                p.AddBezier(14.5f, 10, 22, 10, 22, 20, 14.5f, 20);
                                p.AddLine(14.5f, 20, 12, 20);
                                g.DrawPath(pen, p);
                            }
                            break;
                        case UiIconKind.ChevronDown:
                            Lines(g, pen, 6, 9, 12, 15, 18, 9);
                            break;
                        case UiIconKind.Close:
                            Lines(g, pen, 5, 5, 19, 19); Lines(g, pen, 19, 5, 5, 19);
                            break;
                        case UiIconKind.Info:
                        case UiIconKind.Warning:
                            g.DrawEllipse(pen, 3, 3, 18, 18);
                            if (kind == UiIconKind.Warning)
                            {
                                Lines(g, pen, 12, 7, 12, 13);
                                g.FillEllipse(brush, 10.95f, 15.8f, 2.1f, 2.1f);
                            }
                            else
                            {
                                g.FillEllipse(brush, 10.95f, 6.5f, 2.1f, 2.1f);
                                Lines(g, pen, 12, 11, 12, 17);
                            }
                            break;
                        case UiIconKind.Magnify:
                            g.DrawEllipse(pen, 3, 3, 13, 13);
                            Lines(g, pen, 14, 14, 21, 21);
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(kind));
                    }
                }
            }
            finally { g.Restore(state); }
        }

        private static void DrawText(Graphics g, Pen pen, float inset)
        {
            float x = 4 + inset;
            float y = 5 + inset;
            float end = 19 - inset;
            Lines(g, pen, x, y + 2, x, y, 24 - x, y, 24 - x, y + 2);
            Lines(g, pen, 12, y, 12, end);
            Lines(g, pen, 9 + inset / 2, end, 15 - inset / 2, end);
        }

        private static void DrawGear(Graphics g, Pen pen)
        {
            var pts = new PointF[32];
            for (int i = 0; i < pts.Length; i++)
            {
                double angle = (i * Math.PI * 2 / pts.Length) - Math.PI / 2;
                float r = i % 4 == 0 || i % 4 == 1 ? 9.7f : 7.8f;
                pts[i] = new PointF(12 + (float)Math.Cos(angle) * r, 12 + (float)Math.Sin(angle) * r);
            }
            g.DrawPolygon(pen, pts);
            g.DrawEllipse(pen, 9, 9, 6, 6);
        }

        private static void RoundRect(Graphics g, Pen pen, float x, float y, float width, float height, float radius)
        {
            using (var p = new GraphicsPath())
            {
                float d = 2 * radius;
                p.AddArc(x, y, d, d, 180, 90);
                p.AddArc(x + width - d, y, d, d, 270, 90);
                p.AddArc(x + width - d, y + height - d, d, d, 0, 90);
                p.AddArc(x, y + height - d, d, d, 90, 90);
                p.CloseFigure();
                g.DrawPath(pen, p);
            }
        }

        private static PointF[] Points(params float[] xy)
        {
            var points = new PointF[xy.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
            return points;
        }
        private static void Lines(Graphics g, Pen pen, params float[] xy) => g.DrawLines(pen, Points(xy));
        private static void Polygon(Graphics g, Pen pen, params float[] xy) => g.DrawPolygon(pen, Points(xy));
    }
}
