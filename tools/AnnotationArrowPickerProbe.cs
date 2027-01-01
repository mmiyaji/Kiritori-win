using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

internal static class AnnotationArrowPickerProbe
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static object F(object target, string name) => target.GetType().GetField(name, All).GetValue(target);
    private static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, All).Invoke(target, args);
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Pump(int ms) { var end = DateTime.UtcNow.AddMilliseconds(ms); while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(1); } }
    private static void Save(Form snap, Form palette, Control menu, string path)
    {
        var union = Rectangle.Union(snap.Bounds, palette.Bounds);
        if (menu != null) union = Rectangle.Union(union, menu.Bounds);
        using (var output = new Bitmap(union.Width + 24, union.Height + 24))
        using (var g = Graphics.FromImage(output))
        {
            g.Clear(Color.FromArgb(224, 228, 234));
            foreach (Control control in menu == null ? new Control[] { snap, palette } : new Control[] { snap, palette, menu })
            using (var bitmap = new Bitmap(control.Width, control.Height))
            {
                control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                var state = g.Save();
                if (control.Region != null) using (var region = control.Region.Clone())
                {
                    region.Translate(control.Left - union.Left + 12, control.Top - union.Top + 12);
                    g.SetClip(region, System.Drawing.Drawing2D.CombineMode.Intersect);
                }
                g.DrawImageUnscaled(bitmap, control.Left - union.Left + 12, control.Top - union.Top + 12);
                g.Restore(state);
            }
            output.Save(path);
        }
    }
    private static Bitmap Demo()
    {
        var bitmap = new Bitmap(560, 300);
        using (var g = Graphics.FromImage(bitmap))
        using (var title = new Font("Segoe UI", 17, FontStyle.Bold))
        using (var body = new Font("Segoe UI", 13))
        using (var banner = new SolidBrush(Color.FromArgb(28, 42, 70)))
        {
            g.Clear(Color.FromArgb(245,247,250)); g.FillRectangle(banner, 0, 0, 560, 52);
            g.DrawString("Demo - review request", title, Brushes.White, 18, 10);
            g.FillRectangle(Brushes.White, 18, 68, 524, 212);
            g.DrawString("Attachment preview", title, Brushes.Black, 34, 82);
            g.DrawString("Check the selected file and confirm the result.", body, Brushes.DimGray, 34, 124);
            g.FillRectangle(Brushes.LightSteelBlue, 34, 167, 254, 62);
            g.DrawString("report-example.csv", body, Brushes.Black, 46, 184);
            g.FillRectangle(Brushes.SteelBlue, 388, 233, 130, 34);
            g.DrawString("Open", body, Brushes.White, 428, 238);
        }
        return bitmap;
    }
    [STAThread] private static int Main(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            Directory.CreateDirectory(args[1]);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var assembly = Assembly.LoadFrom(args[0]);
            var snapType = assembly.GetType("Kiritori.SnapWindow", true);
            var tool = snapType.GetNestedType("AnnotationTool", All);
            var settingsType = assembly.GetType("Kiritori.Properties.Settings", true);
            var settings = settingsType.GetProperty("Default", All).GetValue(null, null);
            var preference = settingsType.GetProperty("AnnotationArrowStyle", All);
            var original = preference.GetValue(settings, null);
            var culture = assembly.GetType("Kiritori.Helpers.SR", true).GetMethod("SetCulture", All);
            var names = new[] {"Tapered", "Single", "Double", "Line", "Block"};
            Exception failure = null;
            try
            {
                preference.SetValue(settings, "invalid", null);
                using (var fresh = (Form)Activator.CreateInstance(snapType, new object[] { null }))
                    Need(F(fresh, "_annotationArrowStyle").ToString() == "Tapered", "Invalid style did not fall back");
                preference.SetValue(settings, "Tapered", null);
                culture.Invoke(null, new object[]{"ja"});
                using (var snap = (Form)Activator.CreateInstance(snapType, new object[] { null }))
                {
                    var area = Screen.PrimaryScreen.WorkingArea;
                    snap.StartPosition = FormStartPosition.Manual; snap.Location = new Point(area.Left + 45, area.Top + 45);
                    Call(snap, "SetImageAndResetZoom", Demo(), null);
                    snap.Shown += (s,e) => snap.BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            Call(snap, "EnterAnnotationMode"); Pump(80);
                            var palette = (Form)F(snap, "_annotationPalette");
                            var picker = (Button)F(snap, "_annotationArrowPickerButton");
                            var menu = (ContextMenuStrip)F(snap, "_annotationArrowPickerMenu");
                            var primary = (RadioButton[])F(snap, "_annotationToolButtons");
                            var lower = (Button)F(snap, "_annotationStyleButton");
                            var shapes = (IList)F(snap, "_annotations");
                            Need(picker.Left == primary[2].Right && picker.Top == primary[2].Top, "Arrow picker not adjacent");
                            Need(primary[0].AccessibleName.Contains("移動"), "Move accessible name missing");
                            Need(F(snap, "_annotationArrowStyle").ToString() == "Tapered", "Taper not default");
                            Call(snap, "SetAnnotationColor", Color.OrangeRed, Color.Transparent);
                            Call(snap, "SetAnnotationTool", Enum.Parse(tool,"Arrow"));
                            ((NumericUpDown)F(snap,"_annotationWidthInput")).Value = 5;
                            var arrow = Call(snap, "CreateAnnotationShape", Enum.Parse(tool, "Arrow"), new Point(485,150), new Point(290,198));
                            Call(snap, "FinalizeCreatedAnnotation", arrow); Pump(30);
                            Need(shapes.Count == 1 && !lower.Visible, "Duplicate lower style picker or missing arrow");
                            picker.PerformClick(); Pump(40);
                            Need(menu.Visible && menu.Items.Count == 5, "Picker missing styles");
                            Need(!(bool)Call(snap, "TryHandleEditorCommand", Keys.Escape, true), "Picker intercepted Escape");
                            for (int i = 0; i < names.Length; i++)
                            {
                                var item = (ToolStripMenuItem)menu.Items[i];
                                Need(item.Name == "Annotation.Style." + names[i] && item.Checked == (i==0), "Picker order/check mismatch");
                                Need(item.Image != null && item.Image.Width >= 58, "Missing actual shape preview");
                            }
                            Need(menu.Items[0].Text == "テーパー矢印" && menu.Items[4].Text == "ブロック矢印", "Japanese labels missing");
                            Save(snap, palette, menu, Path.Combine(args[1],"editor-picker-ja.png"));
                            menu.Hide(); Pump(10);
                            foreach (var name in names)
                            {
                                Call(snap,"SetAnnotationTool",Enum.Parse(tool,"Rectangle"));
                                picker.PerformClick(); Pump(12);
                                ((ToolStripMenuItem)menu.Items["Annotation.Style."+name]).PerformClick();
                                menu.Hide(); Pump(12);
                                Need(F(snap,"_annotationTool").ToString()=="Arrow" && F(snap,"_annotationArrowStyle").ToString()==name,"Picker did not choose arrow "+name);
                                Need(arrow.GetType().GetField("ArrowStyle",All).GetValue(arrow).ToString()=="Tapered", "Choosing new tool modified existing arrow");
                                Need(preference.GetValue(settings,null).ToString()==name, "Style preference not remembered");
                                var freshArrow=Call(snap,"CreateAnnotationShape",Enum.Parse(tool,"Arrow"),new Point(40,240),new Point(180,225));
                                Need(freshArrow.GetType().GetField("ArrowStyle",All).GetValue(freshArrow).ToString()==name,"New shape style wrong "+name);
                            }
                            Call(settings,"Reload");
                            Need(preference.GetValue(settings,null).ToString()=="Block","Style not persisted to config");
                            using(var fresh=(Form)Activator.CreateInstance(snapType,new object[]{null}))
                                Need(F(fresh,"_annotationArrowStyle").ToString()=="Block","New capture did not restore last arrow");
                            // Edit existing arrow from Move without losing selection or changing another shape.
                            Call(snap,"SetAnnotationTool",Enum.Parse(tool,"Move"));
                            snapType.GetField("_selectedAnnotationIndex",All).SetValue(snap,0);
                            Call(snap,"RefreshAnnotationUi");
                            picker.PerformClick(); Pump(25);
                            ((ToolStripMenuItem)menu.Items["Annotation.Style.Block"]).PerformClick(); menu.Hide();
                            Need(shapes.Count==1 && F(snap,"_selectedAnnotationIndex").Equals(0) && F(shapes[0],"ArrowStyle").ToString()=="Block","Selected arrow edit lost selection");
                            Call(snap,"UndoLastAnnotation"); Need(F(shapes[0],"ArrowStyle").ToString()=="Tapered","Undo failed for new style");
                            Call(snap,"RedoAnnotation"); Need(F(shapes[0],"ArrowStyle").ToString()=="Block","Redo failed for new style");
                            Call(snap,"SetAnnotationTool",Enum.Parse(tool,"Arrow"));
                            culture.Invoke(null,new object[]{"en"}); Pump(25);
                            picker.PerformClick(); Pump(25);
                            Need(menu.Items[0].Text=="Tapered arrow" && menu.Items[4].Text=="Block arrow","EN localization failed");
                            Save(snap,palette,menu,Path.Combine(args[1],"editor-picker-en.png")); menu.Hide();
                            // Menu images are replaced, not accumulated; old menu objects are disposed.
                            var oldImage = menu.Items[0].Image;
                            for(int n=0;n<24;n++) { picker.PerformClick(); Pump(8); menu.Hide(); }
                            Need(((IList)F(snap,"_annotationArrowMenuImages")).Count==5,"Preview image cache grew");
                            bool disposed=false; try { var width=oldImage.Width; } catch(ArgumentException){disposed=true;}
                            Need(disposed,"Previous menu bitmap not disposed");
                            Console.WriteLine("PASS: localized arrow picker, direct placement, style preview, selection isolation, undo/redo, persisted style, resource cleanup");
                        }
                        catch(Exception ex) { failure=ex; }
                        finally { snap.Close(); }
                    }));
                    Application.Run(snap);
                    if(failure!=null) throw failure;
                }
            }
            finally { preference.SetValue(settings,original,null); Call(settings,"Save"); }
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }
}
