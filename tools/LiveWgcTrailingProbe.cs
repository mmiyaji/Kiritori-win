using System;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// Run only on an isolated interactive QA desktop with a synthetic source.
internal static class LiveWgcTrailingProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    static object Field(object o, string n) => o.GetType().GetField(n, All).GetValue(o);
    static void Field(object o, string n, object v) => o.GetType().GetField(n, All).SetValue(o, v);
    static object Call(object o, string n, params object[] x) => o.GetType().GetMethod(n, All).Invoke(o, x);
    static void Prop(object o, string n, object v) => o.GetType().GetProperty(n, All).SetValue(o, v);
    static object Prop(object o, string n) => o.GetType().GetProperty(n, All).GetValue(o);
    static void Need(bool b,string m){ if(!b) throw new InvalidOperationException(m); }
    static void Pump(int ms)
    {
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(1);}
    }
    static bool Wait(Func<bool> test,int ms)
    {
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<ms){if(test())return true;Pump(8);}
        return test();
    }
    static void Change(Form source,Color color)
    { source.BackColor=color;source.Invalidate();source.Update(); }
    static bool AtColor(Form live, Color color)
    {
        lock(Field(live,"_frameSync"))
        {
            var frame=(Bitmap)Field(live,"_latest"); if(frame==null)return false;
            var pixel=frame.GetPixel(frame.Width/2,frame.Height/2);
            return Math.Abs(pixel.R-color.R)<15 && Math.Abs(pixel.G-color.G)<15 && Math.Abs(pixel.B-color.B)<15;
        }
    }
    static void ArmDeadline(object gate,int fps)
    {
        Call(gate,"Reset");
        Need((bool)Call(gate,"TryTake",Stopwatch.GetTimestamp(),fps),"deadline did not arm");
    }
    static void Mp4StaticTrailing(Form source, Form live, object backend, string ffmpeg, string dir, string decoder)
    {
        Directory.CreateDirectory(dir);
        string output = Path.Combine(dir,"wgc-mp4-static-trailing.mp4");
        string rgb = Path.Combine(dir,"wgc-mp4-static-trailing.rgb");
        Need(!File.Exists(output) && !File.Exists(rgb),"Fresh output directory required");
        Prop(live,"MaxFps",5);
        Change(source,Color.Red);
        Need(Wait(()=>AtColor(live,Color.Red),2000),"MP4 initial red source missing");
        Call(live,"StartRecordingMp4",output,ffmpeg);
        var recorder = Field(live,"_rec");
        Need(recorder!=null && (int)Field(Prop(recorder,"Options"),"Fps")==5,"MP4 start requires actual 5 FPS");
        Prop(live,"MaxFps",60);
        Call(live,"ApplyEffectiveBackendFps");
        Need((int)Field(live,"_effectiveBackendFps")==60,"MP4 trailing requires producer faster than 5 FPS");
        Pump(250);
        var gate=Field(live,"_mp4InputDeadline");
        Call(gate,"Reset");
        // Controlled clock phase widens the rejected interval but the
        // rejected changed frame itself enters via the real WGC backend.
        Need((bool)Call(gate,"TryTake",Stopwatch.GetTimestamp()+2*Stopwatch.Frequency,5),"MP4 phase setup");
        Change(source,Color.Blue);
        Need(Wait(()=>{
            lock(Field(live,"_mp4InputSync"))
            {
                var pending=(Bitmap)Field(live,"_mp4TrailingBuffer");
                if(pending==null || Field(live,"_mp4TrailingRecorder")==null)return false;
                var pixel=pending.GetPixel(pending.Width/2,pending.Height/2);
                return pixel.B>220 && pixel.R<40 && pixel.G<40;
            }
        },1800),"Actual final changed WGC frame did not enter MP4 rejected trailing slot");
        var frameEvent=backend.GetType().GetEvent("FrameArrived",All);
        var handler=(Delegate)Field(live,"_backendFrameHandler");
        frameEvent.RemoveEventHandler(backend,handler);
        try
        {
            Need(Wait(()=>{
                lock(Field(live,"_mp4InputSync"))
                    return Field(live,"_mp4TrailingRecorder")==null;
            },4500),"MP4 input deadline failed to flush final source without another callback");
            Pump(500);
            Call(live,"StopRecording");
            Field(live,"_mp4UiGeneration",(int)Field(live,"_mp4UiGeneration")+1);
            Need(Wait(()=>File.Exists(output),25000),"MP4 recording did not publish");
            Need(Field(live,"_mp4TrailingBuffer")==null && Field(live,"_mp4TrailingTimer")==null,
                "MP4 trailing input resource leak");
            var psi=new ProcessStartInfo(decoder,"-v error -i \""+output+"\" -vf scale=1:1 -f rawvideo -pix_fmt rgb24 -y \""+rgb+"\"")
            {UseShellExecute=false,CreateNoWindow=true};
            using(var process=Process.Start(psi))
            {
                Need(process.WaitForExit(20000) && process.ExitCode==0,"Independent MP4 decode failed");
            }
            var bytes=File.ReadAllBytes(rgb);
            Need(bytes.Length>=6 && bytes.Length%3==0,"MP4 decoder returned no frames");
            Need(bytes[0]>220 && bytes[1]<40 && bytes[2]<40,"MP4 first frame must be red");
            Need(bytes[bytes.Length-3]<40 && bytes[bytes.Length-2]<40 && bytes[bytes.Length-1]>220,
                "Decoded MP4 final frame stale (expected blue)");
            Console.WriteLine("PASS actual WGC preview60/MP4 5: rejected final blue frame, timer flush without subsequent source callbacks, independent decoded terminal blue ("+(bytes.Length/3)+" frames)");
        }
        finally
        {
            frameEvent.AddEventHandler(backend,handler);
        }
    }
    [STAThread] static int Main(string[] a)
    {
        try
        {
            Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("LiveWgcTrailingProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var asm=Assembly.LoadFrom(a[0]);
            var settings=asm.GetType("Kiritori.Properties.Settings").GetProperty("Default",All).GetValue(null);
            var logger=Activator.CreateInstance(asm.GetType("Kiritori.Services.Logging.LoggerOptions",true));
            logger.GetType().GetField("Enabled").SetValue(logger,false);
            asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{logger});
            Prop(settings,"LivePreviewShowTitlebar",false);Prop(settings,"LivePreviewShowStats",false);
            Prop(settings,"LivePreviewPrivacyMode",true);Prop(settings,"LivePreviewRenderPolicy",0);
            Prop(settings,"LivePreviewCaptureBackend",2);Prop(settings,"LivePreviewMaxFps",1);
            var area=Screen.PrimaryScreen.WorkingArea;
            var liveType=asm.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
            using(var source=new Form{StartPosition=FormStartPosition.Manual,Location=new Point(area.Left+40,area.Top+40),ClientSize=new Size(160,120),FormBorderStyle=FormBorderStyle.None,BackColor=Color.Red,TopMost=true,ShowInTaskbar=false})
            using(var live=(Form)Activator.CreateInstance(liveType))
            {
                source.Show();Pump(200);
                var rect=source.RectangleToScreen(source.ClientRectangle);
                Prop(live,"CaptureRect",rect);Prop(live,"SourceRectPhysical",rect);
                live.StartPosition=FormStartPosition.Manual;live.Location=new Point(area.Left+320,area.Top+40);
                live.Show();live.Location=new Point(area.Left+320,area.Top+40);live.TopMost=true;live.Activate();
                Need(Wait(()=>Field(live,"_validatedBackendGeneration").Equals(Field(live,"_backendGeneration")) && AtColor(live,Color.Red),2500),"No actual initial WGC source");
                var backend=Field(live,"_backend");
                Need((string)Field(live,"_effectiveCaptureBackend")=="GPU/WGC","Actual WGC backend required (no fallback)");
                // Force a known producer gap. Several changes in the gap must
                // leave the final blue frame pending, even with no new update.
                ArmDeadline(Field(backend,"_frameDeadline"),1);
                Change(source,Color.Green);Pump(35);Change(source,Color.Yellow);Pump(35);Change(source,Color.Blue);
                Need(Wait(()=>(bool)Prop(backend,"SourceFramePending"),300),"No producer trailing slot observed");
                Need(Wait(()=>AtColor(live,Color.Blue),2000),"Final static WGC source frame lost at producer");
                Console.WriteLine("PASS WGC producer final blue after three rapid source changes with 1 FPS gate");
                Pump(150);
                // Start recording preparation while the very last source frame
                // is pending behind producer pacing. It may not seed earlier blue.
                ArmDeadline(Field(backend,"_frameDeadline"),1);
                Change(source,Color.Orange);
                Need(Wait(()=>(bool)Prop(backend,"SourceFramePending"),300),"No pending final source for recording");
                var task=(Task<bool>)Call(live,"PrepareRecordingFrameAsync",CancellationToken.None);
                Need(Wait(()=>task.IsCompleted,2500)&&task.GetAwaiter().GetResult(),"WGC record freshness wait failed");
                Need(AtColor(live,Color.Orange),"Recording prepared a stale seed while producer held a newer frame");
                Console.WriteLine("PASS WGC preparation waits for retained producer frame");
                // Static source can be resumed without requiring a fictitious
                // new WGC event; a real previously validated same-session image is sufficient.
                Wait(()=>(bool)Prop(backend,"SourceFramePending")==false,1500);
                Call(live,"TogglePause");Pump(100);
                task=(Task<bool>)Call(live,"PrepareRecordingFrameAsync",CancellationToken.None);
                Need(Wait(()=>task.IsCompleted,2500)&&task.GetAwaiter().GetResult()&&AtColor(live,Color.Orange),"Static WGC resume failed");
                Console.WriteLine("PASS static WGC resume with validated frame");
                // Simulate other-sink demand without starting any recorder.
                // Consumer must still retain the final changed frame at 5 FPS.
                var opt=Activator.CreateInstance(asm.GetType("Kiritori.Services.Recording.FfmpegPipeOptions",true),true);
                Field(opt,"Width",160);Field(opt,"Height",120);Field(opt,"Fps",60);
                var recorder=Activator.CreateInstance(asm.GetType("Kiritori.Services.Recording.FfmpegPipeRecorder",true),All,null,new[]{opt},null);
                try
                {
                    Prop(live,"MaxFps",5);Field(live,"_rec",recorder);Call(live,"ApplyEffectiveBackendFps");
                    Need((int)Field(live,"_effectiveBackendFps")==60,"Producer demand not raised for consumer test");
                    ArmDeadline(Field(live,"_previewDeadline"),5);
                    Change(source,Color.Lime);
                    Need(Wait(()=>Field(live,"_pendingPreviewFrame")!=null,150),"No consumer trailing slot observed");
                    Need(Wait(()=>AtColor(live,Color.Lime),1500),"Final static WGC frame lost at preview consumer");
                    Console.WriteLine("PASS preview consumer final lime after faster producer");
                    // Producer continues changing at roughly 60 FPS while
                    // preview updates at 5 FPS. Starting a recording must
                    // reach its source watermark, not wait for idle queues.
                    Change(source,Color.Magenta);
                    var moving=(Task<bool>)Call(live,"PrepareRecordingFrameAsync",CancellationToken.None);
                    var movingClock=Stopwatch.StartNew();int phase=0;
                    while(!moving.IsCompleted && movingClock.ElapsedMilliseconds<2500)
                    { Change(source,Color.FromArgb(50+(phase*7)%180,40+(phase*9)%180,30+(phase*11)%180));phase++;Pump(16); }
                    Need(moving.IsCompleted && moving.GetAwaiter().GetResult(),"Moving WGC source starved recording preparation at low preview FPS");
                    Console.WriteLine("PASS changing WGC source reaches recording watermark in "+movingClock.ElapsedMilliseconds+"ms");
                }
                finally {Field(live,"_rec",null);((IDisposable)recorder).Dispose();}
                if(a.Length>=3) Mp4StaticTrailing(source,live,backend,a[1],a[2],a.Length>=4?a[3]:a[1]);
                var close=Stopwatch.StartNew();live.Close();
                Need(close.ElapsedMilliseconds<1000,"WGC close waited for native teardown");
                Need(Wait(()=>Field(backend,"_worker")==null,5000),"WGC worker did not finalize");
                Console.WriteLine("PASS WGC async close worker finalization");
                source.Close();
            }
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
    }
}
