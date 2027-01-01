using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

internal static class AnnotationPaletteAccessibilityProbe
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static object Field(object o, string name) { return o.GetType().GetField(name, All).GetValue(o); }
    private static object Call(object o, string name, params object[] args) { return o.GetType().GetMethod(name, All).Invoke(o,args); }
    private static void Need(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Pump(int millis) { var end = DateTime.UtcNow.AddMilliseconds(millis); while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(1); } }
    private static string FirstLine(ToolTip tips, Control control) { return tips.GetToolTip(control).Split('\n')[0]; }
    private static bool Route(Form snap, Keys key, bool palette) { return (bool)Call(snap, "TryHandleEditorCommand", key, palette); }
    private static void SelectTool(Form snap, Type tool, string name) { Call(snap,"SetAnnotationTool",Enum.Parse(tool,name)); Pump(15); }
    private static void SetFocus(Form form, Control control)
    {
        form.Activate(); control.Select(); control.Focus(); Pump(30);
        Need(control.ContainsFocus, "Could not establish native focus: " + control.Name);
    }
    [STAThread]
    static int Main(string[] args)
    {
        Console.SetOut(new StreamWriter(args[1]){AutoFlush=true}); Console.SetError(Console.Out);
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var assembly = Assembly.LoadFrom(args[0]);
            var snapType = assembly.GetType("Kiritori.SnapWindow",true);
            var tool = snapType.GetNestedType("AnnotationTool",All);
            var sr = assembly.GetType("Kiritori.Helpers.SR",true);
            var setCulture = sr.GetMethod("SetCulture",All);
            var text = sr.GetMethod("T",All,null,new Type[]{typeof(string)},null);
            var settingsType = assembly.GetType("Kiritori.Properties.Settings",true);
            var settings = settingsType.GetProperty("Default",All).GetValue(null,null);
            var shortcutSetting = settingsType.GetProperty("WindowOperationShortcuts",All);
            var old = shortcutSetting.GetValue(settings,null);
            var mapType = assembly.GetType("Kiritori.Helpers.WindowShortcutMap",true);
            var commit = mapType.GetMethod("CommitSettings",All);
            var commitGlobal = mapType.GetMethod("CommitSettingsWithGlobalChange",All);
            var captureSetting = settingsType.GetProperty("HotkeyCapture",All);
            var oldCapture = captureSetting.GetValue(settings,null);
            Action<string> setShortcuts = raw => { shortcutSetting.SetValue(settings,raw,null); commit.Invoke(null,null); Pump(25); };
            Func<string,string> tr = key => (string)text.Invoke(null,new object[]{key});
            try
            {
                shortcutSetting.SetValue(settings,"",null);
                commit.Invoke(null,null);
                setCulture.Invoke(null,new object[]{"en"});
                using (var snap=(Form)Activator.CreateInstance(snapType,new object[]{null}))
                {
                    var image = new Bitmap(340,240);
                    using (var g=Graphics.FromImage(image)) g.Clear(Color.CadetBlue);
                    snap.StartPosition=FormStartPosition.Manual;
                    snap.Location=new Point(Screen.PrimaryScreen.WorkingArea.Left+30,Screen.PrimaryScreen.WorkingArea.Top+30);
                    Call(snap,"SetImageAndResetZoom",image,null);
                    Form palette = null;
                    Exception failure = null;
                    // Run the same STA message loop as the application. Opening
                    // ToolStrip menus and focusing native edits registers OLE/UIA
                    // callbacks that require orderly WinForms thread-context shutdown.
                    snap.Shown += (sender, e) => snap.BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            Call(snap,"EnterAnnotationMode"); Pump(50);
                            palette=(Form)Field(snap,"_annotationPalette");
                            var picker=(Button)Field(snap,"_annotationToolPickerButton");
                            var menu=(ContextMenuStrip)Field(snap,"_annotationToolPickerMenu");
                            var tips=(ToolTip)Field(snap,"_annotationPaletteTips");
                            var primary=(RadioButton[])Field(snap,"_annotationToolButtons");
                            var width=(NumericUpDown)Field(snap,"_annotationWidthInput");
                            var pictures=(PictureBox)Field(snap,"pictureBox1");
                            var bounds=palette.Bounds;
                            Need(FirstLine(tips,primary[0]).EndsWith("(M, V)"),"Move aliases missing");
                            Need(FirstLine(tips,primary[1]).EndsWith("(R)") && FirstLine(tips,primary[2]).EndsWith("(A)") && FirstLine(tips,primary[3]).EndsWith("(T)"),"Primary aliases missing");
                            SelectTool(snap,tool,"Ellipse");
                            Need(picker.AccessibleName.Contains(string.Format(tr("Annotation.ToolPickerSelected"),tr("Annotation.Ellipse"))),"Picker selected accessibility state absent");
                            Need(((ToolStripMenuItem)menu.Items["Annotation.Ellipse"]).Checked,"Selected menu state absent");
                            SelectTool(snap,tool,"Rectangle");
                            Need(picker.AccessibleName.Contains(string.Format(tr("Annotation.ToolPickerNotSelected"),tr("Annotation.Ellipse"))),"Inactive tool accessibility state absent");
                            Need(!((ToolStripMenuItem)menu.Items["Annotation.Ellipse"]).Checked,"Inactive picker reports checked");
                            setShortcuts("Copy=84;Print=86;DropShadow=79");
                            Need(FirstLine(tips,primary[0]).EndsWith("(M)") && FirstLine(tips,primary[3])==tr("Annotation.Text"),"Changed aliases not immediately refreshed");
                            Need(((ToolStripMenuItem)menu.Items["Annotation.Ellipse"]).ShortcutKeyDisplayString=="","Conflicting secondary alias still exposed");
                            Need(bounds==palette.Bounds,"Shortcut refresh changed layout");
                            setShortcuts("");
                            Need(FirstLine(tips,primary[0]).EndsWith("(M, V)") && FirstLine(tips,primary[3]).EndsWith("(T)") && ((ToolStripMenuItem)menu.Items["Annotation.Ellipse"]).ShortcutKeyDisplayString=="O","Alias reset not refreshed");
                            // A legacy bare-letter global binding suppresses the same hint.
                            // Remove it via global-only commit notification, without real registration or persistence.
                            captureSetting.SetValue(settings,"T",null); commitGlobal.Invoke(null,null); Pump(25);
                            Need(FirstLine(tips,primary[3])==tr("Annotation.Text"),"Global-only conflict not immediately refreshed");
                            captureSetting.SetValue(settings,"Ctrl+Shift+5",null); commitGlobal.Invoke(null,null); Pump(25);
                            Need(FirstLine(tips,primary[3]).EndsWith("(T)"),"Global-only conflict removal did not restore alias");
                            setCulture.Invoke(null,new object[]{"ja"}); Pump(30);
                            Need(picker.AccessibleName.Contains(string.Format(tr("Annotation.ToolPickerNotSelected"),tr("Annotation.Ellipse"))),"Localized inactive picker state absent");
                            SelectTool(snap,tool,"Ellipse");
                            Need(picker.AccessibleName.Contains(string.Format(tr("Annotation.ToolPickerSelected"),tr("Annotation.Ellipse"))),"Localized selected picker state absent");
                            SelectTool(snap,tool,"Rectangle");
                            var shape=Call(snap,"CreateAnnotationShape",Enum.Parse(tool,"Rectangle"),new Point(30,30),new Point(90,90));
                            Call(snap,"FinalizeCreatedAnnotation",shape);
                            Need(((IList)Field(snap,"_annotations")).Count==1,"Test annotation missing");
                            var oldImage=pictures.Image;
                            // Menu navigation outranks the global Escape-to-finish command.
                            picker.PerformClick(); Pump(30);
                            Need(menu.Visible&&!Route(snap,Keys.Escape,true)&&(bool)Field(snap,"_annotationMode"),"Open menu did not retain Escape");
                            menu.Hide(); Pump(10);
                            SetFocus(palette,primary[1]);
                            Need(!Route(snap,Keys.Right,true),"Native radio navigation was consumed");
                            SetFocus(palette,width);
                            Need(!Route(snap,Keys.Up,true)&&!Route(snap,Keys.Control|Keys.C,true)&&!Route(snap,Keys.Delete,true),"Native width editing key consumed");
                            Need(Route(snap,Keys.F6,true),"F6 from width not handled");
                            // Select the existing rectangle and type a pending native spinner edit.
                            // Escape must commit it to the selected annotation before hiding the palette.
                            SelectTool(snap,tool,"Move");
                            var displayArgs=new object[]{Rectangle.Empty,null};
                            Need((bool)Call(snap,"TryGetDisplayImageRect",displayArgs),"No image viewport");
                            var display=(Rectangle)displayArgs[0];
                            var center=new Point(display.Left+(int)Math.Round(60*display.Width/340d),display.Top+(int)Math.Round(60*display.Height/240d));
                            Call(snap,"HandleAnnotationMouseDown",pictures,new MouseEventArgs(MouseButtons.Left,1,center.X,center.Y,0));
                            Call(snap,"HandleAnnotationMouseUp",pictures,new MouseEventArgs(MouseButtons.Left,1,center.X,center.Y,0));
                            Need((int)Field(snap,"_selectedAnnotationIndex")==0,"Rectangle was not selected");
                            var originalWidth=(int)Field(shape,"StrokeWidth");
                            var originalDefaultWidth=(int)Field(snap,"_annotationStrokeWidth");
                            SetFocus(palette,width);
                            width.Controls.OfType<TextBox>().Single().Text="9";
                            Need((int)Field(shape,"StrokeWidth")==originalWidth,"Test spinner value was already committed");
                            Need(Route(snap,Keys.Escape,true),"Escape from width was not handled");
                            Pump(30);
                            Need(snap.Visible&&!snap.IsDisposed&&!palette.Visible&&!(bool)Field(snap,"_annotationMode"),"Escape closed capture or failed to finish");
                            Need(ReferenceEquals(oldImage,pictures.Image)&&((IList)Field(snap,"_annotations")).Count==1,"Escape lost image or annotations");
                            Need((int)Field(shape,"StrokeWidth")==9,"Pending width was not committed to the selected rectangle");
                            Need((int)Field(snap,"_annotationStrokeWidth")==originalDefaultWidth,"Pending width escaped into the default drawing width");
                            Call(snap,"EnterAnnotationMode"); Pump(30);
                            SelectTool(snap,tool,"Text");
                            Need((bool)Call(snap,"BeginInlineText",null,new Point(50,50)),"Inline editor not started");
                            var editor=(TextBox)Field(snap,"_inlineTextEditor");
                            SetFocus(snap,editor);
                            editor.Text="unfinished";
                            Need(!Route(snap,Keys.Escape,false)&&ReferenceEquals(editor,Field(snap,"_inlineTextEditor")),"Inline Escape bypassed editor");
                            var msg = Message.Create(editor.Handle,0,IntPtr.Zero,IntPtr.Zero);
                            Need((bool)Call(editor,"ProcessCmdKey",msg,Keys.Escape),"Inline own Escape did not cancel");
                            Need(Field(snap,"_inlineTextEditor")==null&&(bool)Field(snap,"_annotationMode")&&((IList)Field(snap,"_annotations")).Count==1,"Inline cancellation closed editor mode/lost annotations");
                        }
                        catch (Exception error) { failure = error; }
                        finally { snap.Close(); }
                    }));
                    Application.Run(snap);
                    if (failure != null) throw failure;
                    Need(snap.IsDisposed && palette != null && palette.IsDisposed,"Owner close did not dispose palette");
                }
                Console.WriteLine("PASS: EN/JA accessibility, current shortcut hints after mutation, F6/radio/menu/inline precedence, width Escape preserves capture.");
                return 0;
            }
            finally
            {
                shortcutSetting.SetValue(settings,old,null);
                captureSetting.SetValue(settings,oldCapture,null);
                commitGlobal.Invoke(null,null);
            }
        }
        catch(Exception e) { Console.WriteLine(e.GetBaseException()); return 1; }
    }
}
