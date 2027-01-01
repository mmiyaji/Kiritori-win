using System;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Real synthetic WGC source and real application preview. Dedicated test PC only.
// Each mode runs in a fresh process/profile; no real user capture or config.
internal static class GpuPreviewAppProbe
{
    const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object F(object o,string k)=>o.GetType().GetField(k,Any).GetValue(o);
    static object P(object o,string k)=>o.GetType().GetProperty(k,Any).GetValue(o);
    static void P(object o,string k,object v)=>o.GetType().GetProperty(k,Any).SetValue(o,v);
    static object Call(object o,string k,params object[] a)=>o.GetType().GetMethod(k,Any).Invoke(o,a);
    static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    static void Pump(int ms){var sw=Stopwatch.StartNew();while(sw.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(1);}}
    static bool Wait(Func<bool> f,int ms){var sw=Stopwatch.StartNew();while(sw.ElapsedMilliseconds<ms){if(f())return true;Pump(8);}return f();}
    static void ColorSource(Form source,Color color){source.BackColor=color;source.Invalidate();source.Update();}
    static bool Similar(Color a,Color b)=>Math.Abs(a.R-b.R)<35&&Math.Abs(a.G-b.G)<35&&Math.Abs(a.B-b.B)<35;
    static Color ScreenColor(Form f,Bitmap sample,Graphics g){Point p=f.PointToScreen(new Point(Math.Max(4,f.ClientSize.Width/4),Math.Max(28,f.ClientSize.Height/3)));g.CopyFromScreen(p,Point.Empty,new Size(1,1));g.Flush(System.Drawing.Drawing2D.FlushIntention.Sync);return sample.GetPixel(0,0);}
    static bool CpuColor(Form f,Color c){lock(F(f,"_frameSync")){var b=(Bitmap)F(f,"_latest");return b!=null&&Similar(b.GetPixel(b.Width/2,b.Height/2),c);}}
    static Color SnapshotColor(object backend)
    {
        var task=(Task<Bitmap>)Call(backend,"CopyDirectSnapshotAsync");
        Need(Wait(()=>task.IsCompleted,3000),"GPU snapshot timed out");
        using(var b=task.GetAwaiter().GetResult()){Need(b!=null,"GPU snapshot empty");return b.GetPixel(b.Width/2,b.Height/2);}
    }
    static void Screenshot(Form f,string path)
    {using(var b=new Bitmap(f.ClientSize.Width,f.ClientSize.Height))using(var g=Graphics.FromImage(b)){g.CopyFromScreen(f.PointToScreen(Point.Empty),Point.Empty,b.Size);b.Save(path,ImageFormat.Png);}}
    static long OptionalCounter(object o,string k){var p=o.GetType().GetProperty(k,Any);return p==null?-1:Convert.ToInt64(p.GetValue(o));}
    [STAThread]static int Main(string[] a)
    {
        try
        {
            Need(string.Equals(Environment.MachineName,"STAMPede",StringComparison.OrdinalIgnoreCase)&&a.Length==4&&a[3]=="--dedicated-test-desktop","Dedicated QA desktop required");
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("GpuPreviewAppProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe configuration identity");
            bool direct=a[1]=="direct";Need(direct||a[1]=="baseline","Invalid mode");Directory.CreateDirectory(a[2]);
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");Environment.SetEnvironmentVariable("KIRITORI_EXPERIMENTAL_GPU_PREVIEW",direct?null:"0");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(a[0]);var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",Any).GetValue(null);
            var log=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));log.GetType().GetField("Enabled").SetValue(log,false);asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",Any).Invoke(null,new[]{log});
            P(settings,"LivePreviewShowTitlebar",false);P(settings,"LivePreviewShowStats",true);P(settings,"LivePreviewPrivacyMode",false);P(settings,"LivePreviewRenderPolicy",0);P(settings,"LivePreviewCaptureBackend",2);P(settings,"LivePreviewMaxFps",60);
            var area=Screen.PrimaryScreen.WorkingArea;int w=Math.Min(800,(area.Width-100)/2),h=Math.Min(450,area.Height-140);Need(w>=210&&h>=180,"Insufficient QA display size");
            using(var source=new Form{StartPosition=FormStartPosition.Manual,Location=new Point(area.Left+25,area.Top+35),ClientSize=new Size(w,h),FormBorderStyle=FormBorderStyle.None,BackColor=Color.Red,TopMost=true,ShowInTaskbar=false})
            using(var live=(Form)Activator.CreateInstance(asm.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true)))
            using(var sample=new Bitmap(1,1))using(var sg=Graphics.FromImage(sample))
            {
                source.Show();Pump(200);var rect=source.RectangleToScreen(source.ClientRectangle);P(live,"CaptureRect",rect);P(live,"SourceRectPhysical",rect);live.StartPosition=FormStartPosition.Manual;live.Location=new Point(area.Left+w+60,area.Top+35);live.Show();Pump(400);live.Location=new Point(area.Left+w+60,area.Top+35);live.TopMost=true;live.Activate();Cursor.Position=new Point(area.Right-18,area.Bottom-18);Pump(400);var actualLive=live.RectangleToScreen(live.ClientRectangle);var actualSource=source.RectangleToScreen(source.ClientRectangle);Console.WriteLine("source rect={0}; preview rect={1}",actualSource,actualLive);Need(!actualLive.IntersectsWith(actualSource),"QA preview overlaps source; would self-capture with privacy disabled");
                Need(Wait(()=>F(live,"_backend")!=null,3500),"No capture backend");var backend=F(live,"_backend");Need((string)F(live,"_effectiveCaptureBackend")=="GPU/WGC","Real WGC required");
                Need(Wait(()=>Similar(ScreenColor(live,sample,sg),Color.Red),4000),"Actual preview did not show red synthetic source");
                Need((bool)P(backend,"DirectPreviewEnabled")==direct,"Incorrect actual rendering backend"); ColorSource(source,Color.Lime); if(!Wait(()=>Similar(ScreenColor(live,sample,sg),Color.Lime),3500)){Screenshot(source,Path.Combine(a[2],a[1]+"-source-debug.png"));Screenshot(live,Path.Combine(a[2],a[1]+"-live-debug.png"));Console.WriteLine("static source={0}, preview={1}, baselineCpuGreen={2}, active={3}",ScreenColor(source,sample,sg),ScreenColor(live,sample,sg),CpuColor(live,Color.Lime),F(live,"_previewActive"));throw new InvalidOperationException("Static green not visibly presented");} ColorSource(source,Color.Red);Need(Wait(()=>Similar(ScreenColor(live,sample,sg),Color.Red),3500),"Static red warmup failed");
                if(direct)Need(Convert.ToInt64(P(backend,"LastDirectPresentedSequence"))>0,"No accepted GPU present");
                Pump(200); long beforeCopies=OptionalCounter(backend,"CpuBitmapFrameCount"); long beforeReadbacks=OptionalCounter(backend,"DirectReadbackCount"); long beforeSeq=OptionalCounter(backend,"LastDirectPresentedSequence"); long beforePresents=OptionalCounter(backend,"DirectPresentedCount");
                // Identical workload: 60Hz synthetic solid-color transitions and 16ms common visible observations.
                Color[] colors={Color.Red,Color.Lime,Color.Blue,Color.Yellow,Color.Cyan,Color.Magenta};Color prior=Color.Empty;int changes=0,obs=0,painted=0;
                var process=Process.GetCurrentProcess();TimeSpan cpu0=process.TotalProcessorTime;var sw=Stopwatch.StartNew();long nextSource=0,nextObs=0;
                while(sw.Elapsed.TotalSeconds<4)
                {
                    long now=sw.ElapsedMilliseconds;
                    if(now>=nextSource){ColorSource(source,colors[painted++%colors.Length]);nextSource=now+17;} Application.DoEvents();
                    if(now>=nextObs){Color c=ScreenColor(live,sample,sg);if(obs<12)Console.WriteLine("sample {0}: preview={1}, source={2}",obs,c,ScreenColor(source,sample,sg));if(!prior.IsEmpty&&!Similar(prior,c))changes++;prior=c;obs++;nextObs=now+16;}
                    Application.DoEvents();Thread.Sleep(1);
                }
                var cpu=process.TotalProcessorTime-cpu0;long afterCopies=OptionalCounter(backend,"CpuBitmapFrameCount"),afterReadbacks=OptionalCounter(backend,"DirectReadbackCount"),afterSeq=OptionalCounter(backend,"LastDirectPresentedSequence"),afterPresents=OptionalCounter(backend,"DirectPresentedCount");
                Console.WriteLine("measurement,mode={0},region={1}x{2},wall_ms={3:F2},process_cpu_ms={4:F2},source_updates={5},visible_samples={6},visible_transitions={7},cpu_readbacks={8},gpu_sequence_advance={9},gpu_presents={10},explicit_readbacks={11}",a[1],w,h,sw.Elapsed.TotalMilliseconds,cpu.TotalMilliseconds,painted,obs,changes,afterCopies<0?-1:afterCopies-beforeCopies,afterSeq<0?-1:afterSeq-beforeSeq,afterPresents<0?-1:afterPresents-beforePresents,afterReadbacks<0?-1:afterReadbacks-beforeReadbacks);
                if(changes<=5){Screenshot(source,Path.Combine(a[2],a[1]+"-source-debug-movement.png"));Screenshot(live,Path.Combine(a[2],a[1]+"-live-debug-movement.png"));Console.WriteLine("movement debug: backend frame seq={0}; preview active={1}; cpu green={2}",F(live,"_frameSequence"),F(live,"_previewActive"),CpuColor(live,Color.Lime));}Need(changes>5,"Visible preview failed to follow synthetic movement");
                if(direct){Need(afterSeq>beforeSeq,"GPU preview presentation stalled");Need(beforeCopies>=0&&afterCopies==beforeCopies,"Sustained GPU preview performed CPU bitmap delivery");Need(beforeReadbacks>=0&&afterReadbacks==beforeReadbacks,"Sustained GPU preview performed explicit GPU readback");Need(afterPresents>beforePresents,"GPU present count stalled");}
                ColorSource(source,Color.Blue);Need(Wait(()=>Similar(ScreenColor(live,sample,sg),Color.Blue),2500),"Final static blue not visible");
                if(direct)Need(Similar(SnapshotColor(backend),Color.Blue),"Direct snapshot not exact latest displayed color");
                Cursor.Position=live.PointToScreen(new Point(Math.Max(1,live.ClientSize.Width-20),24));Pump(300);
                Screenshot(live,Path.Combine(a[2],a[1]+"-hover.png"));
                Cursor.Position=new Point(area.Right-18,area.Bottom-18);live.ClientSize=new Size(Math.Max(160,w/2),Math.Max(100,h/2));Pump(200);Need(Similar(ScreenColor(live,sample,sg),Color.Blue),"Resized preview lost final color");
                Screenshot(live,Path.Combine(a[2],a[1]+"-resized.png"));
                Call(live,"TogglePause");Pump(100);ColorSource(source,Color.Red);Pump(400);Need(Similar(ScreenColor(live,sample,sg),Color.Blue),"Pause did not retain actual displayed frame");
                if(direct&&((bool)P(backend,"DirectPreviewEnabled")))Need(Similar(SnapshotColor(backend),Color.Blue),"Paused snapshot did not retain displayed frame");
                // User-level recording preparation must restore a fresh CPU frame, not stale paused image.
                var prepared=(Task<bool>)Call(live,"PrepareRecordingFrameAsync",CancellationToken.None);
                Need(Wait(()=>prepared.IsCompleted,5000)&&prepared.GetAwaiter().GetResult(),"Recording preparation failed after GPU/CPU handoff");
                Need(Wait(()=>CpuColor(live,Color.Red),2200),"Recording seed used stale paused frame");
                Screenshot(live,Path.Combine(a[2],a[1]+"-recording-ready.png"));
                live.Close();Pump(120);source.Close();Console.WriteLine("PASS real app visible output, static trailing, resized display, pause, exact snapshot and CPU recording preparation ("+a[1]+")");
            }
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
