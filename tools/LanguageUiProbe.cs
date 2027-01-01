using System;
using System.Configuration;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;

internal static class LanguageUiProbe
{
    const BindingFlags All = BindingFlags.Instance|BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    const string Mixed = "ChatGPT OCR \u65e5\u672c\u8a9e\u306e\u8868\u793a\uff1a\u3042\u3044\u3046\u3048\u304a\u30ab\u30bf\u30ab\u30ca 123\r\n\u3053\u306e\u6587\u7ae0\u306fOCR\u306e\u8aad\u307f\u3084\u3059\u3055\u3092\u78ba\u8a8d\u3059\u308b\u305f\u3081\u306e\u30b5\u30f3\u30d7\u30eb\u3067\u3059\u3002\r\nWindows 11 / English and Japanese / 2026";
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static object Field(object instance, string name) => instance.GetType().GetField(name, All).GetValue(instance);
    static void Need(bool cond,string text) { if(!cond) throw new InvalidOperationException(text); }
    static void Pump(int ms) { var w=Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(1); } while(w.ElapsedMilliseconds<ms); }
    static void Wait(Func<bool> done,string what) { var w=Stopwatch.StartNew(); while(!done()&&w.ElapsedMilliseconds<10000) Pump(10); Need(done(),what); }
    static Bitmap ScreenCrop(Control c)
    {
        var r=c.RectangleToScreen(c.ClientRectangle);
        var b=new Bitmap(r.Width,r.Height);
        using(var g=Graphics.FromImage(b)) g.CopyFromScreen(r.Location,Point.Empty,r.Size);
        return b;
    }
    static int ChangedPixels(Bitmap a,Bitmap b)
    {
        int n=0; for(int y=0;y<a.Height;y++)for(int x=0;x<a.Width;x++)if(a.GetPixel(x,y)!=b.GetPixel(x,y))n++;
        return n;
    }
    static void Switch(Form form,ComboBox combo,int to,string outDir,string label)
    {
        var watch=Stopwatch.StartNew();
        combo.SelectedIndex=to;
        var overlay=(Control)Field(form,"_languageLoadingOverlay");
        Need(overlay!=null && overlay.Visible && overlay.Bounds==form.ClientRectangle && form.Controls.GetChildIndex(overlay)==0,"Visible full client overlay missing");
        Need(!(bool)((Control)Field(form,"_sidebarShell")).Enabled,"Settings input not blocked");
        Need((bool)Field(form,"_languageLoadingPainted"),"Overlay did not paint before work");
        Need(GetForegroundWindow()==form.Handle,"Synthetic form not foreground");
        Console.WriteLine(label+" initialEventMs="+watch.ElapsedMilliseconds);
        using(var a=ScreenCrop(overlay))
        {
            Pump(75);
            Need(Field(form,"_pendingLanguageCulture")!=null,"Overlay disappeared before animation");
            using(var b=ScreenCrop(overlay))
            {
                // Write evidence after both captures so disk I/O does not perturb the timer.
                a.Save(Path.Combine(outDir,label+"-start.png"));
                b.Save(Path.Combine(outDir,label+"-spin.png"));
                int diff=ChangedPixels(a,b);
                bool animate=(bool)overlay.GetType().GetProperty("AnimationEnabled",All).GetValue(overlay,null);
                Need(animate ? diff>12 : diff==0,"Unexpected indicator motion: "+diff+" animate="+animate);
                Console.WriteLine(label+" animatedPixels="+diff);
            }
        }
        Wait(()=>Field(form,"_pendingLanguageCulture")==null,"language switch not completed");
        Need(overlay.IsDisposed && Field(form,"_languageChangeTimer")==null && ((Control)Field(form,"_sidebarShell")).Enabled,"overlay or timer leaked / shell disabled");
        Need(combo.SelectedIndex==to && CultureInfo.CurrentUICulture.Name==(to==0?"en":"ja"),"wrong final locale");
        Console.WriteLine(label+" fullEventMs="+watch.ElapsedMilliseconds);
    }
    static void MeasureSwitch(Form form, ComboBox combo, int to)
    {
        var w=Stopwatch.StartNew(); long last=0,maxGap=0,firstPaint=0;
        using(var beat=new System.Windows.Forms.Timer { Interval=16 })
        {
            beat.Tick+=(s,e)=>{var now=w.ElapsedMilliseconds;maxGap=Math.Max(maxGap,now-last);last=now;};
            beat.Start();
            combo.SelectedIndex=to;
            firstPaint=w.ElapsedMilliseconds;
            Wait(()=>Field(form,"_pendingLanguageCulture")==null,"unmeasured switch stalled");
            Pump(30);
            beat.Stop();
        }
        Console.WriteLine("SWITCH timing no screenshot work: firstPaint="+firstPaint+"ms total="+w.ElapsedMilliseconds+"ms maxHeartbeatGap="+maxGap+"ms");
    }
    static object ReturnHistory(object rows) => rows;
    static void Seed(Assembly a,string output)
    {
        var history=a.GetType("Kiritori.Services.History.HistoryEntry",true);
        var bridge=a.GetType("Kiritori.Services.History.HistoryBridge",true);
        var rows=(IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(history));
        var entry=Activator.CreateInstance(history);
        string path=Path.Combine(output,"synthetic.png");
        using(var bmp=new Bitmap(330,500)){using(var g=Graphics.FromImage(bmp))g.Clear(Color.DarkSlateGray);bmp.Save(path);}
        history.GetField("Path",All).SetValue(entry,path);
        history.GetField("LoadedAt",All).SetValue(entry,DateTime.Now);
        history.GetField("Resolution",All).SetValue(entry,new Size(330,500));
        history.GetField("Description",All).SetValue(entry,Mixed);
        rows.Add(entry);
        var method=bridge.GetMethod("SetProvider",All);
        var delegateType=method.GetParameters()[0].ParameterType;
        var returnType=delegateType.GetMethod("Invoke").ReturnType;
        var get=typeof(LanguageUiProbe).GetMethod("ReturnHistory",All);
        var lambda=Expression.Lambda(delegateType,Expression.Convert(Expression.Call(get,Expression.Constant(rows,typeof(object))),returnType)).Compile();
        method.Invoke(null,new object[]{lambda});
    }
    [STAThread] static int Main(string[] args)
    {
        try
        {
            Need(args.Length==3&&args[2]=="--dedicated-test-desktop","test desktop required");
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.Contains("LanguageUiProbe"),"unsafe config");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var a=Assembly.LoadFrom(args[0]); var output=args[1]; Directory.CreateDirectory(output); Seed(a,output);
            var optType=a.GetType("Kiritori.Services.Logging.LoggerOptions",true);var opt=Activator.CreateInstance(optType);optType.GetField("Enabled").SetValue(opt,false);a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            var st=a.GetType("Kiritori.Properties.Settings",true);
            var settings=st.GetProperty("Default",All).GetValue(null,null);
            var culture=st.GetProperty("UICulture");culture.SetValue(settings,"ja",null);
            var theme=st.GetProperty("UiTheme");
            var setCulture=a.GetType("Kiritori.Helpers.SR",true).GetMethod("SetCulture",All);
            foreach(var mode in new[]{"Light","Dark"})
            {
                theme.SetValue(settings,mode,null); culture.SetValue(settings,"ja",null);st.GetMethod("Save").Invoke(settings,null);
                setCulture.Invoke(null,new object[]{"ja"});
                using(var form=(Form)Activator.CreateInstance(a.GetType("Kiritori.PrefForm",true)))
                {
                    form.Show();form.Activate();Pump(400);
                    var combo=(ComboBox)Field(form,"cmbLanguage");
                    var tabs=(TabControl)Field(form,"tabControl");
                    var general=(TabPage)Field(form,"tabGeneral");
                    var history=(TabPage)Field(form,"tabHistory");
                    tabs.SelectedTab=history;Wait(()=>Field(form,"_historyOcrText")!=null&& (bool)Field(form,"_historyActivated"),"history not ready");
                    var list=(ListView)Field(form,"_lvHistory");
                    Need(list.Items.Count==1,"synthetic history missing");
                    list.Items[0].Selected=true; list.Select();Pump(80);
                    var box=(RichTextBox)Field(form,"_historyOcrText");
                    var setText=form.GetType().GetMethod("SetHistoryOcrText",All);
                    setText.Invoke(form,new object[]{Mixed});
                    // Inspect the real RichEdit font for a mixed synthetic OCR paragraph.
                    var initial=box.Font.Name;
                    box.Select(14,5); var first=box.SelectionFont.Name; string selected=box.SelectedText;
                    Need(initial.StartsWith("Yu Gothic UI") && first.StartsWith("Yu Gothic UI"),"Japanese native font not selected: "+initial+"/"+first);
                    using(var shot=ScreenCrop(box)) shot.Save(Path.Combine(output,mode+"-ocr-ja.png"));
                    // A subsequent refresh of the same CRLF entry must not
                    // rewrite the RichEdit document, lose selection or jump.
                    setText.Invoke(form,new object[]{Mixed});
                    Need(box.SelectionStart==14 && box.SelectionLength==5 && box.SelectedText==selected,
                        "Same multiline OCR entry reset the user's selection");
                    tabs.SelectedTab=general;Pump(100);
                    var draft=(CheckBox)Field(form,"chkOpenMenuOnAppStart");bool old=draft.Checked;draft.Checked=!old;
                    Switch(form,combo,0,output,mode+"-ja-en");
                    Need(draft.Checked==!old && (bool)Field(form,"_isDirty"),"draft lost");
                    tabs.SelectedTab=history;Pump(100);
                    Need(box.Text==Mixed.Replace("\r\n","\n") && box.Font.Name==initial,"OCR content/face changed on language switch");
                    box.Select(14,5); Need(box.SelectionFont.Name==first && box.SelectedText==selected,"Native selection font or selected text changed");
                    using(var shot=ScreenCrop(box)) shot.Save(Path.Combine(output,mode+"-ocr-en.png"));
                    // Verify the same code path also uses an appropriate Latin face.
                    setText.Invoke(form,new object[]{"ABC 123 English OCR"});
                    Need(box.Font.Name.StartsWith("Segoe UI"),"Latin content font incorrect: "+box.Font.Name);
                    setText.Invoke(form,new object[]{Mixed});
                    Need(box.Font.Name==initial,"Japanese content face not restored for new OCR");
                    tabs.SelectedTab=general;Pump(75);
                    Switch(form,combo,1,output,mode+"-en-ja");
                    Need(box.Text==Mixed.Replace("\r\n","\n")&&box.Font.Name==initial,"OCR text/face changed again");
                    foreach(TabPage page in tabs.TabPages)
                    {
                        tabs.SelectedTab=page;
                        Pump(180);
                    }
                    tabs.SelectedTab=general; Pump(80);
                    MeasureSwitch(form,combo,0); MeasureSwitch(form,combo,1);
                    draft.Checked=old;Pump(25);
                    Console.WriteLine(mode+" OCR face="+initial+" selected="+first+" size="+box.Font.SizeInPoints);
                }
            }
            Console.WriteLine("PASS Light/Dark visible spinner, both directions, pending drafts, native OCR fonts");
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}
