using System;
using System.Drawing;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.IO;

// Exact binary deterministic seams: no Form constructor, no HWND, no capture
// or screen observation. Only the supplied synthetic bitmap is recorded.
internal static class LiveCaptureFailureProbe
{
    static readonly BindingFlags F=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance;
    static void Set(object o,string name,object value)=>o.GetType().GetField(name,F).SetValue(o,value);
    static object Get(object o,string name)=>o.GetType().GetField(name,F).GetValue(o);
    static object Call(object o,string name,params object[] args)=>o.GetType().GetMethod(name,F).Invoke(o,args);
    static void Need(bool v,string message){if(!v)throw new InvalidOperationException(message);}
    static object Bare(Assembly a,Type form)
    {
        var instance=FormatterServices.GetUninitializedObject(form);
        GC.SuppressFinalize(instance);
        Set(instance,"_frameSync",new object());Set(instance,"_captureControlSync",new object());
        Set(instance,"_previewPresentationSync",new object());Set(instance,"_gifSync",new object());
        Set(instance,"_gifClock",new Stopwatch());
        Set(instance,"_mp4InputSync",new object());
        Set(instance,"_liveMenuText",Activator.CreateInstance(form.GetField("_liveMenuText",F).FieldType));
        var d=a.GetType("Kiritori.Views.LiveCapture.FrameRateDeadline",true);
        foreach(var n in new[]{"_previewDeadline","_mp4InputDeadline","_gifInputDeadline"})
            Set(instance,n,Activator.CreateInstance(d,F,null,new object[]{Stopwatch.Frequency},null));
        return instance;
    }
    static object SyntheticIdentity(Assembly a,Rectangle rect)
    {
        var id=a.GetType("Kiritori.Views.LiveCapture.CaptureSourceIdentity",true);
        var disp=id.GetNestedType("Display",F);var listType=typeof(List<>).MakeGenericType(disp);
        var list=(IList)Activator.CreateInstance(listType);
        object display=Activator.CreateInstance(disp);
        disp.GetField("Handle",F).SetValue(display,(IntPtr)1);
        disp.GetField("Name",F).SetValue(display,"synthetic display");
        disp.GetField("Bounds",F).SetValue(display,new Rectangle(0,0,1920,1080));list.Add(display);
        var delegateType=typeof(Func<,>).MakeGenericType(typeof(Rectangle),listType);
        var reader=Expression.Lambda(delegateType,Expression.Constant(list,listType),Expression.Parameter(typeof(Rectangle),"r")).Compile();
        return id.GetMethod("Capture",F,null,new[]{typeof(Rectangle),delegateType},null).Invoke(null,new[]{(object)rect,reader});
    }
    static void FailureCases(Assembly a,Type ft)
    {
        var gt=a.GetType("Kiritori.Views.LiveCapture.GdiCaptureBackend",true);
        var gdi=Activator.CreateInstance(gt,true);
        var form=Bare(a,ft);
        Set(form,"_selectedSourceIdentity",SyntheticIdentity(a,new Rectangle(0,0,4,4)));
        ft.GetProperty("SourceRectPhysical",F).SetValue(form,new Rectangle(0,0,4,4));
        Set(form,"_previewActive",true);Set(form,"_backend",gdi);Set(gdi,"_running",true);
        Set(form,"_validatedFrameSequence",1L);Set(form,"_validatedBackendGeneration",0);
        using(var seed=new Bitmap(4,4))
        {
            Set(form,"_latest",seed);
            var sw=Stopwatch.StartNew();
            bool result=((Task<bool>)Call(form,"PrepareRecordingFrameAsync",CancellationToken.None)).GetAwaiter().GetResult();
            Need(!result && sw.ElapsedMilliseconds>=1800,"GDI accepted stale seed without a fresh capture attempt");
            Console.WriteLine("PASS no-fresh GDI seed rejected in "+sw.ElapsedMilliseconds+"ms");
        }
        var method=gt.GetMethod("CaptureFailureExpired",F);
        object[] fresh={-1L};Need(!(bool)method.Invoke(null,fresh),"First acquisition failure must tolerate retry");
        object[] expired={Stopwatch.GetTimestamp()-3*Stopwatch.Frequency};
        Need((bool)method.Invoke(null,expired),"Persistent capture failure did not expire");
        Console.WriteLine("PASS GDI failure grace expires (synthetic monotonic ticks, no monitor capture)");
    }
    static void MovingWgcWatermark(Assembly a,Type ft)
    {
        var gpu=Activator.CreateInstance(a.GetType("Kiritori.Views.LiveCapture.WindowsGraphicsCaptureBackend",true),true);
        var form=Bare(a,ft);
        Set(form,"_selectedSourceIdentity",SyntheticIdentity(a,new Rectangle(0,0,4,4)));
        ft.GetProperty("SourceRectPhysical",F).SetValue(form,new Rectangle(0,0,4,4));
        Set(form,"_previewActive",true);Set(form,"_backend",gpu);Set(gpu,"_running",true);
        Set(form,"_validatedFrameSequence",1L);Set(form,"_validatedBackendGeneration",0);
        Set(form,"_validatedProducerSequence",4L);
        Set(gpu,"_latestOfferedSequence",5L);Set(gpu,"_processingFrame",true);
        using(var frame=new Bitmap(4,4))
        {
            Set(form,"_latest",frame);
            var task=(Task<bool>)Call(form,"PrepareRecordingFrameAsync",CancellationToken.None);
            Thread.Sleep(100);
            lock(Get(form,"_frameSync")) Set(form,"_validatedFrameSequence",2L); // an earlier producer frame still in flight
            Thread.Sleep(100);
            Need(!task.IsCompleted,"Earlier source sequence incorrectly released recording prep");
            lock(Get(form,"_frameSync")) {
                Set(form,"_validatedFrameSequence",3L);Set(form,"_validatedProducerSequence",5L);
            }
            lock(Get(gpu,"_pendingSync")) Set(gpu,"_latestOfferedSequence",6L); // moving source never fully idle
            Need(task.Wait(1000) && task.GetAwaiter().GetResult(),"Moving WGC source waited for empty producer despite reaching request watermark");
            Console.WriteLine("PASS WGC preparation waits required source sequence5, accepts it while sequence6 still pending");
        }
    }
    static void CloseClock(Assembly a,Type ft,string ffmpeg,string output)
    {
        Need(!File.Exists(output),"Probe requires new scratch output");
        var rt=a.GetType("Kiritori.Services.Recording.FfmpegPipeRecorder",true);
        var opt=Activator.CreateInstance(a.GetType("Kiritori.Services.Recording.FfmpegPipeOptions",true),true);
        Set(opt,"OutputPath",output);Set(opt,"Width",32);Set(opt,"Height",32);Set(opt,"Fps",30);Set(opt,"FfmpegPath",ffmpeg);
        var rec=Activator.CreateInstance(rt,F,null,new[]{opt},null);
        Call(rec,"Start",null,null);
        using(var frame=new Bitmap(32,32)){
            using(var graphics=Graphics.FromImage(frame))graphics.Clear(Color.Red);
            Call(rec,"UpdateLatestFrame",frame);
        }
        var form=Bare(a,ft);
        Set(form,"_rec",rec);
        var gdi=Activator.CreateInstance(a.GetType("Kiritori.Views.LiveCapture.GdiCaptureBackend",true),true);
        var sleeper=new Thread(()=>Thread.Sleep(1500)){IsBackground=true};sleeper.Start();
        Set(gdi,"_running",true);Set(gdi,"_thread",sleeper);Set(form,"_backend",gdi);
        Thread.Sleep(200);
        long seed=(long)Get(rec,"_seedTimestamp"), atClose=Stopwatch.GetTimestamp();
        long expected=(long)rt.GetMethod("TargetFrameCount",F).Invoke(null,new object[]{atClose-seed,30,Stopwatch.Frequency});
        Call(form,"DisposeLiveResources");
        long actual=(long)Get(rec,"_stopTarget");
        bool complete=(bool)ft.GetMethod("WaitForAllRecorderStopsOnExit",F).Invoke(null,new object[]{25000});
        Need(complete && File.Exists(output),"Close did not complete real synthetic recording");
        Need(actual>=expected && actual<=expected+2,"Slow native stop artificially lengthened recording");
        Need((int)Get(rec,"_writtenFrames")==actual,"Final frozen frame count mismatch");
        sleeper.Join();
        Console.WriteLine("PASS close intent frozen: expected="+expected+" actual="+actual+" with synthetic 500ms backend stop delay");
    }
    static void Mp4TrailingInput(Assembly a,Type ft,string ffmpeg,string output)
    {
        Need(!File.Exists(output),"Probe requires new trailing output");
        var rt=a.GetType("Kiritori.Services.Recording.FfmpegPipeRecorder",true);
        var opt=Activator.CreateInstance(a.GetType("Kiritori.Services.Recording.FfmpegPipeOptions",true),true);
        Set(opt,"OutputPath",output);Set(opt,"Width",32);Set(opt,"Height",32);Set(opt,"Fps",5);Set(opt,"FfmpegPath",ffmpeg);
        var rec=Activator.CreateInstance(rt,F,null,new[]{opt},null);
        var gpu=Activator.CreateInstance(a.GetType("Kiritori.Views.LiveCapture.WindowsGraphicsCaptureBackend",true),true);
        var form=Bare(a,ft);
        Set(form,"_selectedSourceIdentity",SyntheticIdentity(a,new Rectangle(0,0,32,32)));
        ft.GetProperty("SourceRectPhysical",F).SetValue(form,new Rectangle(0,0,32,32));
        Set(form,"_backend",gpu);Set(gpu,"_running",true);Set(form,"_rec",rec);Set(form,"_effectiveBackendFps",60);
        var deadline=Get(form,"_mp4InputDeadline");
        var effect=Enum.Parse(a.GetType("Kiritori.Views.LiveCapture.LiveFrameEffect",true),"None");
        Call(rec,"Start",null,null);
        using(var red=new Bitmap(32,32,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
        using(var green=new Bitmap(32,32,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
        using(var blue=new Bitmap(32,32,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
        {
            using(var g=Graphics.FromImage(red))g.Clear(Color.Red);
            using(var g=Graphics.FromImage(green))g.Clear(Color.Lime);
            using(var g=Graphics.FromImage(blue))g.Clear(Color.Blue);
            Call(rec,"UpdateLatestFrame",red);
            Need((bool)Call(deadline,"TryTake",Stopwatch.GetTimestamp(),5),"Failed to arm independent input deadline");
            Call(form,"OfferMp4InputFrame",green,rec,gpu,0,effect,8,null);
            var pending=Get(form,"_mp4TrailingBuffer");
            Need(pending!=null && Get(form,"_mp4TrailingRecorder")==rec,"First changed frame was not retained");
            Call(form,"OfferMp4InputFrame",blue,rec,gpu,0,effect,8,null);
            Need(Object.ReferenceEquals(pending,Get(form,"_mp4TrailingBuffer")),"Trailing raw copy allocated a second slot");
            Thread.Sleep(750);
            Need(Get(form,"_mp4TrailingRecorder")==null,"Final changed frame was not flushed without another source event");
        }
        ((Task)Call(rec,"StopAsync",20000)).GetAwaiter().GetResult();
        Call(form,"ClearMp4Trailing");
        Call(rec,"Dispose");
        Need(File.Exists(output),"Trailed synthetic recording missing");
        Console.WriteLine("PASS MP4 last WGC sampler input retained and flushed: "+output);
        using(var src=new Bitmap(3840,2160,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
        using(var dst=new Bitmap(3840,2160,System.Drawing.Imaging.PixelFormat.Format32bppPArgb))
        {
            var copy=ft.GetMethod("CopyRawMp4Frame",F);
            copy.Invoke(null,new object[]{src,dst});
            var sw=Stopwatch.StartNew();
            for(int i=0;i<30;i++)copy.Invoke(null,new object[]{src,dst});
            Console.WriteLine("4K reusable raw slot copy average "+(sw.Elapsed.TotalMilliseconds/30).ToString("0.000")+" ms (synthetic CPU, 30 copies)");
        }
    }
    static int Main(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            var a=Assembly.LoadFrom(args[0]);
            var logger=Activator.CreateInstance(a.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            logger.GetType().GetField("Enabled").SetValue(logger,false);
            a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",F).Invoke(null,new[]{logger});
            var ft=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
            FailureCases(a,ft);
            MovingWgcWatermark(a,ft);
            CloseClock(a,ft,args[1],args[2]);
            Mp4TrailingInput(a,ft,args[1],Path.ChangeExtension(args[2],".trailing.mp4"));
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
