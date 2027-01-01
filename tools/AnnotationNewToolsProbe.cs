using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Printing;
using System.Reflection;
using System.Windows.Forms;

internal static class AnnotationNewToolsProbe
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    private static Type _snapType;
    private static Type _shapeType;
    private static Type _toolType;
    private static Type _kindType;

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var assembly = Assembly.LoadFrom(args[0]);
        _snapType = assembly.GetType("Kiritori.SnapWindow", true);
        _shapeType = _snapType.GetNestedType("AnnotationShape", BindingFlags.NonPublic);
        _toolType = _snapType.GetNestedType("AnnotationTool", BindingFlags.NonPublic);
        _kindType = _snapType.GetNestedType("AnnotationShapeKind", BindingFlags.NonPublic);
        using (var context = new ApplicationContext())
        {
            EventHandler start = null;
            start = (sender, e) =>
            {
                Application.Idle -= start;
                try
                {
                    VerifyStepSequence();
                    VerifyMosaicExportAndHistory();
                    VerifyMultilineTextExportAndViewportScale();
                    VerifyTextFontOutlineAndHistory();
                    VerifyTextEditorAndEditHistory();
                    VerifyExtendedAnnotationColorsAndHistory();
                    VerifyWholeImageEffectsAndHistory();
                    VerifyThinImageThumbnail();
                    VerifyCutWithNoImage();
                    Console.WriteLine("PASS: step numbering, mosaic pixels/history, multiline text export/view scaling, text font/outline rendering/history, editor acceptance, extended colors/history, whole-image effect export/history/viewport");
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(error.GetBaseException());
                    Environment.ExitCode = 1;
                }
                finally { context.ExitThread(); }
            };
            Application.Idle += start;
            Application.Run(context);
        }
    }

    private static Form NewWindow(Bitmap image)
    {
        var window = (Form)Activator.CreateInstance(_snapType, new object[] { null });
        Call(window, "SetImageAndResetZoom", image, null);
        window.Show();
        Application.DoEvents();
        return window;
    }

    private static object Get(object target, string name)
    {
        return target.GetType().GetField(name, Instance).GetValue(target);
    }

    private static void Set(object target, string name, object value)
    {
        target.GetType().GetField(name, Instance).SetValue(target, value);
    }

    private static object Call(object target, string name, params object[] arguments)
    {
        return target.GetType().GetMethod(name, Instance).Invoke(target, arguments);
    }

    private static object Kind(string name) { return Enum.Parse(_kindType, name); }
    private static object Tool(string name) { return Enum.Parse(_toolType, name); }
    private static IList Shapes(object window) { return (IList)Get(window, "_annotations"); }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Bitmap WhiteImage(int width, int height)
    {
        var bitmap = new Bitmap(width, height);
        using (var g = Graphics.FromImage(bitmap)) g.Clear(Color.White);
        return bitmap;
    }

    private static void VerifyStepSequence()
    {
        using (var window = NewWindow(WhiteImage(120, 100)))
        {
            Set(window, "_annotationTool", Tool("Step"));
            Call(window, "TryHandleSpecialAnnotationMouseDown", new Point(20, 20));
            Call(window, "TryHandleSpecialAnnotationMouseDown", new Point(50, 40));
            Require(Shapes(window).Count == 2, "Step clicks did not create two shapes");
            Require((int)Get(Shapes(window)[0], "StepNumber") == 1, "First step number was not 1");
            Require((int)Get(Shapes(window)[1], "StepNumber") == 2, "Second step number was not 2");
            Call(window, "UndoLastAnnotation");
            Require(Shapes(window).Count == 1, "Undo did not remove the second step");
            Call(window, "RedoAnnotation");
            Require((int)Get(Shapes(window)[1], "StepNumber") == 2, "Redo did not restore step 2");
            Call(window, "UndoLastAnnotation");
            Call(window, "TryHandleSpecialAnnotationMouseDown", new Point(80, 60));
            Require((int)Get(Shapes(window)[1], "StepNumber") == 2, "Step number was not reused after undo");
            Call(window, "ClearAnnotations");
            Call(window, "TryHandleSpecialAnnotationMouseDown", new Point(50, 50));
            Require((int)Get(Shapes(window)[0], "StepNumber") == 1, "Step number did not reset after clear");
        }
    }

    private static void VerifyWholeImageEffectsAndHistory()
    {
        var source = new Bitmap(32, 24);
        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
            source.SetPixel(x, y, ((x / 4 + y / 4) % 2 == 0) ? Color.Red : Color.Blue);
        using (var window = NewWindow(source))
        {
            var effectType = _snapType.Assembly.GetType("Kiritori.Views.LiveCapture.LiveFrameEffect", true);
            var mosaic = Enum.Parse(effectType, "Mosaic");
            var sepia = Enum.Parse(effectType, "Sepia");
            var gray = Enum.Parse(effectType, "Grayscale");
            var clientSize = window.ClientSize;
            var location = window.Location;
            var step = Call(window, "CreateSpecialAnnotationShape", Kind("Step"), new Point(12, 2));
            Set(step, "StepNumber", 1);
            Set(step, "End", new Point(30, 20));
            Shapes(window).Add(step);
            var effectMenu = Get(window, "_imageEffectMenu") as ToolStripMenuItem;
            Require(effectMenu != null && !String.IsNullOrWhiteSpace(effectMenu.Text) && effectMenu.DropDownItems.Count == 4,
                "Image effect menu was not created or localized");
            Set(window, "_scale", 1.25f);

            Call(window, "SetWholeImageEffect", mosaic, 8);
            var cache = Get(window, "_processedImageCache");
            Require(cache != null && ReferenceEquals(cache, Call(window, "GetEffectedBaseImage")), "Mosaic base was not cached");
            Require(window.ClientSize == clientSize && window.Location == location && (float)Get(window, "_scale") == 1.25f,
                "Changing effect altered viewport geometry or zoom");
            Require(source.GetPixel(0, 0).ToArgb() == Color.Red.ToArgb(), "Effect modified the raw source");
            using (var export = (Bitmap)Call(window, "GetCurrentBitmapClone"))
            {
                Require(export.GetPixel(0, 0).ToArgb() != source.GetPixel(0, 0).ToArgb() ||
                    export.GetPixel(1, 1).ToArgb() != source.GetPixel(1, 1).ToArgb(),
                    "Effect was not present in the flattened export");
                Require(export.GetPixel(0, 0).ToArgb() == export.GetPixel(7, 7).ToArgb(),
                    "Mosaic strength did not pixelate the base image");
                VerifyPrint(window, export, (Bitmap)cache);
            }
            Call(window, "UndoLastAnnotation");
            Require(Get(window, "_wholeImageEffect").ToString() == "None", "Undo did not restore no-effect state");
            Require(Get(window, "_processedImageCache") == null, "Undo retained stale processed cache");
            Call(window, "RedoAnnotation");
            Require(Get(window, "_wholeImageEffect").ToString() == "Mosaic" && (int)Get(window, "_wholeImageMosaicBlockSize") == 8,
                "Redo did not restore effect and strength");
            Require(Shapes(window).Count == 1, "Applying effects discarded annotations");

            Call(window, "SetWholeImageEffect", sepia, 16);
            Require(Get(window, "_processedImageCache") != null && Get(window, "_wholeImageEffect").ToString() == "Sepia",
                "Sepia effect was not applied");
            var sepiaBase = (Bitmap)Call(window, "GetEffectedBaseImage");
            var sepiaPixel = sepiaBase.GetPixel(2, 2);
            Require(sepiaPixel.ToArgb() != source.GetPixel(2, 2).ToArgb() && sepiaPixel.R != sepiaPixel.B,
                "Sepia did not change the base image pixels");
            Call(window, "SetWholeImageEffect", gray, 16);
            Require(Get(window, "_wholeImageEffect").ToString() == "Grayscale", "Grayscale effect was not applied");
            var grayPixel = ((Bitmap)Call(window, "GetEffectedBaseImage")).GetPixel(2, 2);
            Require(Math.Abs(grayPixel.R - grayPixel.G) <= 1 && Math.Abs(grayPixel.G - grayPixel.B) <= 1,
                "Grayscale output channels were not neutral");
            Require(Shapes(window).Count == 1, "Changing effect discarded annotations");
            Call(window, "SetWholeImageEffect", Enum.Parse(effectType, "None"), 16);
            Require(Get(window, "_processedImageCache") == null, "Reset did not release processed cache");
            Require(ReferenceEquals(Call(window, "GetEffectedBaseImage"), source), "No effect did not return the raw source");

            Call(window, "SetWholeImageEffect", mosaic, 32);
            _snapType.GetMethod("ApplyZoom", Instance, null, new[] { typeof(bool), typeof(bool) }, null)
                .Invoke(window, new object[] { false, false });
            var displayCache = Get(window, "_processedImageCache");
            Require(displayCache != null && ReferenceEquals(((PictureBox)Get(window, "pictureBox1")).Image, displayCache),
                "Zoom did not display the processed base");
            Call(window, "SnapWindow_ResizeBegin", window, EventArgs.Empty);
            Require(ReferenceEquals(Get(window, "_processedImageCache"), displayCache),
                "Resize preview disposed or replaced the processed cache");
            Require(ReferenceEquals(Call(window, "GetEffectedBaseImage"), displayCache),
                "Resize preview left a stale processed base");
            Call(window, "SnapWindow_ResizeEnd", window, EventArgs.Empty);
            _snapType.GetMethod("ApplyZoom", Instance, null, new[] { typeof(bool), typeof(bool) }, null)
                .Invoke(window, new object[] { false, false });
            using (var resizedExport = (Bitmap)Call(window, "GetCurrentBitmapClone"))
            {
                Require(resizedExport.Width == 32 && resizedExport.Height == 24,
                    "Resize and zoom after effect did not preserve source-sized export");
                Require(resizedExport.GetPixel(0, 0).ToArgb() == ((Bitmap)displayCache).GetPixel(0, 0).ToArgb(),
                    "Resize/zoom export lost the effected base");
            }
            Call(window, "SetImageAndResetZoom", new Bitmap(20, 18), null);
            Require(Get(window, "_wholeImageEffect").ToString() == "None" && Get(window, "_processedImageCache") == null,
                "Replacing the source did not reset effect and dispose cached base");
        }
    }

    private static void VerifyPrint(Form window, Bitmap export, Bitmap effectedBase)
    {
        const string selectedPrinter = "Kiritori offline probe printer";
        var beganPrinting = false;
        Func<PrintDialog, DialogResult> selectPrinter = dialog =>
        {
            var document = dialog.Document;
            Require(document != null, "Print dialog did not receive a document");
            dialog.PrinterSettings.PrinterName = selectedPrinter;
            document.BeginPrint += (sender, e) =>
            {
                // Stop before the print controller opens a printer or spools a job.
                e.Cancel = true;
                Require(((PrintDocument)sender).PrinterSettings.PrinterName == selectedPrinter,
                    "The print document did not receive the selected printer");
                beganPrinting = true;
            };

            var bounds = new Rectangle(3, 4, export.Width, export.Height);
            using (var page = new Bitmap(bounds.Right + 1, bounds.Bottom + 1))
            using (var graphics = Graphics.FromImage(page))
            {
                var args = new PrintPageEventArgs(graphics, bounds, new Rectangle(Point.Empty, page.Size), null);
                args.HasMorePages = true;
                typeof(PrintDocument).GetMethod("OnPrintPage", Instance).Invoke(document, new object[] { args });
                Require(!args.HasMorePages, "A one-image print requested another page");
                bool foundAnnotation = false;
                for (int y = 0; y < export.Height; y++)
                for (int x = 0; x < export.Width; x++)
                {
                    int expected = export.GetPixel(x, y).ToArgb();
                    Require(page.GetPixel(bounds.X + x, bounds.Y + y).ToArgb() == expected,
                        "Print did not render the flattened export at " + x + "," + y);
                    if (effectedBase.GetPixel(x, y).ToArgb() != expected) foundAnnotation = true;
                }
                Require(foundAnnotation, "The print fixture did not contain visible annotation pixels");
            }
            return DialogResult.OK;
        };

        Call(window, "PrintCurrentImage", selectPrinter);
        Require(beganPrinting, "Print did not use the document supplied to the dialog");
        Console.WriteLine("PASS: print renders annotations and mosaic using the selected printer");
    }

    private static void VerifyThinImageThumbnail()
    {
        using (var window = (Form)Activator.CreateInstance(_snapType, new object[] { null }))
        using (var source = new Bitmap(1000, 1))
        {
            var loadMethodType = _snapType.GetMethod("setImageFromBMP").GetParameters()[1].ParameterType;
            Call(window, "setImageFromBMP", source, Enum.Parse(loadMethodType, "History"));
            var thumbnail = (Bitmap)Get(window, "thumbnail_image");
            Require(thumbnail != null && thumbnail.Width == 250 && thumbnail.Height == 1,
                "A wide, one-pixel-high image did not produce a usable thumbnail");
            window.Close();
        }
        Console.WriteLine("PASS: a wide one-pixel-high image produces a thumbnail");
    }

    private static void VerifyCutWithNoImage()
    {
        using (var window = (Form)Activator.CreateInstance(_snapType, new object[] { null }))
        {
            var closing = false;
            window.FormClosing += (sender, e) => closing = true;
            window.Show();
            Call(window, "cutCtrlXToolStripMenuItem_Click", window, EventArgs.Empty);
            Require(!closing, "The Cut menu attempted to close a snap with no image to copy");
            var shortcut = (bool)Call(window, "ProcessCmdKey", new Message(), Keys.Control | Keys.X);
            Require(shortcut && !closing, "Ctrl+X did not handle the shortcut without closing after a failed copy");
            window.Close();
        }
        Console.WriteLine("PASS: Ctrl+X and the Cut menu keep the snap open when there is no image to copy");
    }

    private static void VerifyMosaicExportAndHistory()
    {
        var source = new Bitmap(12, 12);
        for (var y = 0; y < 12; y++)
        for (var x = 0; x < 12; x++)
            source.SetPixel(x, y, Color.FromArgb((x * 19 + y * 3) % 256,
                (x * 7 + y * 31) % 256, (x * 13 + y * 17) % 256));
        using (var window = NewWindow(source))
        {
            var shape = Call(window, "CreateSpecialAnnotationShape", Kind("Mosaic"), new Point(2, 2));
            Set(shape, "End", new Point(10, 10));
            Set(shape, "MosaicBlockSize", 4);
            Shapes(window).Add(shape);
            Set(window, "_selectedAnnotationIndex", 0);
            using (var export = (Bitmap)Call(window, "CloneCurrentBitmapWithAnnotations", source))
            {
                for (var y = 0; y < 12; y++)
                for (var x = 0; x < 12; x++)
                {
                    var expected = x >= 2 && x < 10 && y >= 2 && y < 10
                        ? BlockAverage(source, 2 + ((x - 2) / 4) * 4, 2 + ((y - 2) / 4) * 4, 4)
                        : source.GetPixel(x, y);
                    Require(export.GetPixel(x, y).ToArgb() == expected.ToArgb(),
                        "Mosaic pixel mismatch at " + x + "," + y);
                }
            }
            Call(window, "SetAnnotationMosaicBlockSize", 8);
            Require((int)Get(Shapes(window)[0], "MosaicBlockSize") == 8, "Mosaic strength did not change");
            Call(window, "UndoLastAnnotation");
            Require((int)Get(Shapes(window)[0], "MosaicBlockSize") == 4, "Undo did not restore mosaic strength");
            Call(window, "RedoAnnotation");
            Require((int)Get(Shapes(window)[0], "MosaicBlockSize") == 8, "Redo did not restore mosaic strength");
        }
    }

    private static Color BlockAverage(Bitmap source, int left, int top, int blockSize)
    {
        var r = 0; var green = 0; var b = 0;
        for (var y = top; y < top + blockSize; y++)
        for (var x = left; x < left + blockSize; x++)
        {
            var color = source.GetPixel(x, y);
            r += color.R; green += color.G; b += color.B;
        }
        var count = blockSize * blockSize;
        return Color.FromArgb(r / count, green / count, b / count);
    }

    private static void VerifyMultilineTextExportAndViewportScale()
    {
        var source = WhiteImage(200, 100);
        using (var window = NewWindow(source))
        {
            var shape = Call(window, "CreateSpecialAnnotationShape", Kind("Text"), new Point(20, 10));
            Set(shape, "Text", "A\nB");
            Set(shape, "FontSize", 20);
            Set(shape, "StrokeColor", Color.Red);
            Set(shape, "TextBackground", false);
            _snapType.GetMethod("UpdateTextShapeBounds", Static).Invoke(null, new[] { shape });
            Shapes(window).Add(shape);
            using (var export = (Bitmap)Call(window, "CloneCurrentBitmapWithAnnotations", source))
            using (var client = new Bitmap(400, 150))
            {
                using (var g = Graphics.FromImage(client))
                {
                    g.Clear(Color.White);
                    Call(window, "RenderAnnotationsToClient", g, new Rectangle(0, 0, 400, 150), source.Size, false);
                }
                var native = RedBounds(export);
                var stretched = RedBounds(client);
                Require(native.Width > 0 && native.Height > 20, "Multiline text is missing from export");
                Require(Math.Abs(stretched.Left - native.Left * 2) <= 2, "Text X position changed under nonproportional resize");
                Require(Math.Abs(stretched.Top - native.Top * 1.5) <= 2, "Text Y position changed under nonproportional resize");
                Require(Math.Abs(stretched.Width - native.Width * 2) <= 3, "Text width did not scale with viewport");
                Require(Math.Abs(stretched.Height - native.Height * 1.5) <= 3, "Text height did not scale with viewport");
                var origin = (Rectangle)_shapeType.GetProperty("Bounds", Instance).GetValue(shape, null);
                var resized = new Rectangle(origin.Location, new Size(origin.Width + 12, origin.Height + 10));
                Call(window, "ResizeTextAnnotationShape", shape, resized, origin, 20);
                using (var resizedExport = (Bitmap)Call(window, "CloneCurrentBitmapWithAnnotations", source))
                {
                    var resizedPixels = RedBounds(resizedExport);
                    Require(resizedPixels.Width > native.Width + 5 && resizedPixels.Height > native.Height + 5,
                        "Text resize handles did not resize the glyphs in export");
                    Require((int)Get(shape, "FontSize") > 20, "Font-size control did not reflect text resize");
                }
            }
        }
    }

    private static void VerifyTextFontOutlineAndHistory()
    {
        using (var window = NewWindow(WhiteImage(240, 100)))
        {
            var shape = Call(window, "CreateSpecialAnnotationShape", Kind("Text"), new Point(12, 12));
            Set(shape, "Text", "WIDE text");
            Set(shape, "FontSize", 28);
            Set(shape, "FontFamily", "Consolas");
            Set(shape, "TextOutlineColor", Color.Black);
            Set(shape, "StrokeColor", Color.Red);
            _snapType.GetMethod("UpdateTextShapeBounds", Static).Invoke(null, new[] { shape });
            Shapes(window).Add(shape);
            Set(window, "_selectedAnnotationIndex", 0);
            Set(window, "_annotationFontFamily", "Consolas");
            Set(window, "_annotationTextOutlineColor", Color.Black);
            using (var whiteSource = WhiteImage(240, 100))
            using (var export = (Bitmap)Call(window, "CloneCurrentBitmapWithAnnotations", whiteSource))
                Require(CountDarkPixels(export, (Rectangle)_shapeType.GetProperty("Bounds", Instance).GetValue(shape, null)) > 8,
                    "Black text outline was not rendered");

            Call(window, "SetAnnotationTextOutlineColor", Color.White);
            Require((Color)Get(shape, "TextOutlineColor") == Color.White, "Outline color did not apply to selected text");
            Call(window, "UndoLastAnnotation");
            shape = Shapes(window)[0];
            Require((Color)Get(shape, "TextOutlineColor") == Color.Black && (Color)Get(window, "_annotationTextOutlineColor") == Color.Black,
                "Undo did not restore text outline shape and default");
            Call(window, "RedoAnnotation");
            shape = Shapes(window)[0];
            Require((Color)Get(shape, "TextOutlineColor") == Color.White && (Color)Get(window, "_annotationTextOutlineColor") == Color.White,
                "Redo did not restore text outline shape and default");

            var sizeMethod = _snapType.GetMethod("MeasureTextAnnotationSize", Static);
            var chosenSize = (Size)sizeMethod.Invoke(null, new object[] { "WWWWWWWW", 28, "Consolas" });
            var defaultSize = (Size)sizeMethod.Invoke(null, new object[] { "WWWWWWWW", 28, "Segoe UI" });
            var fallbackSize = (Size)sizeMethod.Invoke(null, new object[] { "WWWWWWWW", 28, "A font family that is not installed" });
            Require(chosenSize.Width > 8 && fallbackSize.Width > 8, "Selected font or unavailable-font fallback could not be measured");
            Require(chosenSize.Width != defaultSize.Width, "Selected font did not affect text measurement");
            Require((string)Get(shape, "FontFamily") == "Consolas", "Selected font family was not retained by text annotation");
            using (var darkSource = new Bitmap(240, 100))
            {
                using (var g = Graphics.FromImage(darkSource)) g.Clear(Color.DimGray);
                using (var export = (Bitmap)Call(window, "CloneCurrentBitmapWithAnnotations", darkSource))
                    Require(CountBrightPixels(export, (Rectangle)_shapeType.GetProperty("Bounds", Instance).GetValue(shape, null)) > 8,
                        "White text outline was not rendered");
            }
        }
    }

    private static int CountDarkPixels(Bitmap image, Rectangle bounds)
    {
        bounds = Rectangle.Intersect(bounds, new Rectangle(Point.Empty, image.Size));
        var count = 0;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        for (var x = bounds.Left; x < bounds.Right; x++)
        {
            var pixel = image.GetPixel(x, y);
            if (pixel.R < 80 && pixel.G < 80 && pixel.B < 80) count++;
        }
        return count;
    }

    private static int CountBrightPixels(Bitmap image, Rectangle bounds)
    {
        bounds = Rectangle.Intersect(bounds, new Rectangle(Point.Empty, image.Size));
        var count = 0;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        for (var x = bounds.Left; x < bounds.Right; x++)
        {
            var pixel = image.GetPixel(x, y);
            if (pixel.R > 220 && pixel.G > 220 && pixel.B > 220) count++;
        }
        return count;
    }

    private static void VerifyTextEditorAndEditHistory()
    {
        using (var window = NewWindow(WhiteImage(240, 100)))
        {
            var args = InvokeTextEditorAndAccept(window, "Editor accepted", "Consolas", 30, Color.White, true);
            Require((string)args[0] == "Editor accepted" && (int)args[1] == 30 &&
                (string)args[2] == "Consolas" && (Color)args[3] == Color.White && (bool)args[4],
                "Text editor did not return the selected text style values");

            var shape = Call(window, "CreateSpecialAnnotationShape", Kind("Text"), new Point(20, 20));
            Set(shape, "Text", "Before edit");
            Set(shape, "FontSize", 16);
            Set(shape, "FontFamily", "Segoe UI");
            Set(shape, "TextOutlineColor", Color.Black);
            Set(shape, "TextBackground", false);
            _snapType.GetMethod("UpdateTextShapeBounds", Static).Invoke(null, new[] { shape });
            Shapes(window).Clear();
            Shapes(window).Add(shape);
            Set(window, "_selectedAnnotationIndex", 0);
            Set(window, "_annotationFontSize", 16);
            Set(window, "_annotationFontFamily", "Segoe UI");
            Set(window, "_annotationTextOutlineColor", Color.Black);
            Set(window, "_annotationTextBackground", false);
            ConfigureTextEditorAndRun(() => Call(window, "EditSelectedAnnotationText"), window,
                "Edited annotation", "Consolas", 30, Color.White, true);
            shape = Shapes(window)[0];
            Require((string)Get(shape, "Text") == "Edited annotation" && (int)Get(shape, "FontSize") == 30 &&
                (string)Get(shape, "FontFamily") == "Consolas" && (Color)Get(shape, "TextOutlineColor") == Color.White &&
                (bool)Get(shape, "TextBackground"), "Editing text did not apply all selected style values");
            Call(window, "UndoLastAnnotation");
            shape = Shapes(window)[0];
            Require((string)Get(shape, "Text") == "Before edit" && (int)Get(shape, "FontSize") == 16 &&
                (string)Get(shape, "FontFamily") == "Segoe UI" && (Color)Get(shape, "TextOutlineColor") == Color.Black &&
                !(bool)Get(shape, "TextBackground") && (string)Get(window, "_annotationFontFamily") == "Segoe UI" &&
                (Color)Get(window, "_annotationTextOutlineColor") == Color.Black && !(bool)Get(window, "_annotationTextBackground"),
                "Undo did not restore edited shape and text style defaults");
            Call(window, "RedoAnnotation");
            shape = Shapes(window)[0];
            Require((string)Get(shape, "FontFamily") == "Consolas" && (Color)Get(shape, "TextOutlineColor") == Color.White &&
                (bool)Get(shape, "TextBackground") && (string)Get(window, "_annotationFontFamily") == "Consolas" &&
                (Color)Get(window, "_annotationTextOutlineColor") == Color.White && (bool)Get(window, "_annotationTextBackground"),
                "Redo did not restore edited shape and text style defaults");
        }
    }

    private static void VerifyExtendedAnnotationColorsAndHistory()
    {
        using (var source = WhiteImage(120, 100))
        using (var window = NewWindow(source))
        {
            var quickColors = (RadioButton[])Get(window, "_annotationColorButtons");
            Require(quickColors.Length == 4, "More colors changed the four quick color choices");
            var menu = (ContextMenuStrip)Get(window, "_annotationColorMenu");
            ToolStripMenuItem redPreset = null;
            var swatchCount = 0;
            foreach (ToolStripItem item in menu.Items)
            {
                if (item is ToolStripMenuItem && item.Tag is Color) swatchCount++;
                if (item.Name == "Annotation.Color.Red") redPreset = (ToolStripMenuItem)item;
            }
            Require(redPreset != null && redPreset.Image != null && swatchCount == 12,
                "Color dropdown did not expose all 12 named swatches");
            var colorButton = (Button)Get(window, "_annotationColorMenuButton");
            Require(!string.IsNullOrWhiteSpace(colorButton.AccessibleName), "More colors button has no accessible name");

            Set(window, "_annotationRectangleStyle", Enum.Parse(_snapType.GetNestedType("AnnotationRectangleStyle", BindingFlags.NonPublic), "Filled"));
            redPreset.PerformClick();
            Require((Color)Get(window, "_annotationStrokeColor") == Color.Red &&
                ((Color)Get(window, "_annotationFillColor")).A == 48, "Preset did not update default stroke/fill colors");
            Call(window, "UndoLastAnnotation");
            Require(((Color)Get(window, "_annotationStrokeColor")).ToArgb() == Color.FromArgb(255, 138, 61).ToArgb(),
                "Undo did not restore default quick color");
            Call(window, "RedoAnnotation");
            Require((Color)Get(window, "_annotationStrokeColor") == Color.Red, "Redo did not restore preset color");

            var custom = Color.FromArgb(37, 89, 203);
            var customFill = (Color)Call(window, "CreateFillColorFromStroke", custom);
            Call(window, "SetAnnotationColor", custom, customFill);
            Require(!quickColors[0].AutoCheck, "Quick color buttons can still auto-apply when they regain focus");
            quickColors[0].Focus();
            Require((Color)Get(window, "_annotationStrokeColor") == custom,
                "Returning focus to the last quick color overwrote the custom default");

            Call(window, "ClearAnnotationHistory");
            var arrow = Call(window, "CreateAnnotationShape", Tool("Arrow"), new Point(10, 10), new Point(50, 50));
            Set(arrow, "StrokeColor", Color.Red);
            Set(arrow, "FillColor", Color.FromArgb(48, 255, 0, 0));
            Shapes(window).Add(arrow);
            Set(window, "_selectedAnnotationIndex", 0);
            Call(window, "SetAnnotationColor", Color.Red, (Color)Call(window, "CreateFillColorFromStroke", Color.Red));
            customFill = (Color)Call(window, "CreateFillColorFromStroke", custom);
            Call(window, "SetAnnotationColor", custom, customFill);
            Require((Color)Get(Shapes(window)[0], "StrokeColor") == custom &&
                (Color)Get(Shapes(window)[0], "FillColor") == customFill, "Custom color did not apply to selected shape");
            Require((Color)Get(window, "_annotationStrokeColor") == custom &&
                (Color)Get(window, "_annotationFillColor") == customFill,
                "Selected-shape color did not update the defaults for the next shape");
            quickColors[0].Focus();
            Require((Color)Get(Shapes(window)[0], "StrokeColor") == custom,
                "Returning focus to a quick color overwrote the selected shape color");
            Call(window, "SetAnnotationTool", Tool("Rectangle"));
            Require((int)Get(window, "_selectedAnnotationIndex") == -1 &&
                (Color)Get(window, "_annotationStrokeColor") == custom,
                "Switching tools lost the selected custom color default");
            var nextShape = Call(window, "CreateAnnotationShape", Tool("Rectangle"), new Point(60, 10), new Point(100, 50));
            Require((Color)Get(nextShape, "StrokeColor") == custom && (Color)Get(nextShape, "FillColor") == customFill,
                "The next shape did not inherit the selected custom color");
            Call(window, "UndoLastAnnotation");
            Require((Color)Get(Shapes(window)[0], "StrokeColor") == Color.Red &&
                ((Color)Get(Shapes(window)[0], "FillColor")).ToArgb() == Color.FromArgb(48, 255, 0, 0).ToArgb() &&
                (Color)Get(window, "_annotationStrokeColor") == Color.Red &&
                ((Color)Get(window, "_annotationFillColor")).ToArgb() == Color.FromArgb(48, 255, 0, 0).ToArgb(),
                "Undo did not restore selected shape colors and defaults");
            Call(window, "RedoAnnotation");
            Require((Color)Get(Shapes(window)[0], "StrokeColor") == custom &&
                (Color)Get(Shapes(window)[0], "FillColor") == customFill &&
                (Color)Get(window, "_annotationStrokeColor") == custom &&
                (Color)Get(window, "_annotationFillColor") == customFill,
                "Redo did not restore selected custom color and defaults");
        }
    }

    private static object[] InvokeTextEditorAndAccept(Form owner, string text, string fontName, int fontSize, Color outline, bool background)
    {
        var args = new object[] { "Seed", 18, "Segoe UI", Color.Black, false };
        ConfigureTextEditorAndRun(() => _snapType.GetMethod("ShowAnnotationTextEditor", Instance).Invoke(owner, args),
            owner, text, fontName, fontSize, outline, background);
        return args;
    }

    private static void ConfigureTextEditorAndRun(Action openEditor, Form owner, string text, string fontName,
        int fontSize, Color outline, bool background)
    {
        Exception failure = null;
        var ticks = 0;
        using (var timer = new Timer { Interval = 30 })
        {
            timer.Tick += (sender, e) =>
            {
                ticks++;
                Form dialog = null;
                foreach (Form form in Application.OpenForms)
                {
                    var comboCount = 0;
                    foreach (Control control in form.Controls)
                        if (control is ComboBox) comboCount++;
                    if (comboCount == 2 || (ticks >= 150 && !ReferenceEquals(form, owner) && form.FormBorderStyle == FormBorderStyle.FixedDialog))
                    { dialog = form; break; }
                }
                if (dialog == null && ticks < 150) return;
                timer.Stop();
                if (dialog == null)
                {
                    dialog = Form.ActiveForm;
                    if (dialog == null || ReferenceEquals(dialog, owner))
                    {
                        failure = new InvalidOperationException("Text editor dialog did not open for the probe");
                        return;
                    }
                }
                try
                {
                    TextBox editor = null;
                    ComboBox font = null, outlineChoice = null;
                    NumericUpDown size = null;
                    CheckBox withBackground = null;
                    Button ok = null;
                    foreach (Control control in dialog.Controls)
                    {
                        if (control is TextBox) editor = (TextBox)control;
                        else if (control is ComboBox)
                        {
                            var combo = (ComboBox)control;
                            if (combo.Items.Count > 2) font = combo;
                            else outlineChoice = combo;
                        }
                        else if (control is NumericUpDown) size = (NumericUpDown)control;
                        else if (control is CheckBox) withBackground = (CheckBox)control;
                        else if (control is Button && ((Button)control).DialogResult == DialogResult.OK) ok = (Button)control;
                    }
                    var fontIndex = -1;
                    if (font != null)
                        for (var i = 0; i < font.Items.Count; i++)
                            if (string.Equals(font.Items[i] as string, fontName, StringComparison.OrdinalIgnoreCase)) { fontIndex = i; break; }
                    if (editor == null || fontIndex < 0 || outlineChoice == null || size == null || withBackground == null || ok == null)
                        throw new InvalidOperationException("Text editor controls were incomplete or the requested font was unavailable");
                    editor.Text = text;
                    font.SelectedIndex = fontIndex;
                    outlineChoice.SelectedIndex = outline == Color.White ? 1 : 0;
                    size.Value = fontSize;
                    withBackground.Checked = background;
                    ok.PerformClick();
                }
                catch (Exception error)
                {
                    failure = error;
                    dialog.DialogResult = DialogResult.Cancel;
                }
            };
            timer.Start();
            openEditor();
            if (failure != null) throw new InvalidOperationException("Could not drive text editor probe", failure);
        }
    }

    private static Rectangle RedBounds(Bitmap image)
    {
        var left = image.Width; var top = image.Height; var right = -1; var bottom = -1;
        for (var y = 0; y < image.Height; y++)
        for (var x = 0; x < image.Width; x++)
        {
            var pixel = image.GetPixel(x, y);
            if (pixel.R < 160 || pixel.R < pixel.G * 2 || pixel.R < pixel.B * 2) continue;
            left = Math.Min(left, x); top = Math.Min(top, y);
            right = Math.Max(right, x); bottom = Math.Max(bottom, y);
        }
        return right < left ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
    }
}
