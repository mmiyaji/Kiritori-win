using System;
using System.Collections;
using System.Configuration;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

internal static class ImageSaveFormatProbe
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Type _snap;
    private static object Call(object target, string name, params object[] args) => _snap.GetMethod(name, Any).Invoke(target, args);
    private static object EnumValue(string type, string value) => Enum.Parse(_snap.GetNestedType(type, Any), value);
    private static IList Shapes(Form form) => (IList)_snap.GetField("_annotations", Any).GetValue(form);
    private static void Need(bool result, string message) { if (!result) throw new InvalidOperationException(message); }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal)
                .FilePath.IndexOf("ImageSaveFormatProbe", StringComparison.OrdinalIgnoreCase) >= 0, "Unsafe config");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var asm = Assembly.LoadFrom(args[0]);
            _snap = asm.GetType("Kiritori.SnapWindow", true);
            string folder = Path.Combine(args[1], "save-format-fixture");
            Directory.CreateDirectory(folder);
            Exception failure = null;
            using (var form = (Form)Activator.CreateInstance(_snap, new object[] { null }))
            {
                form.StartPosition = FormStartPosition.Manual;
                var area = Screen.PrimaryScreen.WorkingArea;
                form.Location = new Point(area.Left + 42, area.Top + 42);
                var source = new Bitmap(160, 112, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(source))
                {
                    g.Clear(Color.White);
                    g.FillRectangle(Brushes.LightSteelBlue, 112, 0, 48, 112);
                }
                Call(form, "SetImageAndResetZoom", source, null);
                form.Text = Path.Combine(folder, "foo.v2.jpg");
                form.Shown += (sender, e) => form.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        Call(form, "EnterAnnotationMode");
                        Application.DoEvents();
                        var tool = EnumValue("AnnotationTool", "Rectangle");
                        var style = EnumValue("AnnotationRectangleStyle", "Filled");
                        var formats = new[]
                        {
                            Tuple.Create(1, ".png", ImageFormat.Png.Guid, 0),
                            Tuple.Create(2, ".jpeg", ImageFormat.Jpeg.Guid, 15),
                            Tuple.Create(3, ".bmp", ImageFormat.Bmp.Guid, 1)
                        };
                        foreach (var test in formats)
                        {
                            Call(form, "SetAnnotationTool", tool);
                            Call(form, "SetAnnotationRectangleStyle", style);
                            Call(form, "SetAnnotationColor", Color.Magenta, Color.Magenta);
                            var shape = Call(form, "CreateAnnotationShape", tool, new Point(16, 16), new Point(96, 86));
                            Call(form, "FinalizeCreatedAnnotation", shape);
                            Need(Shapes(form).Count == 1, "Annotation setup failed");
                            using (var committed = (Bitmap)Call(form, "GetCurrentBitmapClone"))
                            {
                                Color expected = committed.GetPixel(48, 48);
                                Need(expected.ToArgb() != source.GetPixel(48, 48).ToArgb(), "Annotation sample is not rendered");
                                string output = Path.Combine(folder, "rendered" + test.Item2);
                                bool invoked = false;
                                Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                                {
                                    invoked = true;
                                    Need(dialog.AddExtension && dialog.DefaultExt == "png" && dialog.FilterIndex == 1 &&
                                        dialog.OverwritePrompt && dialog.CheckPathExists, "Initial Save dialog contract");
                                    Need(dialog.FileName == Path.Combine(folder, "foo.v2.png"), "Dotted input lost default base name");
                                    string[] filter = dialog.Filter.Split('|');
                                    Need(filter.Length == 6 && filter[1] == "*.png" &&
                                        filter[3] == "*.jpg;*.jpeg" && filter[5] == "*.bmp", "Unexpected Save dialog filters");
                                    dialog.FilterIndex = test.Item1;
                                    dialog.FileName = output;
                                    Call(form, "ClearAnnotations");
                                    return DialogResult.OK;
                                }));
                                Need(invoked && Shapes(form).Count == 0 && File.Exists(output), "Save callback did not publish");
                                using (var reopened = new Bitmap(output))
                                {
                                    Need(reopened.RawFormat.Guid == test.Item3 && reopened.Size == committed.Size, "Encoding or dimensions do not match selected format");
                                    Color actual = reopened.GetPixel(48, 48);
                                    Need(Math.Abs(actual.R - expected.R) <= test.Item4 && Math.Abs(actual.G - expected.G) <= test.Item4 &&
                                        Math.Abs(actual.B - expected.B) <= test.Item4, "Save ignored the committed pre-dialog annotation snapshot");
                                }
                                Console.WriteLine("PASS format {0}: selected encoder, default dotted PNG filename, pre-dialog annotation snapshot", test.Item2);
                            }
                        }

                        string mismatch = Path.Combine(folder, "existing.jpg");
                        byte[] original = { 123, 45, 67 };
                        File.WriteAllBytes(mismatch, original);
                        Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                        {
                            dialog.FilterIndex = 1;
                            dialog.FileName = mismatch;
                            return DialogResult.OK;
                        }));
                        Need(File.ReadAllBytes(mismatch).SequenceEqual(original), "Mismatched filter overwrote existing output");
                        string unsupported = Path.Combine(folder, "unsupported.gif");
                        Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                        {
                            dialog.FilterIndex = 1;
                            dialog.FileName = unsupported;
                            return DialogResult.OK;
                        }));
                        Need(!File.Exists(unsupported), "Unsupported extension was written");
                        // Returning OK without a FileOk event must never imply
                        // overwrite approval, even if the destination exists.
                        string unapproved = Path.Combine(folder, "unapproved.png");
                        File.WriteAllBytes(unapproved, original);
                        Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                        {
                            dialog.FilterIndex = 1;
                            dialog.FileName = unapproved;
                            return DialogResult.OK;
                        }));
                        Need(File.ReadAllBytes(unapproved).SequenceEqual(original), "Missing FileOk incorrectly approved overwrite");
                        // Simulate the native confirmation path only; the UIA
                        // probe exercises the real native overwrite prompt.
                        string approved = Path.Combine(folder, "approved.png");
                        File.WriteAllBytes(approved, original);
                        Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                        {
                            dialog.FilterIndex = 1;
                            dialog.FileName = approved;
                            var confirm = new System.ComponentModel.CancelEventArgs();
                            typeof(FileDialog).GetMethod("OnFileOk", BindingFlags.Instance | BindingFlags.NonPublic)
                                .Invoke(dialog, new object[] { confirm });
                            Need(!confirm.Cancel, "Valid FileOk canceled explicit simulated confirmation");
                            return DialogResult.OK;
                        }));
                        using (var encoded = new Bitmap(approved)) Need(encoded.RawFormat.Guid == ImageFormat.Png.Guid, "FileOk approval not honored");
                        string other = Path.Combine(folder, "other.png");
                        File.WriteAllBytes(other, original);
                        Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                        {
                            dialog.FilterIndex = 1;
                            dialog.FileName = approved;
                            var confirm = new System.ComponentModel.CancelEventArgs();
                            typeof(FileDialog).GetMethod("OnFileOk", BindingFlags.Instance | BindingFlags.NonPublic)
                                .Invoke(dialog, new object[] { confirm });
                            dialog.FileName = other;
                            return DialogResult.OK;
                        }));
                        Need(File.ReadAllBytes(other).SequenceEqual(original), "FileOk approval leaked to another output path");
                        Console.WriteLine("PASS explicit FileOk path approval; absent or redirected approval cannot overwrite");
                        string canceled = Path.Combine(folder, "canceled.bmp");
                        Call(form, "SaveCurrentImage", new Func<SaveFileDialog, DialogResult>(dialog =>
                        {
                            dialog.FilterIndex = 3;
                            dialog.FileName = canceled;
                            return DialogResult.Cancel;
                        }));
                        Need(!File.Exists(canceled), "Cancel wrote output");
                        Need(!Directory.GetFiles(folder).Any(path => Path.GetFileName(path).StartsWith(".kiritori-image-")),
                            "A save left a temporary staging file");
                        Console.WriteLine("PASS mismatch/unknown extension rejection, existing destination unchanged, cancel no output");
                    }
                    catch (Exception ex) { failure = ex; }
                    finally { form.Close(); }
                }));
                Application.Run(form);
                if (failure != null) throw failure;
            }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }
}
