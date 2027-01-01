using System; using System.Diagnostics; using System.Drawing; using System.Drawing.Imaging; using System.IO; using System.Threading; using System.Reflection; using System.Threading.Tasks; using System.Linq.Expressions;
class Probe {
 static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
 static long Target(long ticks,int fps,long freq)=>FfmpegPipeRecorder.TargetFrameCount(ticks,fps,freq);
 static BindingFlags Any=BindingFlags.NonPublic|BindingFlags.Instance;
 static T Read<T>(object o,string f){var actual=((FfmpegPipeRecorder)o).Actual; return (T)actual.GetType().GetField(f,Any).GetValue(actual);}
 static Bitmap Frame(int w,int h,Color c){var b=new Bitmap(w,h,PixelFormat.Format32bppArgb);using(var g=Graphics.FromImage(b))g.Clear(c);return b;}
 static void Main(string[] a){
 if(a[0]=="--blocked-child"){Thread.Sleep(30000);return;}
 if(a[0]=="--slow-child"){using(var input=Console.OpenStandardInput()){var bytes=new byte[640*480*4];while(true){int pos=0;while(pos<bytes.Length){int n=input.Read(bytes,pos,bytes.Length-pos);if(n==0)return;pos+=n;}Thread.Sleep(350);}}}
 string encoder=a[0], dir=a[1];Directory.CreateDirectory(dir); FfmpegPipeRecorder.Initialize(a[2], dir);
 foreach(int fps in new[]{1,10,24,30,60,240}){
 long freq=10000000; Need(Target(0,fps,freq)==1,"seed");
 Need(Target(freq,fps,freq)==fps,"one second");
 Need(Target(freq+1,fps,freq)==fps+1,"next slot");
 Need(Target(freq*100000,fps,freq)==fps*100000L,"long duration");
 }
 Console.WriteLine("PASS exact deterministic CFR target counts");
 foreach(int fps in new[]{10,30,60}) {
 string p=Path.Combine(dir,"cfr"+fps+".mp4");
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions { Width=321,Height=241,Fps=fps,OutputPath=p,FfmpegPath=encoder }))
 using(var red=Frame(321,241,Color.Red))
 using(var blue=Frame(321,241,Color.Blue))
 {
 r.Start();
 Thread.Sleep(380); // pre-seed startup must not count
 r.UpdateLatestFrame(red);
 Thread.Sleep(270); // source stalls while video holds first sample
 var sw=Stopwatch.StartNew();
 while(sw.ElapsedMilliseconds<420){r.UpdateLatestFrame(blue);Thread.Sleep(8);}
 Thread.Sleep(337);
 var stop=r.StopAsync(10000); stop.GetAwaiter().GetResult();
 long target=Read<long>(r,"_stopTarget");int written=Read<int>(r,"_writtenFrames");
 Need(target==written,"target/written count");Need(File.Exists(p),"output");Need(written>fps*0.9&&written<fps*1.25,"actual duration "+written);
 Console.WriteLine("PASS "+fps+" fps count "+written+" target "+target+" duration "+((double)written/fps).ToString("F3")+" path "+p);
 }
 }
 // Seedless stop publishes nothing.
 string no=Path.Combine(dir,"empty.mp4");
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions { Width=320,Height=240,Fps=30,OutputPath=no,FfmpegPath=encoder })){
 r.Start();Thread.Sleep(150); bool failed=false;try{r.StopAsync(4000).GetAwaiter().GetResult();}catch{failed=true;} Need(failed&&!File.Exists(no),"no seed");
 }
 // A child explicitly not reading stdin must fault and be killed while recording, not wait for stop.
 string blocked=Path.Combine(dir,"blocked.mp4");string exe=Assembly.GetEntryAssembly().Location;
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions { Width=640,Height=480,Fps=30,OutputPath=blocked,FfmpegPath=exe }))
 using(var img=Frame(640,480,Color.Red)){
 int faults=0;r.Faulted+=_=>Interlocked.Increment(ref faults);
 r.Start(arguments:"--blocked-child");r.UpdateLatestFrame(img);
 var sw=Stopwatch.StartNew(); while(Volatile.Read(ref faults)==0&&sw.ElapsedMilliseconds<4500)Thread.Sleep(50);
 Need(faults==1,"blocked writer fault event count "+faults);bool failed=false;try{r.StopAsync(3000).GetAwaiter().GetResult();}catch{failed=true;}Need(failed&&!File.Exists(blocked),"blocked output");
 Console.WriteLine("PASS blocked writer watchdog fault in "+sw.ElapsedMilliseconds+"ms");
 }
 // Immediate stop must retain exactly one accepted seed, not drop the frame.
 string immediate=Path.Combine(dir,"immediate.mp4");
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions {Width=320,Height=240,Fps=10,OutputPath=immediate,FfmpegPath=encoder}))
 using(var img=Frame(320,240,Color.Red)){
 r.Start();r.UpdateLatestFrame(img);r.StopAsync(5000).GetAwaiter().GetResult();
 Need(File.Exists(immediate)&&Read<int>(r,"_writtenFrames")==1&&Read<long>(r,"_stopTarget")==1,"immediate stop");
 Console.WriteLine("PASS immediate stop drained one seed");
 }
 // Slowly consuming child: writes individually progress but overall sustained lag must fault.
 string slow=Path.Combine(dir,"slow.mp4");
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions {Width=640,Height=480,Fps=30,OutputPath=slow,FfmpegPath=exe}))
 using(var img=Frame(640,480,Color.Red)){
 int faults=0; r.Faulted+=_=>Interlocked.Increment(ref faults);
 r.Start(arguments:"--slow-child");r.UpdateLatestFrame(img);
 var sw=Stopwatch.StartNew();while(Volatile.Read(ref faults)==0&&sw.ElapsedMilliseconds<6000)Thread.Sleep(30);
 Need(faults==1,"sustained lag did not fault");
 var error=Read<Exception>(r,"_writerFailure");Need(error!=null&&error.Message.Contains("keep up"),"lag fault reason "+error);
 bool fail=false;try{r.StopAsync(3000).GetAwaiter().GetResult();}catch{fail=true;}Need(fail&&!File.Exists(slow),"lag no output");
 Console.WriteLine("PASS sustained slow pipe faults at "+sw.ElapsedMilliseconds+"ms");
 }
 // Stop while the child is blocked must release the existing 2s bounded worker join.
 string stopblocked=Path.Combine(dir,"stopblocked.mp4");
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions {Width=640,Height=480,Fps=30,OutputPath=stopblocked,FfmpegPath=exe}))
 using(var img=Frame(640,480,Color.Red)){
 r.Start(arguments:"--blocked-child");r.UpdateLatestFrame(img);Thread.Sleep(180);
 var sw=Stopwatch.StartNew();bool fail=false;try{r.StopAsync(3000).GetAwaiter().GetResult();}catch{fail=true;}
 Need(fail&&!File.Exists(stopblocked)&&sw.ElapsedMilliseconds<7000,"bounded blocked stop "+sw.ElapsedMilliseconds);
 Console.WriteLine("PASS stop during blocked pipe "+sw.ElapsedMilliseconds+"ms");
 }
 // Atomic existing destination is preserved.
 string existing=Path.Combine(dir,"existing.mp4");File.WriteAllText(existing,"KEEP");
 using(var r=new FfmpegPipeRecorder(new FfmpegPipeOptions {Width=320,Height=240,Fps=10,OutputPath=existing,FfmpegPath=encoder}))
 using(var img=Frame(320,240,Color.Red)){
 r.Start();r.UpdateLatestFrame(img);Thread.Sleep(210);bool fail=false;try{r.StopAsync(4000).GetAwaiter().GetResult();}catch{fail=true;}Need(fail&&File.ReadAllText(existing)=="KEEP","atomic destination");
 }
 Need(Directory.GetFiles(dir,".kiritori-recording-*").Length==0,"staging leak");
 Console.WriteLine("PASS seedless/blocked/atomic no partial publish");
 }
}

