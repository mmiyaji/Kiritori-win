using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

internal class LiveFpsActualProbe
{
    const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static object Field(object o,string n)=>o.GetType().GetField(n,All).GetValue(o);
    static void Field(object o,string n,object v)=>o.GetType().GetField(n,All).SetValue(o,v);
    static object Call(object o,string n,params object[] x)=>o.GetType().GetMethod(n,All).Invoke(o,x);
    static void Prop(object o,string n,object v)=>o.GetType().GetProperty(n,All).SetValue(o,v);
    static void Need(bool b,string msg){if(!b)throw new InvalidOperationException(msg);}
    static int phase;
    static bool tiny;
    static Form source;
    static double Millis(long ticks)=>1000d*ticks/Stopwatch.Frequency;
    static void Pump(int ms)
    {
        var w=Stopwatch.StartNew();long next=0;
        while(w.ElapsedMilliseconds<ms)
        {
            if(source!=null && w.ElapsedMilliseconds>=next)
            {
                phase++; source.Invalidate(); source.Update();
                next=w.ElapsedMilliseconds+8;
            }
            Application.DoEvents();Thread.Sleep(1);
        }
    }
    static void PaintSource(object sender,PaintEventArgs e)
    {
        var g=e.Graphics;
        if(tiny)
        {
            g.Clear(Color.White);
            using(var b=new SolidBrush((phase&1)==0?Color.DarkRed:Color.DarkBlue))
                g.FillRectangle(b,3,5,1,1);
        }
        else
        {
            g.Clear(Color.FromArgb(70+(phase*7)%180,50+(phase*11)%180,40+(phase*13)%180));
            using(var b=new SolidBrush(Color.White))g.FillRectangle(b,0,0,10+(phase*3)%130,20);
        }
    }
    static string Summary(List<long> values,int ms)
    {
        double fps=values.Count*1000d/ms;
        var deltas=values.Zip(values.Skip(1),(a,b)=>Millis(b-a)).OrderBy(x=>x).ToArray();
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,"n={0},fps={1:F2},median_ms={2:F2},p95_ms={3:F2}",values.Count,fps,
            deltas.Length==0?0:deltas[deltas.Length/2],deltas.Length==0?0:deltas[Math.Min(deltas.Length-1,(int)(deltas.Length*.95))]);
    }
    static Delegate Attach(object backend,Action tick)
    {
        var ev=backend.GetType().GetEvent("FrameArrived",All);
        var invoke=ev.EventHandlerType.GetMethod("Invoke");
        var arg=Expression.Parameter(invoke.GetParameters()[0].ParameterType,"frame");
        var body=Expression.Call(Expression.Constant(tick),typeof(Action).GetMethod("Invoke"));
        var handler=Expression.Lambda(ev.EventHandlerType,body,arg).Compile();
        ev.AddEventHandler(backend,handler);
        return handler;
    }
    static string FieldOr(object o,string name)
    {
        var f=o.GetType().GetField(name,All);return f==null?"?":Convert.ToString(f.GetValue(o),System.Globalization.CultureInfo.InvariantCulture);
    }
    static void Cases(Assembly a,int mode,object settings,Rectangle area)
    {
        Prop(settings,"LivePreviewCaptureBackend",mode);
        Prop(settings,"LivePreviewRenderPolicy",0);
        var t=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
        Rectangle region=source.RectangleToScreen(source.ClientRectangle);
        using(var live=(Form)Activator.CreateInstance(t))
        {
            live.StartPosition=FormStartPosition.Manual;live.Location=new Point(area.Left+320,area.Top+40);
            Prop(live,"CaptureRect",region);Prop(live,"SourceRectPhysical",region);
            live.Show();live.Location=new Point(area.Left+320,area.Top+40);live.TopMost=true;live.Activate();Pump(650);
            var backend=Field(live,"_backend");
            Need(backend!=null,"No actual capture backend");
            string kind=Convert.ToString(Field(live,"_effectiveCaptureBackend"));
            var arrivals=new List<long>();var paints=new List<long>();object sync=new object();bool measure=false;object last=null;
            var handler=Attach(backend,()=>{lock(sync)if(measure)arrivals.Add(Stopwatch.GetTimestamp());});
            PaintEventHandler painted=(s,e)=>{
                object frame;lock(Field(live,"_frameSync"))frame=Field(live,"_latest");
                lock(sync){if(!measure||frame==null||ReferenceEquals(frame,last))return;last=frame;paints.Add(Stopwatch.GetTimestamp());}
            };
            live.Paint+=painted;
            try
            {
                Action<string,int> run=(label,ms)=>{
                    // Start at current published reference; incidental redraws do not count.
                    object current;lock(Field(live,"_frameSync"))current=Field(live,"_latest");
                    lock(sync){arrivals.Clear();paints.Clear();last=current;measure=true;}
                    var sw=Stopwatch.StartNew();Pump(ms);sw.Stop();
                    lock(sync){measure=false;
                        Console.WriteLine("actual,{0},{1},source[{2}],unique_paint[{3}],hud_source={4},hud_paint={5},backend_demand={6}",
                            kind,label,Summary(arrivals,(int)sw.ElapsedMilliseconds),Summary(paints,(int)sw.ElapsedMilliseconds),
                            FieldOr(live,"_srcFps"),FieldOr(live,"_dispFps"),FieldOr(live,"_effectiveBackendFps"));
                        if(label=="paused")
                            Need(paints.Count==0 && arrivals.Count<=4,kind+" pause must stop presentation and reduce producer demand");
                        else if(label=="one-pixel-hash")
                            Need(paints.Count>0,kind+" lost a real off-grid pixel change");
                        else
                        {
                            // Actual source availability may be lower than the requested cap.
                            // The presentation layer must not halve that available rate.
                            int cap=label=="resume60"?60:int.Parse(label.Substring(3));
                            Need(arrivals.Count>=5,kind+" no sustained source frames");
                            Need(paints.Count>=arrivals.Count*0.75,kind+" presentation dropped more than 25% of available changing frames");
                            Need(paints.Count<=cap*sw.ElapsedMilliseconds/1000d+2,kind+" exceeded presentation cap");
                        }
                    }
                };
                foreach(int cap in new[]{10,15,30,60})
                {
                    Prop(live,"MaxFps",cap);Pump(450);run("cap"+cap,2200);
                }
                Prop(live,"MaxFps",15);Pump(350);
                Call(live,"TogglePause");Pump(300);run("paused",2200);
                Call(live,"TogglePause");Prop(live,"MaxFps",60);run("resume60",1600);
                // A one-pixel change that won't hit the old 8px sampling grid.
                Prop(live,"MaxFps",15);Field(live,"_policy",Enum.Parse(a.GetType("Kiritori.Helpers.RenderPolicy"),"HashSkip"));
                tiny=true;Pump(600);run("one-pixel-hash",1600);tiny=false;
            }
            finally
            {
                live.Paint-=painted;
                backend.GetType().GetEvent("FrameArrived",All).RemoveEventHandler(backend,handler);
                live.Close();Pump(160);
            }
            if(mode==2&&kind!="GPU/WGC")Console.WriteLine("WGC unavailable, fallback measured instead: "+kind);
        }
    }
    [STAThread] static int Main(string[] args)
    {
        try
        {
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("LiveFpsActualProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var a=Assembly.LoadFrom(args[0]);var settings=a.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            var optType=a.GetType("Kiritori.Services.Logging.LoggerOptions",true);var opt=Activator.CreateInstance(optType);optType.GetField("Enabled").SetValue(opt,false);
            a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            Prop(settings,"LivePreviewShowTitlebar",false);
            var area=Screen.PrimaryScreen.WorkingArea;
            using(source=new Form{StartPosition=FormStartPosition.Manual,Location=new Point(area.Left+28,area.Top+40),ClientSize=new Size(160,120),FormBorderStyle=FormBorderStyle.None,BackColor=Color.Navy,TopMost=true,ShowInTaskbar=false})
            {source.Paint+=PaintSource;source.Show();Pump(300);Cases(a,1,settings,area);Cases(a,2,settings,area);source.Close();source=null;}
            Console.WriteLine("PASS actual source and unique preview paint timing measured for GDI/WGC(when available) on synthetic surface");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
