using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class BareWgcProbe
{
    const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd,out RECT rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref POINT point);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X,Y; }
    static readonly Color[] Colors={Color.FromArgb(32,96,180),Color.FromArgb(180,70,40)};
    static int stage, accepted, frames;
    static Exception callbackError;
    static Size expectedSize;
    static readonly object Sync=new object();

    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
    static object Call(object obj,string method,params object[] args){return obj.GetType().GetMethod(method,All).Invoke(obj,args);}
    static bool CloseColor(Color a,Color b){return Math.Abs(a.R-b.R)<=8&&Math.Abs(a.G-b.G)<=8&&Math.Abs(a.B-b.B)<=8;}
    static void Frame<T>(T args)
    {
        Bitmap bitmap=null;bool owns=false;
        try
        {
            bitmap=(Bitmap)args.GetType().GetProperty("Bitmap",All).GetValue(args,null);
            owns=(bool)args.GetType().GetProperty("TransfersOwnership",All).GetValue(args,null);
            Need(bitmap!=null&&bitmap.Size==expectedSize,"WGC produced unexpected dimensions");
            Need(owns,"WGC did not transfer the Bitmap ownership");
            lock(Sync)
            {
                frames++;
                int current=stage;
                if(current>=Colors.Length)return;
                var expected=Colors[current];
                var x=bitmap.Width/2;var y=bitmap.Height/2;
                if(CloseColor(bitmap.GetPixel(x,y),expected)&&
                    CloseColor(bitmap.GetPixel(10,10),expected)&&
                    CloseColor(bitmap.GetPixel(bitmap.Width-11,10),expected)&&
                    CloseColor(bitmap.GetPixel(10,bitmap.Height-11),expected)&&
                    CloseColor(bitmap.GetPixel(bitmap.Width-11,bitmap.Height-11),expected))
                    accepted++;
            }
        }
        catch(Exception e){lock(Sync){if(callbackError==null)callbackError=e;}}
        finally {if(owns&&bitmap!=null)bitmap.Dispose();}
    }

    static void Failed(Exception e){lock(Sync){if(callbackError==null)callbackError=e;}}
    static Rectangle PhysicalCrop(Form form)
    {
        RECT r;POINT p=new POINT();
        Need(GetClientRect(form.Handle,out r)&&ClientToScreen(form.Handle,ref p),"Cannot map synthetic target");
        const int width=128,height=96;
        Need(r.Right-r.Left>=width+40&&r.Bottom-r.Top>=height+40,"Synthetic window too small");
        return new Rectangle(p.X+(r.Right-r.Left-width)/2,p.Y+(r.Bottom-r.Top-height)/2,width,height);
    }

    static void VerifyDependencies(Assembly kiritori,string scratch)
    {
        var expected=new Dictionary<string,Version>(StringComparer.OrdinalIgnoreCase){
            {"Vortice.Direct3D11",new Version(1,9,0,0)},{"Vortice.DirectX",new Version(1,9,0,0)},
            {"Vortice.DXGI",new Version(1,9,0,0)},{"Vortice.Mathematics",new Version(1,3,21,0)},
            {"SharpGen.Runtime",new Version(2,0,0,0)},{"SharpGen.Runtime.COM",new Version(2,0,0,0)},
            {"Microsoft.Bcl.HashCode",new Version(1,0,0,0)}
        };
        var resources=new HashSet<string>(kiritori.GetManifestResourceNames(),StringComparer.OrdinalIgnoreCase);
        foreach(var pair in expected)
        {
            Need(resources.Contains("costura."+pair.Key+".dll"),"Missing embedded runtime: "+pair.Key);
            var loaded=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name.Equals(pair.Key,StringComparison.OrdinalIgnoreCase))
                ?? Assembly.Load(pair.Key);
            Need(loaded.GetName().Version==pair.Value,"Unexpected runtime identity: "+loaded.FullName);
            var location=loaded.Location;
            Need(string.IsNullOrEmpty(location)||Path.GetFullPath(location).StartsWith(Path.GetFullPath(scratch)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),
                "Runtime DLL was not loaded from isolated Costura cache: "+location);
            Console.WriteLine("PASS embedded binding "+loaded.FullName+" | "+location);
        }
        Need(resources.Contains("costura.system.valuetuple.dll"),"Missing embedded Toolkit ValueTuple forwarder");
        var tuple=Assembly.Load("System.ValueTuple, Version=4.0.3.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51");
        Need(tuple.GetType("System.ValueTuple`2",true).Assembly==typeof(int).Assembly,"ValueTuple facade did not resolve framework type");
        // The CLR may unify .NET Framework type forwarders before Costura
        // executes. Report the actual loaded assembly, not a fake cache path.
        Console.WriteLine("PASS embedded ValueTuple resource + framework type resolution: "+tuple.FullName+" | "+tuple.Location);
        var hash=AppDomain.CurrentDomain.GetAssemblies().First(a=>a.GetName().Name=="Microsoft.Bcl.HashCode");
        var combine=hash.GetType("System.HashCode",true).GetMethods(BindingFlags.Public|BindingFlags.Static)
            .First(m=>m.Name=="Combine"&&m.GetParameters().Length==2&&m.IsGenericMethodDefinition)
            .MakeGenericMethod(typeof(int),typeof(int));
        Need(combine.Invoke(null,new object[]{11,22}) is int,"Bcl.HashCode actual Combine failed");
        Console.WriteLine("PASS Bcl.HashCode runtime invocation");
    }

    [STAThread]
    static int Main(string[] args)
    {
        object backend=null;Exception failure=null;
        try
        {
            Need(args.Length==2,"Usage: BareWgcProbe.exe Kiritori.exe scratch");
            var app=Path.GetFullPath(args[0]);var scratch=Path.GetFullPath(args[1]);
            Need(Directory.Exists(scratch),"Missing scratch");
            Need(!File.Exists(app+".config"),"Bare EXE unexpectedly has config sidecar");
            Need(!Directory.EnumerateFiles(Path.GetDirectoryName(app),"*.dll").Any(),"Bare EXE has DLL sidecars");
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var kiritori=Assembly.LoadFrom(app);
            var type=kiritori.GetType("Kiritori.Views.LiveCapture.WindowsGraphicsCaptureBackend",true);
            backend=Activator.CreateInstance(type,true);
            var frameEvent=type.GetEvent("FrameArrived",All);
            var frameArgs=frameEvent.EventHandlerType.GetGenericArguments()[0];
            var frame=Delegate.CreateDelegate(frameEvent.EventHandlerType,typeof(BareWgcProbe).GetMethod("Frame",All).MakeGenericMethod(frameArgs));
            frameEvent.AddEventHandler(backend,frame);
            type.GetEvent("CaptureFailed",All).AddEventHandler(backend,new Action<Exception>(Failed));
            using(var form=new Form{Text="Kiritori WGC synthetic test",FormBorderStyle=FormBorderStyle.None,StartPosition=FormStartPosition.Manual,
                ShowInTaskbar=false,TopMost=true,ClientSize=new Size(320,240),BackColor=Colors[0]})
            using(var timer=new System.Windows.Forms.Timer{Interval=40})
            {
                var area=Screen.PrimaryScreen.WorkingArea;
                form.Location=new Point(area.Left+Math.Max(20,(area.Width-320)/2),area.Top+Math.Max(20,(area.Height-240)/2));
                var watch=new Stopwatch();
                int heartbeat=0;
                // WGC may only emit on desktop content changes. Animate a tiny
                // marker outside the center crop to generate fresh frames.
                form.Paint+=(s,e)=>{using(var brush=new SolidBrush((heartbeat&1)==0?Color.White:Color.Black))
                    e.Graphics.FillRectangle(brush,4,4,10,10);};
                timer.Tick+=(s,e)=>{
                    try{
                        heartbeat++;form.Invalidate(new Rectangle(4,4,10,10));form.Update();
                        bool next=false,done=false;
                        lock(Sync){
                            if(callbackError!=null)throw callbackError;
                            if(accepted>=2){Console.WriteLine("PASS WGC actual synthetic pixels phase "+stage+" frames="+accepted+" size="+expectedSize); stage++;accepted=0;next=stage<Colors.Length;done=stage>=Colors.Length;}
                        }
                        if(next){form.BackColor=Colors[stage];form.Invalidate();form.Update();}
                        if(done){timer.Stop();Call(backend,"Stop");form.Close();}
                        else if(watch.Elapsed>TimeSpan.FromSeconds(15))throw new TimeoutException("WGC did not produce matching synthetic pixels; total frames="+frames);
                    }catch(Exception ex){failure=ex;timer.Stop();form.Close();}
                };
                form.Shown+=(s,e)=>form.BeginInvoke((Action)(()=>{
                    try{
                        form.Activate();form.Update();
                        var crop=PhysicalCrop(form);expectedSize=crop.Size;
                        var canArgs=new object[]{crop,null};
                        Need((bool)type.GetMethod("CanCapture",All).Invoke(null,canArgs),"WGC unsupported: "+canArgs[1]);
                        type.GetProperty("CaptureRectPhysical",All).SetValue(backend,crop,null);
                        type.GetProperty("CaptureRect",All).SetValue(backend,crop,null);
                        type.GetProperty("MaxFps",All).SetValue(backend,30,null);
                        Call(backend,"Start");watch.Start();timer.Start();
                    }catch(Exception ex){failure=ex;form.Close();}
                }));
                Application.Run(form);
            }
            if(failure!=null)throw failure;
            Need(stage==Colors.Length,"Capture exited before both synthetic colors");
            VerifyDependencies(kiritori,scratch);
            Console.WriteLine("PASS actual WGC direct backend (no GDI), two independent synthetic colors, no captured image retained");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
        finally{if(backend is IDisposable)((IDisposable)backend).Dispose();}
    }
}
