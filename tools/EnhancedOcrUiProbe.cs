using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class EnhancedOcrUiProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object F(object o,string n) => o.GetType().GetField(n,All).GetValue(o);
    static void SetF(object o,string n,object v) => o.GetType().GetField(n,All).SetValue(o,v);
    static void SetP(object o,string n,object v) => o.GetType().GetProperty(n,All).SetValue(o,v);
    static void Need(bool b,string why) { if(!b)throw new InvalidOperationException(why); }
    static void Pump(int ms) { var w=Stopwatch.StartNew(); while(w.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(5);} }
    static void Until(Func<bool> check,string why) { var sw=Stopwatch.StartNew(); while(!check()&&sw.ElapsedMilliseconds<20000)Pump(20);Need(check(),why); }
    static void Save(Form f,string path) { using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save(path);} }
    [STAThread] static int Main(string[] a)
    {
        try
        {
            Need(a.Length==4&&Environment.MachineName.Equals("stampede",StringComparison.OrdinalIgnoreCase),"Dedicated test PC only");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(Path.GetFullPath(a[0]));
            var module=asm.GetType("Kiritori.Services.Ocr.EnhancedOcrModule",true);
            var root=(string)module.GetProperty("ActiveDir",All).GetValue(null);
            Need(root.StartsWith(AppDomain.CurrentDomain.BaseDirectory,StringComparison.OrdinalIgnoreCase),"Unsafe QA storage");
            Need(!Directory.Exists(root),"Use isolated unset module");
            var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            SetP(settings,"UICulture","en");SetP(settings,"UiTheme","Light");
            asm.GetType("Kiritori.Helpers.SR").GetMethod("SetCulture",All).Invoke(null,new object[]{"en"});
            var log=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            log.GetType().GetField("Enabled").SetValue(log,false);
            asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{log});
            var history=asm.GetType("Kiritori.Services.History.HistoryEntry",true);
            var entry=Activator.CreateInstance(history);
            SetF(entry,"Path",Path.GetFullPath(a[2]));SetF(entry,"LoadedAt",DateTime.Now);
            using(var bmp=new Bitmap(a[2]))SetF(entry,"Resolution",bmp.Size);
            SetF(entry,"Description","previous text");
            var rows=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(history));rows.Add(entry);
            var method=asm.GetType("Kiritori.Services.History.HistoryBridge",true).GetMethod("SetProvider",All);
            var del=method.GetParameters()[0].ParameterType;
            method.Invoke(null,new object[]{Expression.Lambda(del,Expression.Convert(Expression.Constant(rows),del.GetMethod("Invoke").ReturnType)).Compile()});
            Directory.CreateDirectory(a[3]);
            using(var form=(Form)Activator.CreateInstance(asm.GetType("Kiritori.PrefForm",true)))
            {
                form.StartPosition=FormStartPosition.Manual;form.Location=new Point(35,35);form.Size=new Size(1000,790);form.Show();Pump(500);
                var tabs=(TabControl)F(form,"tabControl");tabs.SelectedTab=(TabPage)F(form,"tabExtensions");
                Until(()=>F(form,"_enhancedOcrCard")!=null&&((GroupBox)F(form,"_enhancedOcrCard")).Visible,"Module card unavailable");
                Need(((Label)F(form,"_enhancedOcrStatus")).Text.StartsWith("Not installed"),"Unexpected status");
                var import=(Button)F(form,"_enhancedOcrInstall");Need(import.Visible&&import.Enabled,"Install action unavailable");
                // Exercise the same verified installer without interacting with a native file picker.
                ((Task)module.GetMethod("InstallAsync",All).Invoke(null,new object[]{a[1]})).GetAwaiter().GetResult();
                form.GetType().GetMethod("RefreshEnhancedOcrCard",All).Invoke(form,null);Pump(150);
                Need(((Label)F(form,"_enhancedOcrStatus")).Text.StartsWith("Installed"),"Installed state not reflected");
                Save(form,Path.Combine(a[3],"ocr-module-en.png"));
                tabs.SelectedTab=(TabPage)F(form,"tabHistory");
                Until(()=>F(form,"_lvHistory")!=null&&((ListView)F(form,"_lvHistory")).Items.Count==1,"History fixture unavailable");
                var list=(ListView)F(form,"_lvHistory");list.Items[0].Selected=true;list.Items[0].Focused=true;list.Items[0].EnsureVisible();Pump(200);
                var row=list.Items[0];var menu=list.ContextMenuStrip;menu.Show(list,new Point(15,15));Pump(120);
                var enhanced=menu.Items.OfType<ToolStripMenuItem>().Single(x=>x.Text=="Run with PaddleOCR");
                Need(enhanced.Available&&enhanced.Enabled,"Enhanced OCR action unavailable");
                enhanced.PerformClick();menu.Close();Pump(100);
                Until(()=>!(bool)F(form,"_historyOcrBusy")&&(string)F(entry,"Description")!="previous text","Actual enhanced OCR history action not completed");
                string text=(string)F(entry,"Description");
                Need(text.Contains("Windows OCR 123")&&text.Contains("https://example.org/a?b=12&c=3"),"Enhanced result missing");
                Need(ReferenceEquals(row,list.Items[0]),"Native history row replaced");
                Until(()=>((RichTextBox)F(form,"_historyOcrText")).Text.Contains("Windows OCR 123"),"OCR displayed text missing");
                Save(form,Path.Combine(a[3],"ocr-history-en.png"));
                Console.WriteLine("PASS actual module card and history menu recognition; existing row updated");
                tabs.SelectedTab=(TabPage)F(form,"tabExtensions");Pump(100);
                asm.GetType("Kiritori.Helpers.SR").GetMethod("SetCulture",All).Invoke(null,new object[]{"ja"});Pump(150);
                Save(form,Path.Combine(a[3],"ocr-module-ja.png"));
                ((Task)module.GetMethod("UninstallAsync",All).Invoke(null,null)).GetAwaiter().GetResult();
                form.Close();Pump(200);
            }
            return 0;
        } catch(Exception ex){ Console.WriteLine("FAIL "+ex.GetBaseException());return 1; }
    }
}
