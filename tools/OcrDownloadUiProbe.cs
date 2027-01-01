using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class OcrDownloadUiProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object F(object o,string n)=>o.GetType().GetField(n,All).GetValue(o);
    static void SetF(object o,string n,object v)=>o.GetType().GetField(n,All).SetValue(o,v);
    static void SetP(object o,string n,object v)=>o.GetType().GetProperty(n,All).SetValue(o,v);
    static void Need(bool v,string m){if(!v)throw new InvalidOperationException(m);}
    static void Pump(int ms){var w=Stopwatch.StartNew();while(w.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(8);}}
    static System.Collections.Generic.IEnumerable<Control> Desc(Control root){yield return root;foreach(Control c in root.Controls)foreach(var q in Desc(c))yield return q;}
    static void Save(Form f,string path){using(var bmp=new Bitmap(f.Width,f.Height)){f.DrawToBitmap(bmp,new Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save(path);}}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr FindWindow(string cls,string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    delegate bool EnumProc(IntPtr h,IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h,EnumProc fn,IntPtr l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder buf,int max);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h,int id);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    static void CheckCancel(Button button,string asset,string size)
    {
        string observed=null;Exception failure=null;
        using(var timer=new System.Windows.Forms.Timer{Interval=80}){
            var watch=Stopwatch.StartNew();
            timer.Tick+=(s,e)=>{
                IntPtr h=FindWindow("#32770","Install Extension");
                if(h==IntPtr.Zero){if(watch.ElapsedMilliseconds>10000){timer.Stop();failure=new TimeoutException("Missing confirmation");}return;}
                GetWindowThreadProcessId(h,out uint pid);
                if(pid!=(uint)Process.GetCurrentProcess().Id)return;
                timer.Stop();
                try{
                    var output=new StringBuilder();
                    EnumChildWindows(h,(child,l)=>{
                        var buf=new StringBuilder(4096);GetWindowText(child,buf,buf.Capacity);output.AppendLine(buf.ToString());return true;
                    },IntPtr.Zero);
                    observed=output.ToString();
                    Need(observed.Contains(asset)&&observed.Contains(size)&&observed.Contains("SHA-256"),"Confirmation absent pinned source/size/digest: "+observed);
                }catch(Exception ex){failure=ex;}
                finally{PostMessage(h,0x111,new IntPtr(2),GetDlgItem(h,2));}
            };
            timer.Start();button.PerformClick();timer.Stop();
        }
        if(failure!=null)throw failure;
        Need(observed!=null,"Install action did not open confirmation");
        Console.WriteLine("PASS explicit confirmation and cancellation "+asset);
    }
    [STAThread] static int Main(string[] a)
    {
        try{
            Need(Environment.MachineName.Equals("stampede",StringComparison.OrdinalIgnoreCase),"Dedicated test PC only");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(Path.GetFullPath(a[0]));
            var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            bool japanese=a.Length>2&&a[2]=="ja";
            SetP(settings,"UICulture",japanese?"ja":"en");SetP(settings,"UiTheme",japanese?"Dark":"Light");
            asm.GetType("Kiritori.Helpers.SR").GetMethod("SetCulture",All).Invoke(null,new object[]{japanese?"ja":"en"});
            var log=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            log.GetType().GetField("Enabled").SetValue(log,false);
            asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{log});
            Directory.CreateDirectory(a[1]);
            if(a.Length>2&&a[2]=="ja"){

            using(var form=(Form)Activator.CreateInstance(asm.GetType("Kiritori.PrefForm",true))){
                form.StartPosition=FormStartPosition.Manual;form.Location=new Point(30,30);form.Size=new Size(1000,790);form.Show();Pump(500);
                var tabs=(TabControl)F(form,"tabControl");tabs.SelectedTab=(TabPage)F(form,"tabExtensions");Pump(700);
                var glm=Desc(form).Single(c=>c.Name=="ModuleCard_ocr-glm");
                Need(Desc(glm).OfType<Label>().Any(l=>l.Text.Contains("ダウンロードサイズ")&&l.Text.Contains("1.4 GiB")),"JA size missing");
                Need(Desc(glm).OfType<Button>().Any(b=>b.Name=="ModuleAction_glmDownload"&&b.Text=="インストール"),"JA action missing");
                var wait=Stopwatch.StartNew();
                while((bool)F(form,"_extensionsBusy") && wait.ElapsedMilliseconds<15000)Pump(50);
                Need(!(bool)F(form,"_extensionsBusy"),"JA module refresh did not finish");
                for(Control q=glm.Parent;q!=null;q=q.Parent)if(q is ScrollableControl sc&&sc.AutoScroll)sc.ScrollControlIntoView(glm);
                Pump(150);Save(form,Path.Combine(a[1],"ocr-download-ja.png"));
                Console.WriteLine("PASS JA native module card and size");Console.Out.Flush();
                form.Dispose();Pump(100);
            }
                return 0;
            }
            using(var form=(Form)Activator.CreateInstance(asm.GetType("Kiritori.PrefForm",true))){
                form.StartPosition=FormStartPosition.Manual;form.Location=new Point(30,30);form.Size=new Size(1000,790);form.Show();Pump(500);
                var tabs=(TabControl)F(form,"tabControl");tabs.SelectedTab=(TabPage)F(form,"tabExtensions");Pump(700);
                var paddle=Desc(form).Single(c=>c.Name=="ModuleCard_ocr-enhanced");
                var glm=Desc(form).Single(c=>c.Name=="ModuleCard_ocr-glm");
                var pd=Desc(paddle).OfType<Button>().Single(b=>b.Name=="ModuleAction_ocrDownload");
                var gd=Desc(glm).OfType<Button>().Single(b=>b.Name=="ModuleAction_glmDownload");
                Need(pd.Text=="Install"&&gd.Text=="Install","Primary Install unavailable");
                Need(Desc(paddle).OfType<Label>().Any(l=>l.Text.Contains("38.2 MiB"))&&Desc(glm).OfType<Label>().Any(l=>l.Text.Contains("1.4 GiB")),"Card download size absent");
                Need(Desc(paddle).OfType<Button>().Any(b=>b.Name=="ModuleAction_ocrImport"&&b.Enabled)&&Desc(glm).OfType<Button>().Any(b=>b.Name=="ModuleAction_glmImport"&&b.Enabled),"Offline import lost");
                Save(form,Path.Combine(a[1],"ocr-download-en.png"));
                CheckCancel(pd,"Kiritori-OCR-PP-OCRv6-Small-preview1-win-x64.zip","38.2 MiB");
                CheckCancel(gd,"Kiritori-GLM-OCR-Q8-1.0.0-preview.2-win-x64.zip","1.4 GiB");
                Need(!Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"bin","ocr-enhanced"))&&!Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"bin","ocr-glm")),"Canceled before confirmation created download state");
                form.Dispose();Pump(100);
            }
            // Existing FFmpeg download dialog constructor and progress/cancel contract.
            var manager=asm.GetType("Kiritori.Services.Extensions.ExtensionsManager",true);
            var manifests=(System.Collections.IEnumerable)manager.GetMethod("LoadRepoManifests",All).Invoke(null,null);
            var manifest=manifests.Cast<object>().Single();
            var type=asm.GetType("Kiritori.Services.Extensions.ExtDownloadDialog",true);
            using(var dialog=(Form)Activator.CreateInstance(type,All,null,new[]{manifest},null))
            using(var ct=new CancellationTokenSource()){
                var unused=dialog.Handle;
                SetF(dialog,"_working",true);SetF(dialog,"_cts",ct);
                var progressType=manager.GetNestedType("DownloadProgress",All);
                var p=Activator.CreateInstance(progressType);
                progressType.GetField("Phase",All).SetValue(p,"download");
                progressType.GetField("Percent",All).SetValue(p,43);
                progressType.GetField("BytesReceived",All).SetValue(p,43000000L);
                progressType.GetField("TotalBytes",All).SetValue(p,100000000L);
                type.GetMethod("UpdateProgress",All).Invoke(dialog,new[]{p});
                var bar=(ProgressBar)F(dialog,"_bar");var status=(Label)F(dialog,"_lblStatus");
                Need(bar.Value==43&&bar.Style==ProgressBarStyle.Continuous&&status.Text.Contains("/"),"Download progress not determinate or missing bytes");
                type.GetMethod("RequestCancel",All).Invoke(dialog,null);
                Need(ct.IsCancellationRequested,"Cancel token not signaled");
                string cancellation=status.Text;type.GetMethod("UpdateProgress",All).Invoke(dialog,new[]{p});
                Need(status.Text==cancellation,"Late download progress overwrote cancel state");
                SetF(dialog,"_working",false);SetF(dialog,"_cts",null);
            }
            Console.WriteLine("PASS EN native card, no startup network/import, bytes progress and FFmpeg cancellation contract");
            return 0;
        }catch(Exception ex){Console.WriteLine("FAIL "+ex.GetBaseException());return 1;}
    }
}
