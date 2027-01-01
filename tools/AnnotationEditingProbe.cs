using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Reflection;
using System.Windows.Forms;

// Exercises the real SnapWindow event wiring and native PictureBox capture.
internal static class AnnotationEditingProbe
{
    private static readonly BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static Form _window;
    private static PictureBox _picture;
    private static Type _windowType;
    private static Type _toolType;
    private static Type _geometryType;
    private static string _screenshotDirectory;

    private static object Field(object target, string name) { return target.GetType().GetField(name, Instance).GetValue(target); }
    private static object Call(string name, params object[] args) { return _windowType.GetMethod(name, Instance).Invoke(_window, args); }
    private static bool State(string name) { return (bool)_windowType.GetProperty(name, Instance).GetValue(_window, null); }
    private static IList Shapes { get { return (IList)Field(_window, "_annotations"); } }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static Point ShapePoint(string name) { return (Point)Field(Shapes[0], name); }
    private static void Tool(string name) { Call("SetAnnotationTool", Enum.Parse(_toolType, name)); }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        _screenshotDirectory = args.Length > 1 ? args[1] : null;
        Run(args[0]);
    }

    private static void Run(string assemblyPath)
    {
        _windowType = Assembly.LoadFrom(assemblyPath).GetType("Kiritori.SnapWindow", true);
        _toolType = _windowType.GetNestedType("AnnotationTool", BindingFlags.NonPublic);
        _geometryType = _windowType.GetNestedType("AnnotationDisplayGeometry", BindingFlags.NonPublic);
        using (_window = (Form)Activator.CreateInstance(_windowType, new object[] { null }))
        {
            _window.StartPosition = FormStartPosition.Manual;
            _window.Location = new Point(60, 60);
            _picture = (PictureBox)Field(_window, "pictureBox1");
            _window.Shown += (sender, e) => _window.BeginInvoke((Action)(() =>
            {
                try { VerifyEditing(); }
                catch (Exception error) { Console.Error.WriteLine(error.GetBaseException()); Environment.ExitCode = 1; }
                finally { _window.Close(); }
            }));
            Application.Run(_window);
        }
    }

    private static void VerifyEditing()
    {
            Reset();
            Application.DoEvents();

            Draw(Source(30, 30), Source(130, 110));
            Require(Shapes.Count == 1, "Rectangle creation failed");
            var original = ShapePoint("Start");
            Require(State("CanUndoAnnotations"), "Creation did not enter undo history");
            Call("UndoLastAnnotation");
            Require(Shapes.Count == 0 && State("CanRedoAnnotations"), "Undo did not remove the created rectangle");
            Call("RedoAnnotation");
            Require(Shapes.Count == 1 && ShapePoint("Start") == original, "Redo did not restore the rectangle");
            Console.WriteLine("PASS: creation undo and redo");

            VerifyQuickEditorWorkflow();
            VerifyInlineTextWorkflow();
            Reset();
            Draw(Source(30, 30), Source(130, 110));
            original = ShapePoint("Start");
            Tool("Move");
            Draw(Source(75, 65), Source(100, 85));
            Require(Shapes.Count == 1 && ShapePoint("Start") != original, "Move did not change the rectangle");
            var moved = ShapePoint("Start");
            Call("UndoLastAnnotation");
            Require(Shapes.Count == 1 && ShapePoint("Start") == original, "Move undo deleted the shape or kept the moved coordinates");
            Call("RedoAnnotation");
            Require(Shapes.Count == 1 && ShapePoint("Start") == moved, "Move redo did not restore the moved coordinates");
            Console.WriteLine("PASS: move undo and redo preserve the shape");

            var oldColor = (Color)Field(Shapes[0], "StrokeColor");
            Call("SetAnnotationColor", Color.Red, Color.FromArgb(48, Color.Red));
            Require((Color)Field(Shapes[0], "StrokeColor") == Color.Red, "Color change did not reach the selected shape");
            Call("UndoLastAnnotation");
            Require((Color)Field(Shapes[0], "StrokeColor") == oldColor, "Color undo failed");
            Call("RedoAnnotation");
            Require((Color)Field(Shapes[0], "StrokeColor") == Color.Red, "Color redo failed");

            var input = (NumericUpDown)Field(_window, "_annotationWidthInput");
            var oldWidth = (int)Field(Shapes[0], "StrokeWidth");
            input.Value = oldWidth + 3;
            Require((int)Field(Shapes[0], "StrokeWidth") == oldWidth + 3, "Palette width control did not edit the selected shape");
            Call("UndoLastAnnotation");
            Require((int)Field(Shapes[0], "StrokeWidth") == oldWidth, "Width undo failed");
            Call("RedoAnnotation");
            Require((int)Field(Shapes[0], "StrokeWidth") == oldWidth + 3, "Width redo failed");

            var styleType = _windowType.GetNestedType("AnnotationRectangleStyle", BindingFlags.NonPublic);
            var oldStyle = Field(Shapes[0], "RectangleStyle");
            var nextStyle = Enum.Parse(styleType, oldStyle.ToString() == "Filled" ? "Outline" : "Filled");
            Call("SetAnnotationRectangleStyle", nextStyle);
            Require(Equals(Field(Shapes[0], "RectangleStyle"), nextStyle), "Style change did not reach the selected shape");
            Call("UndoLastAnnotation");
            Require(Equals(Field(Shapes[0], "RectangleStyle"), oldStyle), "Style undo failed");
            Call("RedoAnnotation");
            Require(Equals(Field(Shapes[0], "RectangleStyle"), nextStyle), "Style redo failed");
            Console.WriteLine("PASS: selected color, palette width and style undo and redo");

            Call("ClearAnnotations");
            Require(Shapes.Count == 0, "Clear failed");
            Call("UndoLastAnnotation");
            Require(Shapes.Count == 1, "Clear undo failed");
            Call("RedoAnnotation");
            Require(Shapes.Count == 0, "Clear redo failed");
            Call("UndoLastAnnotation");
            Call("SetAnnotationColor", Color.Blue, Color.FromArgb(48, Color.Blue));
            Require(!State("CanRedoAnnotations"), "A new edit did not invalidate redo history");
            Console.WriteLine("PASS: clear undo/redo and divergent edit invalidation");

            Call("DeleteSelectedAnnotation");
            Require(Shapes.Count == 0, "Selected-shape deletion failed");
            Call("UndoLastAnnotation");
            Require(Shapes.Count == 1 && (Color)Field(Shapes[0], "StrokeColor") == Color.Blue,
                "Delete undo did not restore the edited shape");
            Console.WriteLine("PASS: selected-shape deletion undo");

            Reset();
            Mouse("Down", Source(20, 20));
            Mouse("Move", Source(70, 60));
            Mouse("Up", Source(150, 100));
            Require(Shapes.Count == 1 && Near(ShapePoint("End"), new Point(150, 100)),
                "Mouse up position was not used as the final endpoint: " + (Shapes.Count == 0 ? "no shape" : ShapePoint("End").ToString()));
            Console.WriteLine("PASS: final release coordinate");

            Reset();
            Mouse("Down", Source(20, 20));
            var outside = new Point(DisplayRect().Right + 80, DisplayRect().Bottom + 80);
            Mouse("Move", outside);
            Mouse("Up", outside);
            Require(Shapes.Count == 1 && ShapePoint("End") == new Point(299, 199),
                "Captured continuation did not clamp to image boundary");
            Console.WriteLine("PASS: captured drag clamps to the image boundary");

            Reset();
            Draw(Source(30, 30), Source(130, 110));
            Tool("Move");
            original = ShapePoint("Start");
            Mouse("Down", Source(75, 65));
            Mouse("Move", Source(100, 85));
            Require(ShapePoint("Start") != original, "Capture-loss setup did not move the shape");
            _picture.Capture = false;
            Application.DoEvents();
            Require(!((bool)Field(_window, "_annotationDragging")) && Shapes.Count == 1 && ShapePoint("Start") == original,
                "Capture loss did not cancel and roll back the edit");
            Mouse("Up", Source(100, 85));
            Require(ShapePoint("Start") == original, "Mouse up after capture loss resumed the cancelled edit");

            Mouse("Down", Source(75, 65));
            Mouse("Move", Source(100, 85));
            Tool("Arrow");
            Require(!((bool)Field(_window, "_annotationDragging")) && Shapes.Count == 1 && ShapePoint("Start") == original,
                "Tool switch did not cancel and roll back the edit");
            Console.WriteLine("PASS: capture loss and tool switch roll back active edits");

            Reset();
            for (var i = 0; i < 105; i++)
                Call("SetAnnotationColor", Color.FromArgb(255, i, 20, 30), Color.FromArgb(48, i, 20, 30));
            Require(((IList)Field(_window, "_annotationUndoHistory")).Count == 100,
                "Undo history did not stay within its 100-entry limit");
            Call("SetImageAndResetZoom", new Bitmap(300, 200), null);
            Require(!State("CanUndoAnnotations") && !State("CanRedoAnnotations"),
                "Replacing the image did not clear annotation history");
            Console.WriteLine("PASS: history is bounded and cleared when the image changes");
    }

    private static bool Near(Point actual, Point expected)
    {
        return Math.Abs(actual.X - expected.X) <= 1 && Math.Abs(actual.Y - expected.Y) <= 1;
    }

    private static void VerifyQuickEditorWorkflow()
    {
        Reset();
        Call("SetAnnotationColor", Color.Red, Color.FromArgb(48, Color.Red));
        Draw(Source(30, 30), Source(130, 110));
        var old = (Point)Field(Shapes[0], "Start");
        var oldColor = (Color)Field(Shapes[0], "StrokeColor");
        var oldWidth = (int)Field(Shapes[0], "StrokeWidth");
        Require((int)Field(_window, "_selectedAnnotationIndex") == -1, "Draw left a shape selected");
        Call("SetAnnotationColor", Color.Blue, Color.FromArgb(48, Color.Blue));
        var width = (NumericUpDown)Field(_window, "_annotationWidthInput");
        width.Value = Math.Min(width.Maximum, oldWidth + 3);
        Require((Color)Field(Shapes[0], "StrokeColor") == oldColor && (int)Field(Shapes[0], "StrokeWidth") == oldWidth,
            "Changing drawing style mutated the prior shape");
        Draw(Source(65, 65), Source(180, 140));
        Require(Shapes.Count == 2 && (Point)Field(Shapes[0], "Start") == old &&
            (Color)Field(Shapes[1], "StrokeColor") == Color.Blue && (int)Field(Shapes[1], "StrokeWidth") == (int)width.Value,
            "Drawing over an annotation did not create a new shape with the next style");
        Call("UndoLastAnnotation");
        Require(Shapes.Count == 1 && (int)Field(_window, "_selectedAnnotationIndex") == -1, "Undo reselected an annotation in drawing mode");
        Call("RedoAnnotation");
        Require(Shapes.Count == 2 && (int)Field(_window, "_selectedAnnotationIndex") == -1, "Redo reselected an annotation in drawing mode");
        Tool("Move");
        Draw(Source(95, 85), Source(120, 100));
        Require(Shapes.Count == 2 && (int)Field(_window, "_selectedAnnotationIndex") == 1, "Select mode did not edit the top overlapping shape");
        Call("SetAnnotationColor", Color.Lime, Color.FromArgb(48, Color.Lime));
        Require((Color)Field(Shapes[1], "StrokeColor") == Color.Lime && (Color)Field(Shapes[0], "StrokeColor") == oldColor,
            "Select style did not target only the selected annotation");

        var mapType = _windowType.Assembly.GetType("Kiritori.Helpers.WindowShortcutMap", true);
        var currentField = mapType.GetField("_current", Static);
        var previous = currentField.GetValue(null);
        try
        {
            var parse = mapType.GetMethod("Parse", Static);
            currentField.SetValue(null, parse.Invoke(null, new object[] { "" }));
            _window.Activate();
            _picture.Focus();
            Application.DoEvents();
            var keys = new[] { Keys.A, Keys.R, Keys.T, Keys.N, Keys.B, Keys.V, Keys.M };
            var names = new[] { "Arrow", "Rectangle", "Text", "Step", "Mosaic", "Move", "Move" };
            for (int i = 0; i < keys.Length; i++)
            {
                Require((bool)Call("TryHandleEditorCommand", keys[i], false) &&
                    Field(_window, "_annotationTool").ToString() == names[i], "Owner tool shortcut failed: " + keys[i]);
                Require((bool)Call("TryHandleEditorCommand", keys[i], true) &&
                    Field(_window, "_annotationTool").ToString() == names[i], "Palette tool shortcut failed: " + keys[i]);
            }
            // A customizable key wins over the editor alias. Annotation maps
            // to T, so the command closes the annotation palette rather than drawing text.
            currentField.SetValue(null, parse.Invoke(null, new object[] { "Annotation=" + (int)Keys.T }));
            Require((bool)Call("TryHandleEditorCommand", Keys.T, false) &&
                !(bool)Field(_window, "_annotationMode"), "Custom window shortcut did not win over tool alias");
            currentField.SetValue(null, parse.Invoke(null, new object[] { "" }));
            Call("EnterAnnotationMode");
            Tool("Rectangle");
            var palette = (Form)Field(_window, "_annotationPalette");
            palette.Activate();
            width.Focus();
            Application.DoEvents();
            Require(width.ContainsFocus, "Palette input did not receive keyboard focus");
            Require(!(bool)Call("TryHandleEditorCommand", Keys.T, true) &&
                Field(_window, "_annotationTool").ToString() == "Rectangle", "Tool shortcut stole numeric editor input");
            var copy = (Button)Field(_window, "_annotationCopyButton");
            var save = (Button)Field(_window, "_annotationSaveButton");
            Require(copy.Visible && save.Visible && copy.Enabled && save.Enabled &&
                !String.IsNullOrEmpty(copy.Text) && !String.IsNullOrEmpty(save.Text), "Direct Copy/Save actions unavailable");
            Require(palette.ClientRectangle.Contains(palette.PointToClient(copy.PointToScreen(new Point(copy.Width / 2, copy.Height / 2)))) &&
                palette.ClientRectangle.Contains(palette.PointToClient(save.PointToScreen(new Point(save.Width / 2, save.Height / 2)))),
                "Output actions are outside the palette");
            using (var composited = (Bitmap)Call("GetCurrentBitmapClone"))
                Require(composited != null && composited.Width == 300 && composited.Height == 200, "Composited output failed");
            Console.WriteLine("PASS: drawing overlap, next style, Select editing, common shortcuts, custom precedence, input focus, direct output actions");
        }
        finally { currentField.SetValue(null, previous); }
    }

    private static TextBox Inline() { return (TextBox)Field(_window, "_inlineTextEditor"); }
    private static void InlineCommand(TextBox editor, Keys keys)
    {
        var message = Message.Create(editor.Handle, 0x100, (IntPtr)(int)keys, IntPtr.Zero);
        editor.GetType().GetMethod("ProcessCmdKey", Instance).Invoke(editor, new object[] { message, keys });
        Application.DoEvents();
    }
    private static void SetComposition(TextBox editor, bool active)
    {
        var msg = Message.Create(editor.Handle, active ? 0x10d : 0x10e, IntPtr.Zero, IntPtr.Zero);
        editor.GetType().GetMethod("WndProc", Instance).Invoke(editor, new object[] { msg });
    }
    private static void Pump(int milliseconds)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(10); }
    }

    private static void VerifyInlineTextWorkflow()
    {
        Reset();
        Tool("Text");
        Mouse("Down", Source(24, 24));
        var editor = Inline();
        Require(editor != null && editor.Focused && editor.Multiline && editor.AcceptsReturn && Shapes.Count == 0,
            "Text click did not create focused multiline draft");
        editor.Text = "Review\r\n確認";
        Require(!State("CanUndoAnnotations"), "Typing created canvas history entries");
        SetComposition(editor, true);
        Require(!(bool)Call("CommitInlineText") && Inline() == editor && Shapes.Count == 0, "IME guard accepted partial composition");
        using (var incomplete = (Bitmap)Call("GetCurrentBitmapClone"))
            Require(incomplete == null, "Export accepted partially composed text");
        SetComposition(editor, false);
        // Confirm using the exact native control keyboard handler.
        InlineCommand(editor, Keys.Control | Keys.Enter);
        Require(Inline() == null && Shapes.Count == 1 && (string)Field(Shapes[0], "Text") == "Review\r\n確認" &&
            (int)Field(_window, "_selectedAnnotationIndex") == -1, "Ctrl+Enter did not commit exactly one text shape");
        Call("UndoLastAnnotation");
        Require(Shapes.Count == 0 && !State("CanUndoAnnotations"), "Text creation was not one undo unit");
        Call("RedoAnnotation");
        Require(Shapes.Count == 1, "Text redo failed");

        Tool("Move");
        Mouse("Down", Source(28, 27)); Mouse("Up", Source(28, 27));
        Require((int)Field(_window, "_selectedAnnotationIndex") == 0, "Existing text not selected");
        Call("BeginInlineSelectedText");
        editor = Inline();
        Require(editor != null && editor.Text == "Review\r\n確認", "Existing text did not enter inline editor");
        editor.Text = "Cancelled";
        InlineCommand(editor, Keys.Escape);
        Require(Inline() == null && (string)Field(Shapes[0], "Text") == "Review\r\n確認", "Esc modified committed text");
        Call("BeginInlineSelectedText");
        editor = Inline();
        editor.Text = "Edited\r\n日本語";
        InlineCommand(editor, Keys.Control | Keys.Enter);
        Require(Shapes.Count == 1 && (string)Field(Shapes[0], "Text") == "Edited\r\n日本語", "Inline text edit was not committed");
        Call("UndoLastAnnotation");
        Require((string)Field(Shapes[0], "Text") == "Review\r\n確認", "Undo did not restore prior text");

        Tool("Text");
        Mouse("Down", Source(180, 120));
        editor = Inline();
        Require(editor != null, "Second draft did not open");
        editor.Text = "Click outside";
        Call("ZoomToPercent", 120); Pump(240);
        Require(Inline() == editor && _picture.ClientRectangle.Contains(editor.Bounds), "Zoom detached inline editor");
        Mouse("Down", Source(15, 160)); Mouse("Up", Source(15, 160));
        Require(Shapes.Count == 2 && Inline() == null, "Outside image click did not commit only the active draft");
        Mouse("Down", Source(160, 90));
        Inline().Text = "Output";
        using (var output = (Bitmap)Call("GetCurrentBitmapClone"))
            Require(output != null && output.Width == 300 && output.Height == 200, "Explicit output did not finalize draft");
        Require(Shapes.Count == 3 && Inline() == null, "Output omits inline text");
        Mouse("Down", Source(20, 130));
        editor = Inline();
        editor.Text = "Discard on image reset";
        Reset();
        Require(Inline() == null && editor.IsDisposed && Shapes.Count == 0, "Image reset leaked a draft or editor");
        Console.WriteLine("PASS: inline text new/edit, multiline Unicode, IME guard, one-step history, cancel, zoom, outside click, output, reset");
        if (!String.IsNullOrEmpty(_screenshotDirectory)) SaveSyntheticScreenshots();
    }

    private static void SaveSyntheticScreenshots()
    {
        Directory.CreateDirectory(_screenshotDirectory);
        using (var img = new Bitmap(560, 300))
        using (var g = Graphics.FromImage(img))
        using (var title = new Font("Segoe UI", 17, FontStyle.Bold))
        using (var body = new Font("Segoe UI", 13))
        using (var navy = new SolidBrush(Color.FromArgb(28, 42, 70)))
        {
            g.Clear(Color.FromArgb(245, 247, 250));
            g.FillRectangle(navy, 0, 0, 560, 52);
            g.DrawString("Demo - review request", title, Brushes.White, 18, 10);
            g.FillRectangle(Brushes.White, 18, 68, 524, 212);
            g.DrawString("Attachment preview", title, Brushes.Black, 34, 82);
            g.DrawString("Check the selected file and confirm the result.", body, Brushes.DimGray, 34, 124);
            g.FillRectangle(Brushes.LightSteelBlue, 34, 167, 254, 62);
            g.DrawString("report-example.csv", body, Brushes.Black, 46, 184);
            g.FillRectangle(Brushes.SteelBlue, 388, 233, 130, 34);
            g.DrawString("Open", body, Brushes.White, 428, 238);
            Call("SetImageAndResetZoom", (Bitmap)img.Clone(), null);
        }
        _window.Location = new Point(100, 180);
        _window.TopMost = true; _window.Activate();
        Call("EnterAnnotationMode");
        Tool("Rectangle"); Call("SetAnnotationColor", Color.OrangeRed, Color.FromArgb(25, Color.OrangeRed));
        Draw(DemoSource(28, 157), DemoSource(300, 239));
        Tool("Arrow"); Call("SetAnnotationColor", Color.OrangeRed, Color.FromArgb(48, Color.OrangeRed));
        Draw(DemoSource(404, 160), DemoSource(290, 198));
        Tool("Text"); Mouse("Down", DemoSource(316, 110));
        var editor = Inline();
        Require(editor != null, "Screenshot inline editor unavailable");
        editor.Text = "Check this file\r\nここを確認";
        editor.Focus(); Pump(250);
        SaveWindowsComposite(Path.Combine(_screenshotDirectory, "inline-text.png"));
        InlineCommand(editor, Keys.Control | Keys.Enter); Pump(250);
        SaveWindowsComposite(Path.Combine(_screenshotDirectory, "annotation-complete.png"));
        Console.WriteLine("PASS: synthetic editor screenshots");
    }

    private static Point DemoSource(int x, int y)
    {
        var method = _geometryType.GetMethod("ImagePointToClientPoint", Static);
        return (Point)method.Invoke(null, new object[] { DisplayRect(), new Size(560, 300), new Point(x, y) });
    }
    private static void SaveWindowsComposite(string path)
    {
        var palette = (Form)Field(_window, "_annotationPalette");
        var windows = new[] { _window.Bounds, palette.Bounds };
        var union = Rectangle.Union(windows[0], windows[1]);
        using (var composite = new Bitmap(union.Width + 20, union.Height + 20))
        using (var g = Graphics.FromImage(composite))
        {
            g.Clear(Color.FromArgb(224, 228, 234));
            foreach (var r in windows)
            {
                using (var snap = new Bitmap(r.Width, r.Height))
                using (var image = Graphics.FromImage(snap))
                {
                    image.CopyFromScreen(r.Location, Point.Empty, r.Size, CopyPixelOperation.SourceCopy);
                    g.DrawImageUnscaled(snap, r.X - union.X + 10, r.Y - union.Y + 10);
                }
            }
            composite.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
    }

    private static void Reset()
    {
        Call("SetImageAndResetZoom", new Bitmap(300, 200), null);
        Call("EnterAnnotationMode");
        Tool("Rectangle");
        Application.DoEvents();
    }

    private static Rectangle DisplayRect()
    {
        var parameters = new object[] { Rectangle.Empty, null };
        Require((bool)Call("TryGetDisplayImageRect", parameters), "No displayed image rectangle");
        return (Rectangle)parameters[0];
    }

    private static Point Source(int x, int y)
    {
        var method = _geometryType.GetMethod("ImagePointToClientPoint", Static);
        return (Point)method.Invoke(null, new object[] { DisplayRect(), new Size(300, 200), new Point(x, y) });
    }

    private static void Mouse(string kind, Point point)
    {
        typeof(Control).GetMethod("OnMouse" + kind, Instance).Invoke(_picture,
            new object[] { new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0) });
    }

    private static void Draw(Point start, Point end)
    {
        Mouse("Down", start);
        Mouse("Move", end);
        Mouse("Up", end);
    }
}
