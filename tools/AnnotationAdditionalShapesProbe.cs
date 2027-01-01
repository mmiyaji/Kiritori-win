using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;

// In-memory fixture exercising the production preview/export and hit-test
// entry points. No displayed window, capture, real clipboard or user files.
internal static class AnnotationAdditionalShapesProbe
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
                foreach (var style in new[] { "Outline", "Filled" })
                    VerifyShape("Ellipse", style);
                VerifyShape("Pen", null);
                VerifyShape("Highlighter", null);
                VerifyStrokeEditing();
                VerifySinglePass(); VerifyHighlighterStress(); VerifyHighlighterZigzag(); VerifyRealisticPreview();
                VerifyStrokeHit(); VerifyEllipseHitAndInput(); VerifyMosaicDefault();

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
        if (kind == "Rectangle" || kind == "Ellipse") SetEnum(shape, "RectangleStyle", style);
        if (kind == "Pen" || kind == "Highlighter") Set(shape, "StrokePoints", new[] { start, new Point(end.X, start.Y), end });
        if (kind == "Text") { Set(shape, "Text", "Scale"); Call("UpdateTextShapeBounds", shape); }
        if (kind == "Step")
        {
            Set(shape, "StepNumber", 3);
            _snapType.GetMethod("PositionStepShape", All).Invoke(null, new object[] { shape, start });
        }
        return shape;
    }
    private static bool Red(Color color) { return color.R > 160 && color.G < 190 && color.B < 190; }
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
    private static void VerifyStrokeEditing()
    {
        _shapes.Clear();
        Call("ClearAnnotationHistory");
        var tool = _snapType.GetField("_annotationTool", All);
        tool.SetValue(_snap, Enum.Parse(tool.FieldType, "Pen"));
        Call("BeginAnnotationHistoryChange", false);
        var point = new Point(20, 40);
        var shape = Call("CreateAnnotationShape", Enum.Parse(tool.FieldType, "Pen"), point, point);
        var append = _snapType.GetMethod("AppendStrokePoint", All);
        Point acceptedEnd = point;
        bool capReached = false;
        for (int i = 0; i < 12000; i++)
        {
            acceptedEnd = new Point(30 + (i % 340), 40 + (i * 7 % 23));
            if (!(bool)append.Invoke(null,new object[] { shape, acceptedEnd }))
            { capReached = true; break; }
        }
        var points = (IList)_shapeType.GetField("StrokePoints", All).GetValue(shape);
        Require(capReached && points.Count <= 4096 && (Point)points[points.Count - 1] == acceptedEnd,
            "Long stroke exceeded cap or discarded accepted endpoint");
        _snapType.GetField("_annotationPreview", All).SetValue(_snap, shape);
        Call("CompleteAnnotationCreate");
        Call("CommitAnnotationHistoryChange");
        Require(_shapes.Count == 1, "Stroke was not created");
        var frozen = (Array)_shapeType.GetField("StrokePoints", All).GetValue(shape);
        var original = (Point)frozen.GetValue(0);
        Call("UndoLastAnnotation");
        Require(_shapes.Count == 0, "Stroke undo failed");
        Call("RedoAnnotation");
        Require(_shapes.Count == 1, "Stroke redo failed");
        shape = _shapes[0];
        Require(Object.ReferenceEquals(frozen, _shapeType.GetField("StrokePoints", All).GetValue(shape)), "Undo copied stroke points");
        tool.SetValue(_snap, Enum.Parse(tool.FieldType, "Move"));
        // Select and move invokes production source-space drag mutation without desktop interaction.
        var handle = _snapType.GetNestedType("AnnotationHandle", BindingFlags.NonPublic);
        Call("BeginAnnotationEdit", 0, Enum.Parse(handle, "Move"), point);
        Call("MoveSelectedRectangle", new Point(point.X + 19, point.Y + 13));
        Call("EndAnnotationDragState");
        Call("CommitAnnotationHistoryChange");
        Require((Point)_shapeType.GetField("StrokeOffset", All).GetValue(shape) == new Point(19, 13), "Move did not offset stroke");
        Require((Point)frozen.GetValue(0) == original, "Move mutated shared history points");
        Call("UndoLastAnnotation");
        Require((Point)_shapeType.GetField("StrokeOffset", All).GetValue(_shapes[0]) == Point.Empty, "Undo did not restore stroke offset");
        Call("RedoAnnotation");
        Require((Point)_shapeType.GetField("StrokeOffset", All).GetValue(_shapes[0]) == new Point(19,13), "Redo lost stroke offset");
        Console.WriteLine("PASS: bounded long stroke, endpoint retained, immutable shared history, move/undo/redo");
    }
    private static void VerifyStrokeHit()
    {
        var shape = Shape("Pen", null, new Point(50, 50), new Point(350, 190), 2);
        foreach (var size in new[] { new Size(200, 120), new Size(400,240), new Size(800,480), new Size(800,120) })
        {
            var rect = new Rectangle(new Point(17,23), size);
            var center = Map(new Point(200,50), rect);
            Require(Hit(shape, new Point(center.X, center.Y+7), rect, 10) == "Move", "stroke not clickable");
            Require(Hit(shape, Map(new Point(200,150), rect), rect, 10) == "None", "blank stroke bounds clicked");
        }
        Console.WriteLine("PASS: stroke hit follows line rather than empty bounds across zoom");
    }
    private static void VerifySinglePass()
    {
        _shapes.Clear();
        var highlight = Shape("Highlighter", null, new Point(40,40), new Point(340,200), 16);
        Set(highlight, "StrokePoints", new[] { new Point(40,120), new Point(340,120), new Point(200,40), new Point(200,200) });
        _shapes.Add(highlight);
        using (var export = (Bitmap)Call("GetCurrentBitmapClone"))
        {
            var simple = export.GetPixel(80,120);
            var join = export.GetPixel(340,120);
            var crossing = export.GetPixel(200,120);
            Require(simple.R == 255 && simple.G > 140 && simple.G < 180, "highlighter not translucent: " + simple);
            Require(Math.Abs(simple.G-crossing.G) <= 2 && Math.Abs(simple.G-join.G) <= 2,
                "crossing/joins unexpectedly darker: " + simple + " " + crossing + " " + join);
        }
        Console.WriteLine("PASS: translucent single-pass highlighter including join and crossing");
    }

    private static void VerifyEllipseHitAndInput()
    {
        _shapes.Clear();
        Call("ClearAnnotationHistory");
        var ellipse = Shape("Ellipse", "Outline", new Point(40,30), new Point(360,210), 4);
        var rect = new Rectangle(Point.Empty, Source);
        Require(Hit(ellipse, new Point(200,120), rect, 10) == "Move", "Ellipse center not selectable");
        Require(Hit(ellipse, new Point(56,46), rect, 10) == "None", "Ellipse captured blank corner");
        var picture = (PictureBox)_snapType.GetField("pictureBox1", All).GetValue(_snap);
        picture.Size = new Size(600,600);
        picture.SizeMode = PictureBoxSizeMode.Zoom;
        var actual = new object[] { Rectangle.Empty, null };
        Require((bool)Call("TryGetDisplayImageRect", actual), "No PictureBox bounds");
        rect = (Rectangle)actual[0];
        _shapes.Add(ellipse);
        var selection = _snapType.GetField("_selectedAnnotationIndex", All);
        var handleType = _snapType.GetNestedType("AnnotationHandle", BindingFlags.NonPublic);
        var args = new object[] { Map(new Point(40,30), rect), -1, Enum.Parse(handleType,"None") };
        selection.SetValue(_snap, -1);
        Require(!(bool)Call("TryHitAnnotation",args), "Unselected ellipse has invisible corner handle");
        selection.SetValue(_snap, 0);
        Require((bool)Call("TryHitAnnotation",args) && args[2].ToString()=="TopLeft", "Selected ellipse lost corner resize handle");
        _shapes.Clear();
        selection.SetValue(_snap, -1);
        var tool = _snapType.GetField("_annotationTool", All);
        var mode = _snapType.GetField("_annotationMode", All);
        mode.SetValue(_snap, true);
        foreach (var name in new[] { "Ellipse", "Pen", "Highlighter" })
        {
            tool.SetValue(_snap, Enum.Parse(tool.FieldType, name));
            var a = Map(new Point(80,60), rect);
            var b = Map(new Point(190,130), rect);
            var c = Map(new Point(270,180), rect);
            // Production mouse entry, including final release position.
            Call("HandleAnnotationMouseDown", picture, new MouseEventArgs(MouseButtons.Left,1,a.X,a.Y,0));
            Call("HandleAnnotationMouseMove", picture, new MouseEventArgs(MouseButtons.Left,0,b.X,b.Y,0));
            Call("HandleAnnotationMouseUp", picture, new MouseEventArgs(MouseButtons.Left,1,c.X,c.Y,0));
            var shape = _shapes[_shapes.Count-1];
            Require(_shapeType.GetField("Kind", All).GetValue(shape).ToString() == name, "Mouse entry created wrong tool");
            var end = (Point)_shapeType.GetField("End", All).GetValue(shape);
            Require(Math.Abs(end.X-270)<=1 && Math.Abs(end.Y-180)<=1, "Mouse release point lost: "+end);
        }
        Require(_shapes.Count == 3, "Overlapping new shapes were not created");
        Call("UndoLastAnnotation");
        Require(_shapes.Count == 2, "Mouse draw did not generate one undo entry");
        Call("RedoAnnotation");
        Require(_shapes.Count == 3, "Mouse draw redo failed");
        mode.SetValue(_snap, false);
        Console.WriteLine("PASS: ellipse silhouette hit, real mouse entry for overlapping ellipse/pen/highlighter, final point and single-step history");
    }

    private static void VerifyMosaicDefault()
    {
        var tool = _snapType.GetNestedType("AnnotationTool", BindingFlags.NonPublic);
        var mosaic = Enum.Parse(tool, "Mosaic");
        var defaultValue = _snapType.GetField("_annotationMosaicBlockSize", All);
        foreach (var size in new[] { 8, 16, 24 })
        {
            defaultValue.SetValue(_snap, size);
            var shape = Call("CreateAnnotationShape", mosaic, new Point(10,10), new Point(100,100));
            Require((int)_shapeType.GetField("MosaicBlockSize", All).GetValue(shape) == size,
                "Mosaic default strength no longer preserved: " + size);
        }
        Console.WriteLine("PASS: weak/medium/strong mosaic defaults preserved");
    }

    private static void VerifyHighlighterStress()
    {
        _shapes.Clear();
        var shape = Shape("Highlighter", null,new Point(20,20),new Point(380,220),16);
        // 4096 samples including repeated/alternating directions and overlapping joins.
        var points = new Point[4096];
        for (int i=0; i<points.Length; i++)
            points[i]=new Point(40+(i%320), 50+((i/320)%4)*30);
        // Reverse the entire second half and revisit existing pixels.
        for (int i=2048; i<points.Length; i++) points[i]=points[4095-i];
        Set(shape,"StrokePoints",points);
        _shapes.Add(shape);
        foreach (var size in new[] { Source, new Size(800,480), new Size(1600,960) })
        {
            var viewport = new Rectangle(Point.Empty,size);
            using (var bitmap=new Bitmap(size.Width,size.Height))
            using (var g=Graphics.FromImage(bitmap))
            {
                g.Clear(Color.White);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                Call("RenderAnnotationsToClient",g,viewport,Source,false);
                watch.Stop();
                var point=Map(new Point(140,50),viewport);
                var color=bitmap.GetPixel(point.X,point.Y);
                Require(color.G>140 && color.G<180 && color.R==255,"Long/reversed highlighter double-darkened: "+color);
                Console.WriteLine("PASS: 4096-point highlighter "+size+", render="+watch.ElapsedMilliseconds+"ms");
            }
        }
    }

    private static void VerifyHighlighterZigzag()
    {
        _shapes.Clear();
        var shape=Shape("Highlighter",null,new Point(20,20),new Point(380,220),16);
        var points=new Point[1024];
        for(int i=0;i<points.Length;i++)
            points[i]=new Point(40+(i%320),80+((i*7)%11));
        Set(shape,"StrokePoints",points);
        _shapes.Add(shape);
        foreach(var size in new[] {Source,new Size(1600,960),new Size(3840,2160)})
        {
            var viewport=new Rectangle(Point.Empty,size);
            using(var bitmap=new Bitmap(size.Width,size.Height))
            using(var g=Graphics.FromImage(bitmap))
            {
                g.Clear(Color.White);g.SmoothingMode=SmoothingMode.AntiAlias;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                Call("RenderAnnotationsToClient",g,viewport,Source,false);
                watch.Stop();
                var p=Map(new Point(140,84),viewport);
                var color=bitmap.GetPixel(p.X,p.Y);
                Require(color.G>140 && color.G<180 && color.R==255, "zigzag highlighter lost union: "+color);
                Console.WriteLine("PASS: zigzag 1024-point highlighter "+size+", render="+watch.ElapsedMilliseconds+"ms");
            }
        }
    }

    private static void VerifyRealisticPreview()
    {
        _shapes.Clear();
        var tool = _snapType.GetNestedType("AnnotationTool",BindingFlags.NonPublic);
        var name = Enum.Parse(tool,"Highlighter");
        var append = _snapType.GetMethod("AppendStrokePoint",All);
        var shape = Call("CreateAnnotationShape",name,new Point(40,80),new Point(40,80));
        Set(shape,"StrokeWidth",16);
        Point acceptedEnd = new Point(40,80);
        bool stopped = false;
        for(int i=0;i<6000;i++)
        {
            acceptedEnd=new Point(40+i%320,80+(i*7)%11);
            if (!(bool)append.Invoke(null,new object[]{shape,acceptedEnd}))
            { stopped = true; break; }
        }
        var pts=(IList)_shapeType.GetField("StrokePoints",All).GetValue(shape);
        Require(stopped && pts.Count<=1024 && (Point)pts[pts.Count-1]==acceptedEnd,"Highlighter cap or accepted endpoint incorrect");
        Console.WriteLine("PASS: highlighter bounded input auto-completion retains accepted endpoint, sampled="+pts.Count);
        var size=new Size(3840,2160);
        var viewport=new Rectangle(Point.Empty,size);
        foreach(int count in new[]{100,500,1024})
        {
            var points=new Point[count];
            for(int i=0;i<count;i++)
            {
                double t=i/(double)(count-1);
                points[i]=new Point(40+(int)(320*t),84+(int)(7*Math.Sin(t*16)+3*Math.Sin(t*73)));
            }
            Set(shape,"StrokePoints",points);
            _shapes.Clear();_shapes.Add(shape);
            using(var bitmap=new Bitmap(size.Width,size.Height))
            using(var g=Graphics.FromImage(bitmap))
            {
                g.Clear(Color.White);g.SmoothingMode=SmoothingMode.AntiAlias;
                var watch=System.Diagnostics.Stopwatch.StartNew();
                Call("RenderAnnotationsToClient",g,viewport,Source,false);
                watch.Stop();
                Console.WriteLine("PASS: realistic "+count+" sample highlighter, 3840x2160 preview="+watch.ElapsedMilliseconds+"ms");
            }
        }
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
