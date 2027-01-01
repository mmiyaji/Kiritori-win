using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;

// In-memory fixture exercising the production preview/export and hit-test
// entry points. No displayed window, capture, real clipboard or user files.
internal static class AnnotationScaleProbe
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Type _snapType, _shapeType, _hitType, _displayType;
    private static Form _snap;
    private static IList _shapes;
    private static readonly Size Source = new Size(400, 240);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var asm = Assembly.LoadFrom(System.IO.Path.GetFullPath(args[0]));
            var optionsType = asm.GetType("Kiritori.Services.Logging.LoggerOptions", true);
            var options = Activator.CreateInstance(optionsType);
            optionsType.GetField("Enabled").SetValue(options, false);
            asm.GetType("Kiritori.Services.Logging.Log", true).GetMethod("Configure").Invoke(null, new[] { options });
            Application.EnableVisualStyles();
            _snapType = asm.GetType("Kiritori.SnapWindow", true);
            _shapeType = _snapType.GetNestedType("AnnotationShape", BindingFlags.NonPublic);
            _hitType = _snapType.GetNestedType("AnnotationShapeHitTester", BindingFlags.NonPublic);
            _displayType = _snapType.GetNestedType("AnnotationDisplayGeometry", BindingFlags.NonPublic);
            using (_snap = (Form)Activator.CreateInstance(_snapType, new object[] { null }))
            {
                var image = new Bitmap(Source.Width, Source.Height);
                using (var g = Graphics.FromImage(image)) g.Clear(Color.White);
                Call("SetImageAndResetZoom", image, null);
                _shapes = (IList)_snapType.GetField("_annotations", All).GetValue(_snap);
                foreach (var style in new[] { "Line", "Single", "Double", "Tapered", "Block" })
                    VerifyShape("Arrow", style);
                VerifyShape("Rectangle", "Outline");
                VerifyShape("Rectangle", "Filled");
                VerifyShape("Text", null);
                VerifyShape("Step", null);
                VerifyHitTests();
                VerifySelectionEntryAndClipping();
                Require(!_snap.Visible, "Probe unexpectedly displayed UI");
            }
            Console.WriteLine("PASS: production vector preview/export, DPI/zoom client hit geometry");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }

    private static object Call(string method, params object[] args)
    {
        return _snapType.GetMethod(method, All).Invoke(_snap, args);
    }
    private static void Set(object shape, string field, object value)
    {
        _shapeType.GetField(field, All).SetValue(shape, value);
    }
    private static void SetEnum(object shape, string field, string value)
    {
        var f = _shapeType.GetField(field, All);
        f.SetValue(shape, Enum.Parse(f.FieldType, value));
    }
    private static object Shape(string kind, string style, Point start, Point end, int stroke)
    {
        var shape = Activator.CreateInstance(_shapeType, true);
        SetEnum(shape, "Kind", kind);
        Set(shape, "Start", start);
        Set(shape, "End", end);
        Set(shape, "StrokeWidth", stroke);
        Set(shape, "StrokeColor", Color.Red);
        Set(shape, "FillColor", Color.FromArgb(48, Color.Red));
        Set(shape, "FontSize", 24);
        Set(shape, "FontFamily", "Segoe UI");
        Set(shape, "TextOutlineColor", Color.Black);
        if (kind == "Arrow") SetEnum(shape, "ArrowStyle", style);
        if (kind == "Rectangle") SetEnum(shape, "RectangleStyle", style);
        if (kind == "Text") { Set(shape, "Text", "Scale"); Call("UpdateTextShapeBounds", shape); }
        if (kind == "Step")
        {
            Set(shape, "StepNumber", 3);
            _snapType.GetMethod("PositionStepShape", All).Invoke(null, new object[] { shape, start });
        }
        return shape;
    }
    private static bool Red(Color color) { return color.R > 160 && color.G < 125 && color.B < 125; }
    private static Rectangle Bounds(Bitmap bmp)
    {
        int left = bmp.Width, top = bmp.Height, right = -1, bottom = -1;
        for (int y = 0; y < bmp.Height; y++)
        for (int x = 0; x < bmp.Width; x++)
            if (Red(bmp.GetPixel(x, y)))
            {
                left = Math.Min(left, x); top = Math.Min(top, y);
                right = Math.Max(right, x); bottom = Math.Max(bottom, y);
            }
        Require(right >= left && bottom >= top, "No red shape pixels");
        return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }
    private static void VerifyShape(string kind, string style)
    {
        _shapes.Clear();
        Point start = new Point(80, 100);
        Point end = kind == "Arrow" ? new Point(320, 100) : new Point(320, 190);
        if (kind == "Step") start = new Point(200, 120);
        var shape = Shape(kind, style, start, end, 12);
        _shapes.Add(shape);
        using (var exported = (Bitmap)Call("GetCurrentBitmapClone"))
        {
            var imageExtent = Bounds(exported);
            foreach (var size in new[] { new Size(200, 120), new Size(400, 240),
                new Size(800, 480), new Size(800, 120) })
            {
                var rect = new Rectangle(new Point(17, 23), size);
                using (var preview = new Bitmap(rect.Right + 11, rect.Bottom + 11))
                {
                    using (var g = Graphics.FromImage(preview))
                    {
                        g.Clear(Color.White);
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        Call("RenderAnnotationsToClient", g, rect, Source, false);
                    }
                    var actual = Bounds(preview);
                    double sx = rect.Width / (double)Source.Width, sy = rect.Height / (double)Source.Height;
                    double left = rect.Left + imageExtent.Left * sx, top = rect.Top + imageExtent.Top * sy;
                    double right = rect.Left + imageExtent.Right * sx, bottom = rect.Top + imageExtent.Bottom * sy;
                    // Allow antialias rasterization / font hinting by a few px.
                    Require(Math.Abs(actual.Left - left) <= 4 && Math.Abs(actual.Right - right) <= 4 &&
                        Math.Abs(actual.Top - top) <= 4 && Math.Abs(actual.Bottom - bottom) <= 4,
                        kind + "/" + style + ": preview extent differs from transformed export at " + size +
                        "; export=" + imageExtent + " preview=" + actual);
                    if (kind == "Arrow" && style == "Line")
                    {
                        int x = rect.Left + (int)(200 * sx), center = rect.Top + (int)(100 * sy);
                        int pixels = 0;
                        for (int y = center - 30; y <= center + 30; y++) if (Red(preview.GetPixel(x, y))) pixels++;
                        Require(Math.Abs(pixels - 12 * sy) <= 2, "Line width does not scale: " + pixels + " at " + size);
                    }
                    Require(preview.GetPixel(2, 2).ToArgb() == Color.White.ToArgb(), "Preview painted outside viewport");
                }
            }
        }
        Console.WriteLine("PASS: " + kind + "/" + style + " matches export at 50%, 100%, 200%, 200%x50%");
    }

    private static string Hit(object shape, Point point, Rectangle rect, int radius)
    {
        return _hitType.GetMethod("HitTest", All).Invoke(null,
            new object[] { shape, point, rect, Source, radius }).ToString();
    }
    private static Point Map(Point point, Rectangle rect)
    {
        return (Point)_displayType.GetMethod("ImagePointToClientPoint", All).Invoke(null,
            new object[] { rect, Source, point });
    }
    private static void VerifyHitTests()
    {
        var thin = Shape("Arrow", "Line", new Point(50, 120), new Point(350, 120), 2);
        int hitRadius = (int)_displayType.GetMethod("ScaleUiRadius", All).Invoke(null, new object[] { 10, 96 });
        Require(hitRadius == 10, "100% DPI radius changed");
        Require((int)_displayType.GetMethod("ScaleUiRadius", All).Invoke(null, new object[] { 10, 144 }) == 15, "150% DPI hit radius wrong");
        Require((int)_displayType.GetMethod("ScaleUiRadius", All).Invoke(null, new object[] { 4, 144 }) == 6, "150% DPI visual handle radius wrong");
        foreach (var size in new[] { new Size(200, 120), new Size(400, 240), new Size(800, 480), new Size(800, 120) })
        {
            var rect = new Rectangle(new Point(17, 23), size);
            var center = Map(new Point(200, 120), rect);
            Require(Hit(thin, new Point(center.X, center.Y + 9), rect, hitRadius) == "Move", "Thin line hit shrank at " + size);
            Require(Hit(thin, new Point(center.X, center.Y + 18), rect, hitRadius) == "None", "Thin line hit grew at " + size);
            var endpoint = Map(new Point(350, 120), rect);
            Require(Hit(thin, new Point(endpoint.X + 8, endpoint.Y), rect, hitRadius) == "ArrowEnd", "Endpoint no longer aligns with client handle");
            var box = Shape("Rectangle", "Outline", new Point(50, 40), new Point(350, 200), 2);
            var corner = Map(new Point(350, 40), rect);
            Require(Hit(box, new Point(corner.X + 7, corner.Y), rect, hitRadius) == "TopRight", "Rectangle anchor no longer aligns with rendered corner");
        }
        // Overlap at tiny zoom: nearest anchor wins, not first dictionary entry.
        var tinyRect = new Rectangle(0, 0, 40, 24);
        var tinyBox = Shape("Rectangle", "Outline", new Point(50, 40), new Point(150, 140), 2);
        Require(Hit(tinyBox, Map(new Point(150, 40), tinyRect), tinyRect, 10) == "TopRight", "Overlapping rectangle handles selected the wrong anchor");
        var longRect = new Rectangle(0, 0, Source.Width, Source.Height);
        var arrow = Shape("Arrow", "Single", new Point(80, 120), new Point(320, 120), 12);
        Require(Hit(arrow, new Point(260, 138), longRect, 10) == "Move", "Visible wide arrowhead is not clickable");
        var taper = Shape("Arrow", "Tapered", new Point(40, 120), new Point(360, 120), 12);
                _shapes.Clear(); _shapes.Add(taper);
        using (var export = (Bitmap)Call("GetCurrentBitmapClone"))
        {
            // The tapered polygon is concave. Pick a confirmed visible
            // head pixel well outside the center-line tolerance.
            var candidate = Point.Empty;
            for (int y = 135; y < 170 && candidate.IsEmpty; y++)
                for (int x = 230; x < 300; x++)
                    if (Red(export.GetPixel(x, y))) { candidate = new Point(x, y); break; }
            Require(!candidate.IsEmpty, "Taper fixture did not have a wide head");
            Require(Hit(taper, candidate, longRect, 10) == "Move", "Visible tapered polygon is not clickable at " + candidate);
        }
        var block = Shape("Arrow", "Block", new Point(40, 120), new Point(360, 120), 12);
        _shapes.Clear(); _shapes.Add(block);
        using (var export = (Bitmap)Call("GetCurrentBitmapClone"))
        {
            // Test a visible block shaft and barb beyond the center-line-only tolerance.
            var shaft = new Point(160, 135);
            var barb = new Point(278, 145);
            Require(Red(export.GetPixel(shaft.X, shaft.Y)) && Hit(block, shaft, longRect, 10) == "Move", "Visible block shaft is not clickable");
            Require(Red(export.GetPixel(barb.X, barb.Y)) && Hit(block, barb, longRect, 10) == "Move", "Visible block head is not clickable");
            Require(Hit(block, new Point(160, 160), longRect, 10) == "None", "Block hit extended outside visible shaft");
        }
        Console.WriteLine("PASS: DPI-scaled fixed client handles, line tolerance, wide heads, overlap selection");
    }
    private static void VerifySelectionEntryAndClipping()
    {
        _shapes.Clear();
        var selected = Shape("Rectangle", "Outline", new Point(100, 0), new Point(250, 100), 12);
        var overlapping = Shape("Rectangle", "Outline", new Point(90, 0), new Point(200, 80), 2);
        _shapes.Add(selected); _shapes.Add(overlapping);
        var selection = _snapType.GetField("_selectedAnnotationIndex", All);
        selection.SetValue(_snap, 0);
        var picture = (PictureBox)_snapType.GetField("pictureBox1", All).GetValue(_snap);
        picture.Size = new Size(600, 600);
        picture.SizeMode = PictureBoxSizeMode.Zoom;
        var geometry = new object[] { Rectangle.Empty, null };
        Require((bool)Call("TryGetDisplayImageRect", geometry), "No actual PictureBox display bounds");
        var rect = (Rectangle)geometry[0];
        var corner = Map(new Point(100, 0), rect);
        var outside = new Point(corner.X, corner.Y - 3);
        var handleType = _snapType.GetNestedType("AnnotationHandle", BindingFlags.NonPublic);
        var hitArgs = new object[] { outside, -1, Enum.Parse(handleType, "None") };
        Require((bool)Call("TryHitAnnotation", hitArgs) && (int)hitArgs[1] == 0 &&
            hitArgs[2].ToString() == "TopLeft", "Visible selected handle in margin was not hit");
        selection.SetValue(_snap, -1);
        Require(!(bool)Call("TryHitAnnotation", hitArgs), "Blank letterbox was treated as unselected image content");
        selection.SetValue(_snap, 0);
        hitArgs[0] = corner;
        Require((bool)Call("TryHitAnnotation", hitArgs) && (int)hitArgs[1] == 0,
            "An overlapping shape stole the selected handle");

        _shapes.Clear();
        _shapes.Add(Shape("Rectangle", "Outline", new Point(-20, 50), new Point(140, 180), 12));
        var viewport = new Rectangle(40, 40, 200, 120);
        using (var preview = new Bitmap(280, 200))
        {
            using (var g = Graphics.FromImage(preview))
            {
                g.Clear(Color.White);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Call("RenderAnnotationsToClient", g, viewport, Source, false);
            }
            var extent = Bounds(preview);
            Require(extent.Left >= viewport.Left && extent.Right <= viewport.Right &&
                extent.Top >= viewport.Top && extent.Bottom <= viewport.Bottom,
                "Preview rendered annotation outside export viewport");
        }
        Console.WriteLine("PASS: actual selected-anchor priority, edge handle hit, blank-margin exclusion, viewport clipping");
    }
    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
