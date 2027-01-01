using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class GpuPreviewLifetimeProbe
{
    const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object F(object o,string name)=>o.GetType().GetField(name,Any).GetValue(o);
    static object P(object o,string name)=>o.GetType().GetProperty(name,Any).GetValue(o);
    static void P(object o,string name,object value)=>o.GetType().GetProperty(name,Any).SetValue(o,value);
    static long Count(object backend,string name)=>Convert.ToInt64(P(backend,name));
    static void Need(bool ok,string msg){if(!ok)throw new InvalidOperationException(msg);}
    static void Pump(int ms){var sw=Stopwatch.StartNew();while(sw.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(1);}}
    static bool Wait(Func<bool> f,int ms){var sw=Stopwatch.StartNew();while(sw.ElapsedMilliseconds<ms){if(f())return true;Pump(8);}return f();}
    static void Source(Form f,Color color){f.BackColor=color;f.Invalidate();f.Update();}
    static bool Similar(Color a,Color b)=>Math.Abs(a.R-b.R)<35&&Math.Abs(a.G-b.G)<35&&Math.Abs(a.B-b.B)<35;
    static Color VisiblePixel(Form f,Bitmap sample,Graphics g){var p=f.PointToScreen(new Point(f.ClientSize.Width/4,f.ClientSize.Height/2));g.CopyFromScreen(p,Point.Empty,new Size(1,1));return sample.GetPixel(0,0);}
    [DllImport("user32.dll")]static extern uint GetGuiResources(IntPtr hProcess,uint uiFlags);
    static void Gc(){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();Pump(60);}
    // Query only this process's handle table and object TYPE, never object names,
    // handles from other processes, or their contents. Diagnostic QA only.
    [DllImport("ntdll.dll")]static extern int NtQueryInformationProcess(IntPtr process,int infoClass,IntPtr buffer,uint size,out uint required);
    [DllImport("ntdll.dll")]static extern int NtQueryObject(IntPtr handle,int infoClass,IntPtr buffer,uint size,out uint required);
    [DllImport("kernel32.dll")]static extern IntPtr GetCurrentProcess();
    static string TypeName(IntPtr handle,uint index)
    {
        uint capacity=4096;IntPtr buffer=Marshal.AllocHGlobal((int)capacity);
        try
        {
            int status=NtQueryObject(handle,2,buffer,capacity,out uint required);
            if(status<0&&required>capacity&&required<1024*1024){Marshal.FreeHGlobal(buffer);buffer=Marshal.AllocHGlobal((int)required);capacity=required;status=NtQueryObject(handle,2,buffer,capacity,out required);}
            if(status<0)return "index#"+index;
            int length=Marshal.ReadInt16(buffer);IntPtr text=Marshal.ReadIntPtr(buffer,8);
            return length>0&&text!=IntPtr.Zero?Marshal.PtrToStringUni(text,length/2):"index#"+index;
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    static Dictionary<string,int> HandleTypes()
    {
        // x64-only test probe. ProcessHandleInformation(51) returns a
        // PROCESS_HANDLE_SNAPSHOT_INFORMATION (2 pointer-sized header fields)
        // plus 40-byte PROCESS_HANDLE_TABLE_ENTRY_INFO entries on x64.
        uint capacity=64*1024;IntPtr buffer=Marshal.AllocHGlobal((int)capacity);
        try
        {
            int status=NtQueryInformationProcess(GetCurrentProcess(),51,buffer,capacity,out uint required);
            if(status<0&&required>capacity&&required<16*1024*1024){Marshal.FreeHGlobal(buffer);buffer=Marshal.AllocHGlobal((int)required);capacity=required;status=NtQueryInformationProcess(GetCurrentProcess(),51,buffer,capacity,out required);}
            Need(status>=0,"Own process handle query failed 0x"+status.ToString("X8"));
            long count=Marshal.ReadInt64(buffer);Need(count>=0&&count<=(capacity-16)/40,"Invalid own handle table extent");
            var counts=new Dictionary<uint,int>();var names=new Dictionary<uint,string>();
            for(long n=0;n<count;n++){
                int off=checked(16+(int)n*40);
                IntPtr handle=Marshal.ReadIntPtr(buffer,off);uint type=(uint)Marshal.ReadInt32(buffer,off+28);
                counts[type]=counts.TryGetValue(type,out int prior)?prior+1:1;
                if(!names.ContainsKey(type)||names[type].StartsWith("index#"))names[type]=TypeName(handle,type);
            }
            return counts.ToDictionary(x=>names[x.Key],x=>x.Value);
        }
        finally{Marshal.FreeHGlobal(buffer);}
    }
    static string TypeSummary(Dictionary<string,int> m)=>string.Join(",",m.OrderBy(x=>x.Key).Select(x=>x.Key+"="+x.Value));
    static string TypeDelta(Dictionary<string,int> baseline,Dictionary<string,int> final)=>string.Join(",",baseline.Keys.Union(final.Keys).OrderBy(x=>x).Select(k=>new{Key=k,Delta=(final.TryGetValue(k,out int a)?a:0)-(baseline.TryGetValue(k,out int b)?b:0)}).Where(x=>x.Delta!=0).Select(x=>x.Key+"="+(x.Delta>0?"+":"")+x.Delta));
    struct Metrics
    {
        public long Private;public int Handles;public uint Gdi,User;public int Threads;
        public static Metrics Read(){using(var p=Process.GetCurrentProcess()){p.Refresh();return new Metrics{Private=p.PrivateMemorySize64,Handles=p.HandleCount,Gdi=GetGuiResources(p.Handle,0),User=GetGuiResources(p.Handle,1),Threads=p.Threads.Count};}}
        public override string ToString()=>string.Format("privateMiB={0:F2},handles={1},gdi={2},user={3},threads={4}",Private/1048576d,Handles,Gdi,User,Threads);
        public string Delta(Metrics b)=>string.Format("privateMiB={0:+0.00;-0.00;0.00},handles={1:+0;-0;0},gdi={2:+0;-0;0},user={3:+0;-0;0},threads={4:+0;-0;0}",(Private-b.Private)/1048576d,Handles-b.Handles,(long)Gdi-b.Gdi,(long)User-b.User,Threads-b.Threads);
    }
    sealed class Retired
    {
        public object Backend;public WeakReference WindowRef,BackendRef;public long Offered,Presented,BitmapCount,Readbacks;
        public void AssertStable(){
            if(Backend==null)return;
            Need(Count(Backend,"LatestOfferedSequence")==Offered,"Retired WGC acquired new frames");
            Need(Count(Backend,"DirectPresentedCount")==Presented,"Retired presenter accepted frames");
            Need(Count(Backend,"CpuBitmapFrameCount")==BitmapCount,"Retired backend emitted CPU frames");
            Need(Count(Backend,"DirectReadbackCount")==Readbacks,"Retired backend mapped textures");
        }
    }
    // NoInlining ensures returned weak references are not kept alive by locals
    // when collecting and measuring outside this cycle.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Retired Cycle(Assembly asm,Form source,Rectangle area,int width,Bitmap sample,Graphics sg,int n,Retired previous,bool direct)
    {
        Color first=n%2==0?Color.Red:Color.Blue, second=n%2==0?Color.Lime:Color.Gold;
        Source(source,first);Pump(70);previous?.AssertStable();
        using(var live=(Form)Activator.CreateInstance(asm.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true)))
        {
            Rectangle rect=source.RectangleToScreen(source.ClientRectangle);
            P(live,"CaptureRect",rect);P(live,"SourceRectPhysical",rect);
            live.StartPosition=FormStartPosition.Manual;live.Location=new Point(area.Left+width+60,area.Top+35);
            live.Show();Pump(400);live.Location=new Point(area.Left+width+60,area.Top+35);live.TopMost=true;live.Activate();Cursor.Position=new Point(area.Right-18,area.Bottom-18);Pump(400);
            Need(!live.RectangleToScreen(live.ClientRectangle).IntersectsWith(rect),"Overlapping synthetic source");
            Need(Wait(()=>F(live,"_backend")!=null,3000),"No capture backend");
            var backend=F(live,"_backend");
            Need((string)F(live,"_effectiveCaptureBackend")=="GPU/WGC","Actual WGC required");
            if(direct)Need(Wait(()=>(bool)P(backend,"DirectPreviewEnabled")&&Count(backend,"LastDirectPresentedSequence")>0&&F(backend,"_presenter")!=null,3000),"Direct presenter not accepted");else Need(!(bool)P(backend,"DirectPreviewEnabled")&&F(backend,"_presenter")==null,"Default WGC unexpectedly direct");
            Source(source,second);
            Need(Wait(()=>Similar(VisiblePixel(live,sample,sg),second),3000),"Actual direct visible pixels mismatch");
            previous?.AssertStable();
            var worker=(Thread)F(backend,"_worker");Need(worker!=null&&worker.IsAlive,"WGC worker absent");
            var weakWindow=new WeakReference(live);var weakBackend=new WeakReference(backend);
            live.Close();Pump(30);
            Need(Wait(()=>F(backend,"_worker")==null&&!worker.IsAlive,3500),"Capture worker failed to terminate");
            Need(live.IsDisposed&&F(live,"_backend")==null,"Closed form retained backend / not disposed");
            Need(!(bool)P(backend,"DirectPreviewEnabled"),"Direct state remained enabled after close");
            foreach(string field in new[]{"_presenter","_device","_context","_winRtDevice","_framePool","_session","_item","_stagingTexture","_pendingFrame","_directOverlay"})
                Need(F(backend,field)==null,"Native resource retained: "+field);
            foreach(string field in new[]{"FrameArrived","CaptureFailed","DirectFramePresented","DirectPreviewFailed","DirectPreviewRetiredSnapshot"})
                Need(F(backend,field)==null,"Callback retained after close: "+field);
            var retired=new Retired{Backend=backend,WindowRef=weakWindow,BackendRef=weakBackend,Offered=Count(backend,"LatestOfferedSequence"),Presented=Count(backend,"DirectPresentedCount"),BitmapCount=Count(backend,"CpuBitmapFrameCount"),Readbacks=Count(backend,"DirectReadbackCount")};
            Source(source,first);Pump(80);retired.AssertStable();
            Console.WriteLine("PASS cycle {0}: presented={1}, worker stopped, presenter/native refs released, callbacks detached, source mutation after close ignored",n,retired.Presented);
            return retired;
        }
    }
    [STAThread]static int Main(string[] args){
        try{
            Need(Environment.MachineName.Equals("STAMPede",StringComparison.OrdinalIgnoreCase)&&args.Length==3&&args[2]=="--dedicated-test-desktop","Dedicated QA desktop required");
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("GpuPreviewLifetimeProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe configuration identity");
            bool direct=args[1]=="direct";Need(direct||args[1]=="baseline","Invalid mode");Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");Environment.SetEnvironmentVariable("KIRITORI_EXPERIMENTAL_GPU_PREVIEW",direct?null:"0");Console.WriteLine("MODE "+args[1]);
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(args[0]);var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",Any).GetValue(null);
            var log=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));log.GetType().GetField("Enabled").SetValue(log,false);asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",Any).Invoke(null,new[]{log});
            P(settings,"LivePreviewShowTitlebar",false);P(settings,"LivePreviewShowStats",true);P(settings,"LivePreviewPrivacyMode",false);P(settings,"LivePreviewRenderPolicy",0);P(settings,"LivePreviewCaptureBackend",2);P(settings,"LivePreviewMaxFps",60);
            var area=Screen.PrimaryScreen.WorkingArea;int width=Math.Min(640,(area.Width-100)/2),height=Math.Min(360,area.Height-140);Need(width>=260&&height>=180,"Synthetic fixture size unsupported");
            using(var source=new Form{StartPosition=FormStartPosition.Manual,Location=new Point(area.Left+25,area.Top+35),ClientSize=new Size(width,height),FormBorderStyle=FormBorderStyle.None,BackColor=Color.Red,TopMost=true,ShowInTaskbar=false})
            using(var sample=new Bitmap(1,1))using(var sg=Graphics.FromImage(sample)){
                source.Show();Pump(100);
                var weakWindows=new List<WeakReference>();var weakBackends=new List<WeakReference>();Retired previous=null;Metrics baseline=default(Metrics);Dictionary<string,int> baselineTypes=null;
                for(int i=-1;i<=10;i++){
                    Retired retired=Cycle(asm,source,area,width,sample,sg,i,previous,direct);
                    if(previous!=null)previous.Backend=null;
                    previous=retired;
                    if(i>0){weakWindows.Add(retired.WindowRef);weakBackends.Add(retired.BackendRef);}
                    Gc();var now=Metrics.Read();Console.WriteLine("metrics cycle {0}: {1}",i,now);
                    if(i==0){Pump(5000);Gc();baseline=Metrics.Read();baselineTypes=HandleTypes();Console.WriteLine("BASELINE SETTLED "+baseline);Console.WriteLine("BASELINE TYPES "+TypeSummary(baselineTypes));}
                }
                previous.Backend=null;previous=null;Pump(5000);Gc();var final=Metrics.Read();var finalTypes=HandleTypes();
                int aliveWindows=0,aliveBackends=0;foreach(var w in weakWindows)if(w.IsAlive)aliveWindows++;foreach(var w in weakBackends)if(w.IsAlive)aliveBackends++;
                Console.WriteLine("LIFETIME BASELINE "+baseline);Console.WriteLine("LIFETIME FINAL "+final);Console.WriteLine("LIFETIME DELTA "+final.Delta(baseline));Console.WriteLine("FINAL TYPES "+TypeSummary(finalTypes));Console.WriteLine("HANDLE TYPE DELTA "+TypeDelta(baselineTypes,finalTypes));for(int idle=0;idle<3;idle++){Gc();Console.WriteLine("IDLE METRICS "+idle+" "+Metrics.Read());}
                Console.WriteLine("Weak references still alive (diagnostic only): windows={0}/10, backends={1}/10",aliveWindows,aliveBackends);
                Need(final.Gdi<=baseline.Gdi+3,"GDI count grew above warm baseline");
                Need(final.User<=baseline.User+3,"USER count grew above warm baseline");
                // Native member/callback/worker assertions are hard gates; private
                // memory and overall handles/threads are diagnostics (process-wide
                // WinRT/DWM/framework caches can persist independently of windows).
                Console.WriteLine("PASS 10 app real WGC open/close cycles after two warmups; all per-window native lifetime assertions passed");
            }
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
