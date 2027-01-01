using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

// No Form construction, HWND or desktop capture. Loaded exact candidate only.
internal static class GpuPreviewOptInProbe
{
    const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static object Get(object o,string k)=>o.GetType().GetField(k,Any).GetValue(o);
    static void Set(object o,string k,object v)=>o.GetType().GetField(k,Any).SetValue(o,v);
    static object Call(object o,string k,params object[] args)=>o.GetType().GetMethod(k,Any).Invoke(o,args);
    static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
    static Bitmap Pixel(Color c){var b=new Bitmap(32,32);using(var g=Graphics.FromImage(b))g.Clear(c);return b;}
    static object SyntheticIdentity(Assembly a,Rectangle rect)
    {
        var id=a.GetType("Kiritori.Views.LiveCapture.CaptureSourceIdentity",true);
        var disp=id.GetNestedType("Display",Any);var listType=typeof(List<>).MakeGenericType(disp);
        var list=(IList)Activator.CreateInstance(listType);
        object display=Activator.CreateInstance(disp);
        disp.GetField("Handle",Any).SetValue(display,(IntPtr)1);
        disp.GetField("Name",Any).SetValue(display,"synthetic display");
        disp.GetField("Bounds",Any).SetValue(display,new Rectangle(0,0,1920,1080));list.Add(display);
        var delegateType=typeof(Func<,>).MakeGenericType(typeof(Rectangle),listType);
        var reader=Expression.Lambda(delegateType,Expression.Constant(list,listType),Expression.Parameter(typeof(Rectangle),"r")).Compile();
        return id.GetMethod("Capture",Any,null,new[]{typeof(Rectangle),delegateType},null).Invoke(null,new[]{(object)rect,reader});
    }
    static int Main(string[] args)
    {
        try
        {
            const string key="KIRITORI_EXPERIMENTAL_GPU_PREVIEW";
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            var a=Assembly.LoadFrom(args[0]);var ft=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
            var gate=ft.GetProperty("DirectPreviewAllowed",Any);
            foreach(var value in new[]{null,"","1"})
            { Environment.SetEnvironmentVariable(key,value);Need((bool)gate.GetValue(null),"Default direct rejected for "+value); }
            Environment.SetEnvironmentVariable(key,"0");Need(!(bool)gate.GetValue(null),"Explicit CPU compatibility mode ignored");
            Console.WriteLine("PASS direct default and explicit CPU compatibility override");
            var backend=Activator.CreateInstance(a.GetType("Kiritori.Views.LiveCapture.WindowsGraphicsCaptureBackend",true),true);
            Need(!(bool)backend.GetType().GetProperty("DirectPreviewEnabled",Any).GetValue(backend),"Default backend configured direct");
            var form=FormatterServices.GetUninitializedObject(ft);GC.SuppressFinalize(form);
            Set(form,"_frameSync",new object());Set(form,"_previewPresentationSync",new object());
            Set(form,"_backend",backend);Set(form,"_backendGeneration",3);Set(form,"_directGpuBackend",backend);
            Set(form,"_validatedBackendGeneration",3);Set(form,"_validatedProducerSequence",2L);
            Set(form,"_selectedSourceIdentity",SyntheticIdentity(a,new Rectangle(0,0,32,32)));
            ft.GetProperty("SourceRectPhysical",Any).SetValue(form,new Rectangle(0,0,32,32));
            Set(form,"_latest",Pixel(Color.Red));Set(backend,"_lastDirectSequence",5L);
            Set(form,"_paused",true);Set(form,"_maxFps",5);Set(form,"_effectiveBackendFps",5);
            Set(backend,"_running",true);Set(backend,"_latestOfferedSequence",6L);
            Need(Call(form,"CloneCurrentFrame")==null,"GPU current-output path leaked stale startup CPU bitmap");
            using(var blue=Pixel(Color.Blue))
            {
                // These two events are what the backend publishes at detach:
                // frozen displayed blue, then latest pending red; no subsequent
                // callback is injected. Ownership transfers into the pending slot.
                object[] frozenArgs={Pixel(Color.Blue),true,backend,3,5L,false};
                Call(form,"OfferPreviewFrame",frozenArgs);
                Need((bool)frozenArgs[5],"Paused displayed CPU handoff not retained");
                object[] latestArgs={Pixel(Color.Red),true,backend,3,6L,false};
                Call(form,"OfferPreviewFrame",latestArgs);
                Need((bool)latestArgs[5],"Paused latest source handoff not retained");
                Need((bool)Call(form,"RestoreDirectCpuFrame",backend,3,blue),"Exact last presented snapshot rejected");
                Need(((Bitmap)Get(form,"_latest")).GetPixel(0,0).ToArgb()==Color.Blue.ToArgb(),"Wrong GPU snapshot restored");
                Need((long)Get(form,"_validatedProducerSequence")==5L,"GPU snapshot source sequence lost");
                Need(!ReferenceEquals(blue,Get(form,"_latest")),"CPU frame ownership must be independent");
                Need((long)Get(form,"_pendingPreviewSourceSequence")==6L &&
                    ((Bitmap)Get(form,"_pendingPreviewFrame")).GetPixel(0,0).ToArgb()==Color.Red.ToArgb(),
                    "Restoring frozen blue discarded latest pending red");
                Set(form,"_paused",false);Set(form,"_previewActive",true);
                Call(form,"FlushPendingPreview");
                Need((long)Get(form,"_validatedProducerSequence")==6L &&
                    ((Bitmap)Get(form,"_latest")).GetPixel(0,0).ToArgb()==Color.Red.ToArgb(),
                    "Resume did not publish retained latest source without additional capture callbacks");
                Need((bool)Call(form,"RestoreDirectCpuFrame",backend,3,blue),"Newer ordinary CPU callback rejected");
                Need(((Bitmap)Get(form,"_latest")).GetPixel(0,0).ToArgb()==Color.Red.ToArgb(),"Late GPU snapshot overwrote newer CPU image");
                Set(form,"_directGpuBackend",null);
                Need(((Task<bool>)Call(form,"PrepareRecordingFrameAsync",CancellationToken.None)).GetAwaiter().GetResult(),
                    "Recording freshness gate did not accept exact latest retained source watermark");
                Set(form,"_directGpuBackend",backend);
                Console.WriteLine("PASS paused frozen blue, latest red pending preserved; resume and recording freshness accept exact seq6 without new callbacks");
            }
            Need(!(bool)Call(form,"DirectHandoffSourceMatches",backend,2),"Older backend generation accepted");
            Need((bool)Call(form,"DirectHandoffSourceMatches",backend,3),"Valid current source rejected");
            Set(form,"_selectedSourceIdentity",null); // simulated terminal source identity loss
            Need(!(bool)Call(form,"DirectHandoffSourceMatches",backend,3),"Lost source identity accepted");
            Set(backend,"_lastDirectSequence",7L);
            var retired=Pixel(Color.Magenta);
            Call(form,"InstallRetiredGpuSnapshot",backend,3,retired,7L);
            Need(ReferenceEquals(retired,Get(form,"_latest"))&&
                ((Bitmap)Get(form,"_latest")).GetPixel(0,0).ToArgb()==Color.Magenta.ToArgb(),
                "Terminal retained snapshot failed to preserve already-presented original source");
            var wrongGeneration=Pixel(Color.Yellow);
            Call(form,"InstallRetiredGpuSnapshot",backend,2,wrongGeneration,7L);
            Need(ReferenceEquals(retired,Get(form,"_latest")),"Late retired generation replaced frozen image");
            bool disposed=false;try{wrongGeneration.GetPixel(0,0);}catch(ArgumentException){disposed=true;}
            Need(disposed,"Rejected owned terminal snapshot leaked");
            Call(form,"DiscardUnsafeDirectStartup",backend,3);
            Need(ReferenceEquals(retired,Get(form,"_latest")),"Authenticated frozen terminal snapshot discarded");
            Console.WriteLine("PASS terminal retained image survives source identity loss; late generation rejected and disposed");
            Set(form,"_directGpuBackend",null);
            using(var cloned=(Bitmap)Call(form,"CloneCurrentFrame"))
                Need(cloned!=null&&cloned.GetPixel(0,0).ToArgb()==Color.Magenta.ToArgb(),"Legacy current frame clone broken");
            Set(backend,"_lastDirectSequence",8L);
            Call(form,"DiscardUnsafeDirectStartup",backend,3);
            Need(Get(form,"_latest")==null && (int)Get(form,"_validatedBackendGeneration")==-1,
                "Topology changed during handoff: stale prior image remained available");
            disposed=false;try{retired.GetPixel(0,0);}catch(ArgumentException){disposed=true;}
            Need(disposed,"Stale startup image not disposed");
            ((IDisposable)backend).Dispose();
            Console.WriteLine("PASS identity/generation revalidation and stale startup clearing; exact GPU snapshot ownership, newer CPU wins, default legacy snapshot");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
