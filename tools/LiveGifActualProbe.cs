using System;
using System.Collections;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

class LiveGifActualProbe {
 const BindingFlags B=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static object F(object o,string n)=>o.GetType().GetField(n,B).GetValue(o);
 static void F(object o,string n,object x)=>o.GetType().GetField(n,B).SetValue(o,x);
 static object Call(object o,string n,params object[] x)=>o.GetType().GetMethod(n,B).Invoke(o,x);
 static void P(object o,string n,object x)=>o.GetType().GetProperty(n,B).SetValue(o,x);
 static void Need(bool ok,string msg){if(!ok)throw new InvalidOperationException(msg);}
 static Form source;static int phase;static bool animate=true;static Color fixedColor=Color.Red;
 static void Pump(int ms){
  var sw=Stopwatch.StartNew();long next=0;
  while(sw.ElapsedMilliseconds<ms){if(animate&&source!=null&&sw.ElapsedMilliseconds>=next){phase++;source.Invalidate();source.Update();next=sw.ElapsedMilliseconds+13;}Application.DoEvents();Thread.Sleep(1);}
 }
 static void Paint(object s,PaintEventArgs e){
  e.Graphics.Clear(Color.White);
  using(var b=new SolidBrush(animate?Color.FromArgb(20+(phase*13)%200,40+(phase*7)%200,60+(phase*5)%190):fixedColor))
   e.Graphics.FillRectangle(b,13,17,45,35);
 }
 static void One(Assembly a,object settings,int mode,int fps,string dir,Rectangle area){
  P(settings,"LivePreviewCaptureBackend",mode);P(settings,"LivePreviewRenderPolicy",0);P(settings,"LivePreviewMaxFps",fps);
  var t=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
  var region=source.RectangleToScreen(source.ClientRectangle);
  using(var live=(Form)Activator.CreateInstance(t)){
   t.GetField("_gifStartNoticeShownOnce",B).SetValue(null,true);
   P(live,"CaptureRect",region);P(live,"SourceRectPhysical",region);
   live.Show();live.Location=new Point(area.Left+320,area.Top+40);live.TopMost=true;Pump(700);
   var kind=(string)F(live,"_effectiveCaptureBackend");Need(F(live,"_backend")!=null,"no backend");
   int opaque=0,total=0;
   using(var raw=(Bitmap)Call(live,"CloneCurrentFrame")){
    Need(raw!=null,"no raw");total=raw.Width*raw.Height;
    for(int y=0;y<raw.Height;y++)for(int x=0;x<raw.Width;x++)if(raw.GetPixel(x,y).A==255)opaque++;
   }
   Console.WriteLine("raw,{0},{1},opaque={2}/{3}",kind,fps,opaque,total);
   var menu=(ToolStripMenuItem)F(live,"_miRecordingGif");
   // Exercise actual deferred menu start after paused-preview stale frame.
   Call(live,"TogglePause");Pump(250);
   Need((bool)F(live,"_paused"),"pause");
   menu.Checked=true;
   var wait=Stopwatch.StartNew();
   while(!menu.Checked&&wait.ElapsedMilliseconds<4500)Pump(15);
   Need(menu.Checked,"deferred GIF start failed");
   Need(!(bool)F(live,"_paused"),"recording did not resume preview");
   Need((int)F(live,"_effectiveBackendFps")==30,"GIF demand must reach 30");
   var clock=(Stopwatch)F(live,"_gifClock");
   Pump(1100);
   int first=(int)F(live,"_dispFps");long before=(long)F(live,"_frameSequence");
   Call(live,"TogglePause");Pump(1100);
   Need((bool)F(live,"_paused"),"pause during recording");
   Need((int)F(live,"_effectiveBackendFps")==30,"paused preview must maintain GIF demand");
   long after=(long)F(live,"_frameSequence");
   Need(before==after,"paused preview published new frame");
   Pump(500);
   string output=Path.Combine(dir,string.Format("gif-mode{0}-preview{1}.gif",mode,fps));
   long elapsed=clock.ElapsedMilliseconds;
   int count;long queued,buffered;
   lock(F(live,"_gifSync")){count=((IList)F(live,"_gifFrames")).Count;queued=(long)F(live,"_gifQueuedBytes");buffered=(long)F(live,"_gifBufferedBytes");}
   // Invoke real finalization with private explicit output to avoid production save directories.
   // Close immediately after queue detach so Explorer notification can't disrupt the fixture.
   F(live,"_gifStopGate",1);F(live,"_suppressGifCheckedChanged",true);menu.Checked=false;F(live,"_suppressGifCheckedChanged",false);
   Call(live,"StopGifRecordAndSave",output);live.Close();
   var done=Stopwatch.StartNew();while((int)F(live,"_gifStopGate")!=0&&done.ElapsedMilliseconds<25000)Pump(20);
   Need(File.Exists(output),"GIF not produced");
   Need((long)F(live,"_gifQueuedBytes")==0&&(long)F(live,"_gifBufferedBytes")==0,"GIF source reservation leak");
   using(var im=Image.FromFile(output)){
    var dim=new FrameDimension(im.FrameDimensionsList[0]);int frames=im.GetFrameCount(dim);var delay=im.GetPropertyItem(0x5100).Value;
    int centi=0;for(int j=0;j<delay.Length;j+=4)centi+=BitConverter.ToInt32(delay,j);
    // GDI+ reports all composited frames, independently of encoder internals.
    double uniqueFps=frames*1000d/elapsed;
    Console.WriteLine("result,{0},preview={1},display={2},queued={3},buffered={4},before_stop={5},frames={6},actual_fps={7:F2},wall_ms={8},gif_ms={9},bytes={10}",kind,fps,first,queued,buffered,count,frames,uniqueFps,elapsed,centi*10,new FileInfo(output).Length);
    Need(Math.Abs(centi*10-elapsed)<80,"GIF timing delta exceeds80ms");
    Need(uniqueFps>20,"GIF sampling constrained by preview or dropped unexpectedly");
    // Nonchanging white border and visibly changing color region.
    int different=0;Color last=Color.Empty;
    for(int i=0;i<frames;i++){im.SelectActiveFrame(dim,i);using(var b=new Bitmap(im)){
      var corner=b.GetPixel(0,0);Need(corner.R>240&&corner.G>240&&corner.B>240,"source crop contamination");
      var center=b.GetPixel(20,25);if(center!=last)different++;last=center;
    }}
    Need(different>elapsed/1000d*15,"insufficient visible updates");
   }
  }
  Pump(200);
 }
 static void StaticTrailing(Assembly a,object settings,string dir,Rectangle area){
  // A real WGC frame is rejected by the 10fps GIF consumer while the source
  // preview requests 15fps. Preserve it even when no further callbacks arrive.
  animate=false;fixedColor=Color.Red;source.Invalidate();source.Update();
  P(settings,"GifMaxFps",10);P(settings,"LivePreviewCaptureBackend",2);P(settings,"LivePreviewMaxFps",15);
  var t=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
  var region=source.RectangleToScreen(source.ClientRectangle);
  using(var live=(Form)Activator.CreateInstance(t)){
   P(live,"CaptureRect",region);P(live,"SourceRectPhysical",region);
   live.Show();live.Location=new Point(area.Left+320,area.Top+40);live.TopMost=true;Pump(700);
   Need((string)F(live,"_effectiveCaptureBackend")=="GPU/WGC","static trailing requires actual WGC");
   var menu=(ToolStripMenuItem)F(live,"_miRecordingGif");menu.Checked=true;
   var wait=Stopwatch.StartNew();while(!menu.Checked&&wait.ElapsedMilliseconds<4500)Pump(15);
   Need(menu.Checked,"static GIF start failed");
   Pump(150);
   var deadline=F(live,"_gifInputDeadline");Call(deadline,"Reset");
   // Controlled clock phase leaves a wide rejected interval. The injected
   // frame itself still comes through the actual WGC backend.
   Need((bool)Call(deadline,"TryTake",Stopwatch.GetTimestamp()+2*Stopwatch.Frequency,10),"phase setup");
   fixedColor=Color.Lime;source.Invalidate();source.Update();
   wait.Restart();bool pending=false;
   while(!pending&&wait.ElapsedMilliseconds<1800){
    Pump(10);
    lock(F(live,"_gifSync")){var frame=(Bitmap)F(live,"_gifTrailingFrame");
     if(frame!=null){var pixel=frame.GetPixel(20,25);pending=pixel.G>220&&pixel.R<40;}
    }
   }
   Need(pending,"actual WGC final changed frame did not enter rejected trailing slot");
   object backend=F(live,"_backend"),handler=F(live,"_backendFrameHandler");
   // Freeze delivery after the real changed event; this simulates the WGC
   // static source with no more callbacks and proves timer-owned publication.
   var frameEvent=backend.GetType().GetEvent("FrameArrived",B);
   frameEvent.RemoveEventHandler(backend,(Delegate)handler);
   wait.Restart();bool flushed=false;
   while(!flushed&&wait.ElapsedMilliseconds<4500){
    Pump(10);
    lock(F(live,"_gifSync")){var retained=(IList)F(live,"_gifFrames");
     if(retained.Count>1&&F(live,"_gifTrailingFrame")==null){
      var pixel=((Bitmap)retained[retained.Count-1]).GetPixel(20,25);
      flushed=pixel.G>220&&pixel.R<40;
     }
    }
   }
   Need(flushed,"GIF deadline did not publish final green without another callback");
   frameEvent.AddEventHandler(backend,(Delegate)handler);
   Pump(60);
   string output=Path.Combine(dir,"gif-wgc-static-trailing.gif");
   F(live,"_gifStopGate",1);F(live,"_suppressGifCheckedChanged",true);menu.Checked=false;F(live,"_suppressGifCheckedChanged",false);
   Call(live,"StopGifRecordAndSave",output);live.Close();
   wait.Restart();while((int)F(live,"_gifStopGate")!=0&&wait.ElapsedMilliseconds<25000)Pump(20);
   Need(File.Exists(output),"static GIF not produced");
   using(var im=new Bitmap(output)){
    int count=im.GetFrameCount(FrameDimension.Time);Need(count>=2,"static GIF missing changed frame");
    im.SelectActiveFrame(FrameDimension.Time,count-1);
    var final=im.GetPixel(20,25);Need(final.G>220&&final.R<40,"decoded static GIF stale");
    Console.WriteLine("PASS WGC preview15/GIF10: rejected real final event, timer flushed without further callbacks, decoded final green ({0} frames)",count);
   }
   Need(F(live,"_gifTrailingTimer")==null&&F(live,"_gifTrailingFrame")==null&&
    (long)F(live,"_gifQueuedBytes")==0&&(long)F(live,"_gifBufferedBytes")==0,"static GIF leaked resources");
  }
  animate=true;Pump(200);
 }
 [STAThread] static int Main(string[] args){
 try{
  Need(ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath.IndexOf("LiveGifActualProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
  Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
  string dir=Path.GetFullPath(args[1]);Directory.CreateDirectory(dir);
  var a=Assembly.LoadFrom(args[0]);var settings=a.GetType("Kiritori.Properties.Settings").GetProperty("Default",B).GetValue(null);
  var ot=a.GetType("Kiritori.Services.Logging.LoggerOptions",true);var o=Activator.CreateInstance(ot);ot.GetField("Enabled").SetValue(o,false);a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",B).Invoke(null,new[]{o});
  P(settings,"GifMaxFps",30);P(settings,"GifOptimize",true);P(settings,"GifMaxWidth",900);P(settings,"GifMaxDurationSec",0);P(settings,"LivePreviewShowTitlebar",false);
  var area=Screen.PrimaryScreen.WorkingArea;
  using(source=new Form{StartPosition=FormStartPosition.Manual,Location=new Point(area.Left+28,area.Top+40),ClientSize=new Size(160,120),FormBorderStyle=FormBorderStyle.None,BackColor=Color.White,TopMost=true,ShowInTaskbar=false}){
   source.Paint+=Paint;source.Show();Pump(350);
   foreach(int mode in new[]{1,2})foreach(int fps in new[]{5,10})One(a,settings,mode,fps,dir,area);
   StaticTrailing(a,settings,dir,area);
   source.Close();source=null;
  }
  Console.WriteLine("PASS actual GIF 30fps with preview5/10 and pause; deferred start, independent GDI+ decoder and cleanup");
  return 0;
 }catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());return 1;}
 }
}
