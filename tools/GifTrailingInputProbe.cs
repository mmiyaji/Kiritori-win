using System;
using System.Collections;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;

internal static class GifTrailingInputProbe
{
    const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    const long FrameBytes=24*24*4;
    static object F(object o,string name)=>o.GetType().GetField(name,All).GetValue(o);
    static void F(object o,string name,object value)=>o.GetType().GetField(name,All).SetValue(o,value);
    static object Call(object o,string name,params object[] args)=>o.GetType().GetMethod(name,All).Invoke(o,args);
    static void P(object o,string name,object value)=>o.GetType().GetProperty(name,All).SetValue(o,value);
    static void Need(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    static Bitmap Frame(Color c){var b=new Bitmap(24,24,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(b))g.Clear(c);return b;}
    static void Disposed(Bitmap b){bool disposed=false;try{b.GetPixel(0,0);}catch{disposed=true;}Need(disposed,"superseded bitmap not disposed");}
    static void Wait(Func<bool> ready,int ms,string message){var sw=Stopwatch.StartNew();while(!ready()&&sw.ElapsedMilliseconds<ms)Thread.Sleep(5);Need(ready(),message);}

    static void Case(Assembly a,string directory,bool stopFlush)
    {
        var windowType=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
        var optionsType=a.GetType("Kiritori.Views.LiveCapture.GifRecordOptions",true);
        var eventType=a.GetType("Kiritori.Views.LiveCapture.LiveCaptureFrameEventArgs",true);
        using(var live=(System.Windows.Forms.Form)Activator.CreateInstance(windowType))
        using(var blue=Frame(Color.Blue))
        using(var green=Frame(Color.Lime))
        {
            object queue=Activator.CreateInstance(windowType.GetField("_gifQueue",All).FieldType,new object[]{120});
            var frames=(IList)Activator.CreateInstance(windowType.GetField("_gifFrames",All).FieldType);
            var delays=(IList)Activator.CreateInstance(windowType.GetField("_gifDelaysCs",All).FieldType);
            frames.Add(Frame(Color.Red));delays.Add(0);
            object opt=Activator.CreateInstance(optionsType);
            P(opt,"GifFps",10);
            F(live,"_gifQueue",queue);F(live,"_gifFrames",frames);F(live,"_gifDelaysCs",delays);
            F(live,"_gifOpt",opt);F(live,"_gifBufferedBytes",FrameBytes);
            F(live,"_gifLastMs",0L);F(live,"_effectiveBackendFps",15);F(live,"_maxFps",15);
            var clock=(Stopwatch)F(live,"_gifClock");clock.Restart();
            // Deterministically place the next 10fps sampling slot beyond this
            // injected final change (clock phase seam, not a desktop timing race).
            var deadline=F(live,"_gifInputDeadline");
            Need((bool)Call(deadline,"TryTake",Stopwatch.GetTimestamp()+2*Stopwatch.Frequency,10),"deadline setup");
            Wait(()=>clock.ElapsedMilliseconds>=40,2000,"clock");
            object evt=eventType.GetConstructor(new[]{typeof(Bitmap),typeof(bool)}).Invoke(new object[]{blue,false});
            Call(live,"OnFrameArrived",evt);
            Bitmap replaced;
            lock(F(live,"_gifSync"))
            {
                replaced=(Bitmap)F(live,"_gifTrailingFrame");
                Need(replaced!=null&&replaced.GetPixel(4,4).B>220,"rejected changed frame not retained");
                Need((long)F(live,"_gifQueuedBytes")==FrameBytes,"one trailing frame not reserved");
                Need((int)queue.GetType().GetProperty("Count").GetValue(queue)==0,"early queue admission");
            }
            evt=eventType.GetConstructor(new[]{typeof(Bitmap),typeof(bool)}).Invoke(new object[]{green,false});
            Call(live,"OnFrameArrived",evt);
            lock(F(live,"_gifSync"))
            {
                Need((long)F(live,"_gifQueuedBytes")==FrameBytes,"trailing replacement increased budget");
                Need(((Bitmap)F(live,"_gifTrailingFrame")).GetPixel(4,4).G>220,"latest changed pixel lost");
            }
            Disposed(replaced);

            // No further frame arrival: only the independently armed deadline
            // or a valid Stop may publish the final green sample.
            if(stopFlush)
            {
                Wait(()=>clock.ElapsedMilliseconds-(long)F(live,"_gifTrailingCapturedMs")>=40,2000,"stop hold");
                Need(F(live,"_gifTrailingFrame")!=null,"stop fixture missed pending interval");
            }
            else
            {
                Wait(()=>{lock(F(live,"_gifSync"))return F(live,"_gifTrailingFrame")==null&&
                    (int)queue.GetType().GetProperty("Count").GetValue(queue)==1;},4500,"static final frame never flushed");
                Need((long)F(live,"_gifQueuedBytes")==FrameBytes,"pending-to-queue double reservation");
                Thread.Sleep(40);
            }

            Exception workerError=null;
            var worker=new Thread(()=>{try{Call(live,"GifWorkerLoop",queue,opt);}catch(Exception ex){workerError=ex;}});
            worker.IsBackground=true;worker.Start();F(live,"_gifWorkerThread",worker);
            string output=Path.Combine(directory,stopFlush?"stop-trailing.gif":"timer-trailing.gif");
            F(live,"_gifStopGate",1);
            long stopMs=clock.ElapsedMilliseconds;
            Call(live,"StopGifRecordAndSave",output);
            Need((bool)windowType.GetMethod("WaitForAllRecorderStopsOnExit",All).Invoke(null,new object[]{10000}),"finalization timeout");
            Need(workerError==null&&File.Exists(output),"no completed GIF");
            Need(F(live,"_gifTrailingTimer")==null&&F(live,"_gifTrailingFrame")==null,"trailing timer/frame retained");
            Need((long)F(live,"_gifQueuedBytes")==0&&(long)F(live,"_gifBufferedBytes")==0,"ownership leaked");
            using(var gif=new Bitmap(output))
            {
                var dim=FrameDimension.Time;int count=gif.GetFrameCount(dim);
                Need(count==2,"expected red seed + latest green, not superseded blue");
                gif.SelectActiveFrame(dim,1);
                Need(gif.GetPixel(4,4).G>220&&gif.GetPixel(4,4).B<30,"decoded final green frame missing");
                var times=gif.GetPropertyItem(0x5100).Value;int centi=0;
                for(int i=0;i<count;i++){int duration=BitConverter.ToInt32(times,i*4);Need(duration>=2,"short GIF delay");centi+=duration;}
                Need(Math.Abs(centi*10-stopMs)<80,"GIF timeline inflated");
                Console.WriteLine("PASS {0}: {1} frames, wall={2}ms GIF={3}ms, latest green, zero reservations",
                    stopFlush?"stop-flush":"deadline-flush",count,stopMs,centi*10);
            }
        }
    }

    [STAThread] static int Main(string[] args)
    {
        try
        {
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath
                .IndexOf("GifTrailingInputProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            var a=Assembly.LoadFrom(args[0]);
            var logger=Activator.CreateInstance(a.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            F(logger,"Enabled",false);F(logger,"WriteToFile",false);F(logger,"WriteToDebug",false);
            a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{logger});
            string output=Path.GetFullPath(args[1]);Need(!Directory.Exists(output),"new scratch output required");
            Directory.CreateDirectory(output);
            Case(a,output,false);Case(a,output,true);
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
