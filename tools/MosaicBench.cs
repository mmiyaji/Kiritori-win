using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;
using System.Collections;

internal static class MosaicBench
{
    [STAThread]
    static int Main(string[] args)
    {
        try {
            var asm = Assembly.LoadFrom(args[0]);
            var t = asm.GetType("Kiritori.SnapWindow",true);
            var method = t.GetMethod("BuildMosaicPixels",BindingFlags.Static|BindingFlags.NonPublic);
            AppDomain.MonitoringIsEnabled = true;
            using(var source = new Bitmap(3840,2160,PixelFormat.Format32bppArgb))
            using(var g = Graphics.FromImage(source))
            {
                using(var brush = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0,0,3840,2160), Color.Red,Color.Blue,45))
                    g.FillRectangle(brush,0,0,3840,2160);
                using(var warm=(Bitmap)method.Invoke(null,new object[]{source,new Rectangle(0,0,64,64),16})) {}
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                int gen2 = GC.CollectionCount(2);
                var sw = Stopwatch.StartNew();
                long maxBytes = 0;
                var times = new double[24];
                for(int i=0;i<times.Length;i++)
                {
                    var per = Stopwatch.StartNew();
                    using(var pixels=(Bitmap)method.Invoke(null,new object[]{source,new Rectangle(13+i,7,3800-i*2,2100-i),16}))
                        maxBytes = Math.Max(maxBytes,(long)pixels.Width*pixels.Height*4);
                    times[i]=per.Elapsed.TotalMilliseconds;
                }
                sw.Stop();
                Array.Sort(times);
                Console.WriteLine("24 changing 4K regions: total_ms={0:F1} median_ms={1:F1} p95_ms={2:F1} max_ms={3:F1} alloc_bytes={4} cache_pixels_bytes={5} gen2={6}",
                    sw.Elapsed.TotalMilliseconds,times[12],times[22],times[23],AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize-before,maxBytes,GC.CollectionCount(2)-gen2);
            }
            // Actual annotation render path, without showing any UI or
            // displaying user data. The same source/shape workload is used
            // against the before/after assembly.
            Application.EnableVisualStyles();
            var instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            using(var win=(Form)Activator.CreateInstance(t,new object[]{null}))
            using(var source=new Bitmap(3840,2160,PixelFormat.Format32bppArgb))
            using(var preview=new Bitmap(1920,1080,PixelFormat.Format32bppArgb))
            using(var g=Graphics.FromImage(preview))
            {
                using(var sg=Graphics.FromImage(source))sg.Clear(Color.DarkOrange);
                t.GetField("main_image",instance).SetValue(win,source);
                var kind=Enum.Parse(t.GetNestedType("AnnotationShapeKind",BindingFlags.NonPublic),"Mosaic");
                var shape=t.GetMethod("CreateSpecialAnnotationShape",instance).Invoke(win,new object[]{kind,new Point(13,7)});
                shape.GetType().GetField("MosaicBlockSize",instance).SetValue(shape,16);
                var end=shape.GetType().GetField("End",instance);
                var start=shape.GetType().GetField("Start",instance);
                var shapes=(IList)t.GetField("_annotations",instance).GetValue(win);
                shapes.Add(shape);
                var render=t.GetMethod("RenderAnnotationsToClient",instance);
                var arguments=new object[]{g,new Rectangle(0,0,1920,1080),source.Size,false};
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                long before=AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                int gen2=GC.CollectionCount(2);
                var sw=Stopwatch.StartNew();
                var times=new double[24];
                for(int i=0;i<times.Length;i++){
                    start.SetValue(shape,new Point(13+i,7));end.SetValue(shape,new Point(3813-i,2107-i));
                    var per=Stopwatch.StartNew();
                    render.Invoke(win,arguments);
                    times[i]=per.Elapsed.TotalMilliseconds;
                }
                sw.Stop();Array.Sort(times);
                var cache=(IList)t.GetField("_mosaicCache",instance).GetValue(win);
                long cacheBytes=0;
                foreach(var entry in cache){var pixels=(Bitmap)entry.GetType().GetField("Pixels",instance).GetValue(entry);cacheBytes+=(long)pixels.Width*pixels.Height*4;}
                Console.WriteLine("24 full annotation renders 4K source/1080p viewport: total_ms={0:F1} median_ms={1:F1} p95_ms={2:F1} max_ms={3:F1} alloc_bytes={4} resident_cache_bytes={5} gen2={6}",sw.Elapsed.TotalMilliseconds,times[12],times[22],times[23],AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize-before,cacheBytes,GC.CollectionCount(2)-gen2);
                t.GetField("main_image",instance).SetValue(win,null);
            }
            return 0;
        } catch(Exception e) {Console.Error.WriteLine(e);return 1;}
    }
}
