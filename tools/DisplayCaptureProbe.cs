using System;
using System.Collections;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class DisplayCaptureProbe
{
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("gdi32.dll", CharSet=CharSet.Unicode)] private static extern IntPtr CreateDC(string driver,string device,string output,IntPtr mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static object Field(object o, string name) => o.GetType().GetField(name, All).GetValue(o);
    private static void Set(object o, string name, object value) => o.GetType().GetField(name, All).SetValue(o, value);
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static Bitmap DesktopReference(Rectangle bounds)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height);
        try { using (var g = Graphics.FromImage(bitmap)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size); return bitmap; }
        catch { bitmap.Dispose(); throw; }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Assert(args.Length == 1, "Path to exact built Release assembly required.");
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            var assembly = Assembly.LoadFrom(System.IO.Path.GetFullPath(args[0]));
            var topologyType = assembly.GetType("Kiritori.Views.Capture.DisplayCaptureTopology", true);
            var read = topologyType.GetMethod("Read", All);
            var topology = read.Invoke(null, null);
            Rectangle bounds = (Rectangle)Field(topology, "Bounds");
            var monitors = ((IEnumerable)Field(topology, "Monitors")).Cast<object>().ToArray();
            // Do not display or save any desktop image. In-memory comparison to
            // a reference frame before/after the exact production capture.
            using (var first = DesktopReference(bounds))
            using (var capture = (Bitmap)topologyType.GetMethod("Capture", All).Invoke(topology, null))
            using (var fallback = new Bitmap(bounds.Width,bounds.Height,System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                using (var graphics=Graphics.FromImage(fallback))
                {
                    foreach (var monitor in monitors)
                    {
                        var rect=(Rectangle)Field(monitor,"Bounds");
                        var dc=CreateDC("DISPLAY",(string)Field(monitor,"Device"),null,IntPtr.Zero);
                        Assert(dc!=IntPtr.Zero,"fallback device unavailable");
                        try {
                            topologyType.GetMethod("CopyThroughDeviceDib",All).Invoke(null,new object[]{graphics,dc,rect.Size,new Point(rect.Left-bounds.Left,rect.Top-bounds.Top)});
                        }
                        finally {DeleteDC(dc);}
                    }
                }
                using (var last=DesktopReference(bounds))
                {
                Assert(capture.Size == bounds.Size, "wrong virtual desktop size");
                foreach (var monitor in monitors)
                {
                    Rectangle rect = (Rectangle)Field(monitor,"Bounds");
                    int equal = 0, fallbackEqual = 0, stable = 0;
                    for (int iy=1;iy<=8;iy++) for (int ix=1;ix<=8;ix++)
                    {
                        int x=rect.Left-bounds.Left+rect.Width*ix/9;
                        int y=rect.Top-bounds.Top+rect.Height*iy/9;
                        int before=first.GetPixel(x,y).ToArgb() & 0xffffff;
                        int after=last.GetPixel(x,y).ToArgb() & 0xffffff;
                        if(before!=after) continue;
                        stable++;
                        if((capture.GetPixel(x,y).ToArgb()&0xffffff)==before) equal++;
                        if((fallback.GetPixel(x,y).ToArgb()&0xffffff)==before) fallbackEqual++;
                    }
                    Console.WriteLine("Monitor "+Field(monitor,"Device")+" geometry="+rect+" stable pixel matches "+equal+"/"+stable+"; DIB "+fallbackEqual+"/"+stable);
                    Assert(stable>=8 && equal>=Math.Ceiling(stable*0.9) && fallbackEqual>=Math.Ceiling(stable*0.9),"monitor capture disagrees with stable reference pixels");
                }
                Assert((bool)topologyType.GetMethod("SameAs",All).Invoke(topology,new[]{read.Invoke(null,null)}), "topology changed during proof");
                var screenType=assembly.GetType("Kiritori.ScreenWindow",true);
                var current=screenType.GetMethod("CaptureSurfaceCurrent",All);
                using (var form=(Form)Activator.CreateInstance(screenType,new object[]{null,null}))
                {
                    var handle=form.Handle;
                    var box=(PictureBox)Field(form,"pictureBox1");
                    form.StartPosition=FormStartPosition.Manual;
                    form.SetBounds(bounds.X,bounds.Y,bounds.Width,bounds.Height);
                    box.SetBounds(0,0,bounds.Width,bounds.Height);
                    Set(form,"captureTopology",topology);
                    Set(form,"captureEpoch",Field(form,"displayChangeEpoch"));
                    Set(form,"baseBmp",(Bitmap)capture.Clone());
                    try
                    {
                        Assert(!form.Visible,"probe must not show the capture overlay");
                        Assert((bool)current.Invoke(form,null),"hidden overlay has wrong client geometry");
                        // Same virtual area but stale capture token after display notification.
                        var message=Message.Create(handle,0x007E,IntPtr.Zero,IntPtr.Zero);
                        screenType.GetMethod("WndProc",All).Invoke(form,new object[]{message});
                        Assert(!(bool)current.Invoke(form,null),"stale snapshot survived WM_DISPLAYCHANGE");
                        Set(form,"captureTopology",read.Invoke(null,null));
                        Set(form,"captureEpoch",Field(form,"displayChangeEpoch"));
                        Assert((bool)current.Invoke(form,null),"fresh snapshot was not accepted after display change");
                        box.Location=new Point(10,0);
                        Assert(!(bool)current.Invoke(form,null),"shifted overlay accepted");
                        Console.WriteLine("PASS actual hidden overlay geometry, stale WM_DISPLAYCHANGE rejection, refresh and shifted picture guard");
                    }
                    finally { ((Bitmap)Field(form,"baseBmp")).Dispose(); Set(form,"baseBmp",null); }
                }
            }
            }
            Console.WriteLine("PASS physical multi-monitor capture; no desktop images saved");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex); return 1;}
    }
}