class FfmpegPipeOptions { public string OutputPath; public string FfmpegPath; public int Width,Height,Fps; }
class FfmpegPipeRecorder : IDisposable
{
 static Assembly asm;
 static Type recorder, options;
 const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
 public readonly object Actual;
 public static void Initialize(string app,string dir){
  Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
  asm=Assembly.LoadFrom(app);
  recorder=asm.GetType("Kiritori.Services.Recording.FfmpegPipeRecorder",true);
  options=asm.GetType("Kiritori.Services.Recording.FfmpegPipeOptions",true);
  var loggerType=asm.GetType("Kiritori.Services.Logging.LoggerOptions",true);
  var logger=Activator.CreateInstance(loggerType);
  loggerType.GetField("FilePath").SetValue(logger,Path.Combine(dir,"cfr.log"));
  loggerType.GetField("WriteToDebug").SetValue(logger,false);
  asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure").Invoke(null,new[]{logger});
 }
 public FfmpegPipeRecorder(FfmpegPipeOptions o){
   var opts=Activator.CreateInstance(options,true);
   foreach(var field in typeof(FfmpegPipeOptions).GetFields())options.GetField(field.Name,Any).SetValue(opts,field.GetValue(o));
   Actual=Activator.CreateInstance(recorder,Any,null,new[]{opts},null);
 }
 static object Invoke(MethodInfo m,object target,params object[] args){try{return m.Invoke(target,args);}catch(TargetInvocationException ex){throw ex.InnerException;}}
 public static long TargetFrameCount(long elapsed,int fps,long freq)=>(long)Invoke(recorder.GetMethod("TargetFrameCount",Any),null,elapsed,fps,freq);
 public void Start(string ffmpegPath=null,string arguments=null)=>Invoke(recorder.GetMethod("Start",Any),Actual,ffmpegPath,arguments);
 public void UpdateLatestFrame(Bitmap b)=>Invoke(recorder.GetMethod("UpdateLatestFrame",Any),Actual,b);
 public Task StopAsync(int ms)=>(Task)Invoke(recorder.GetMethod("StopAsync",Any),Actual,ms);
 public void Dispose()=>((IDisposable)Actual).Dispose();
 public event Action<object> Faulted {
 add {var e=recorder.GetEvent("Faulted",Any); var arg=Expression.Parameter(recorder,"r");var delegateBody=Expression.Invoke(Expression.Constant(value),Expression.Convert(arg,typeof(object)));var handler=Expression.Lambda(e.EventHandlerType,delegateBody,arg).Compile();e.AddEventHandler(Actual,handler);}
 remove {throw new NotSupportedException();}
 }
}