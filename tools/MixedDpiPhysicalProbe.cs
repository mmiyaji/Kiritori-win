using System;
using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
internal static class MixedDpiPhysicalProbe
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static void Assert(bool b,string m){if(!b)throw new InvalidOperationException(m);}
    static object Call(object o,string n,params object[] a)=>o.GetType().GetMethod(n,All).Invoke(o,a);
    static object Field(object o,string n)=>o.GetType().GetField(n,All).GetValue(o);
    [STAThread] static int Main(string[] args)
    {
        try
        {
            Assert(args.Length>=1,"assembly required");
            bool visibleSnap=Array.IndexOf(args,"--visible-snap")>=0;
            SetProcessDpiAwarenessContext(new IntPtr(-4));SetThreadDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            var asm=Assembly.LoadFrom(System.IO.Path.GetFullPath(args[0]));
            var optType=asm.GetType("Kiritori.Services.Logging.LoggerOptions",true);var opt=Activator.CreateInstance(optType);optType.GetField("Enabled").SetValue(opt,false);asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            var topologyType=asm.GetType("Kiritori.Views.Capture.DisplayCaptureTopology",true);
            var topology=topologyType.GetMethod("Read",All).Invoke(null,null);
            var liveType=asm.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
            var dpis=new System.Collections.Generic.HashSet<uint>();
            foreach (var monitor in (IEnumerable)Field(topology,"Monitors"))
            {
                var bounds=(Rectangle)Field(monitor,"Bounds");
                var source=new Rectangle(bounds.Left+50,bounds.Top+100,300,200);
                if(!bounds.Contains(source))continue;
                using(var form=(Form)Activator.CreateInstance(liveType))
                {
                    form.StartPosition=FormStartPosition.Manual;
                    form.Location=source.Location;
                    liveType.GetProperty("CaptureRect").SetValue(form,new Rectangle(100,100,150,100));
                    liveType.GetProperty("SourceRectPhysical").SetValue(form,source);
                    var handle=form.Handle; uint dpi=GetDpiForWindow(handle);dpis.Add(dpi);
                    var size=(Size)Call(form,"GetDesiredClientPhysical");
                    Assert(size==source.Size,"source dimensions divided by DPI");
                    Call(form,"AlignClientTopLeftPhysical","DpiProof",false);
                    Call(form,"ResizeToKeepClient",size);
                    Call(form,"SnapClientSizePhysical",size,"DpiProof");
                    Call(form,"AlignClientTopLeftPhysical","DpiProof",false);
                    Assert(form.ClientSize==source.Size,"wrong physical window dimensions");
                    Assert(form.PointToScreen(Point.Empty)==source.Location,"wrong desktop origin");
                    Assert(!form.Visible,"probe unexpectedly visible");
                    liveType.GetField("_zoom",All).SetValue(form,1.5f);
                    Assert((Size)Call(form,"GetDesiredClientPhysical")==new Size(450,300),"zoom not relative to pixels");
                    Console.WriteLine("PASS "+Field(monitor,"Device")+" scale "+Field(monitor,"ScalePercent")+"% hwnd DPI="+dpi+" physical source="+source+" client="+form.ClientSize);
                    if(visibleSnap)
                    {
                        liveType.GetField("_zoom",All).SetValue(form,1f);
                        form.Show();
                        Application.DoEvents();
                        Assert(form.Visible && form.ClientSize==source.Size && form.PointToScreen(Point.Empty)==source.Location,"shown live preview physical size/origin mismatch");
                        form.Location = new Point(form.Left + 30, form.Top + 15);
                        Call(form,"RealignToKiritori");
                        Application.DoEvents();
                        Assert(form.ClientSize==source.Size && form.PointToScreen(Point.Empty)==source.Location,"reset position lost physical origin or size");
                        form.Close();
                        Console.WriteLine("PASS "+Field(monitor,"Device")+" actual shown live preview size, origin and reset");
                    }
                }
                if(visibleSnap)
                {
                    var snapType=asm.GetType("Kiritori.SnapWindow",true);
                    var settings=asm.GetType("Kiritori.Properties.Settings",true).GetProperty("Default",All).GetValue(null);
                    var preset=settings.GetType().GetProperty("CapturePostActionPreset",All);
                    var previous=preset.GetValue(settings);
                    preset.SetValue(settings,"None");
                    try
                    {
                        using(var form=(Form)Activator.CreateInstance(snapType,new object[]{null}))
                        using(var bitmap=new Bitmap(330,230))
                        {
                            snapType.GetProperty("SuppressHistory",All).SetValue(form,true);
                            using(var g=Graphics.FromImage(bitmap))g.Clear(Color.Magenta);
                            var loadType=snapType.GetMethod("CaptureFromBitmap",All).GetParameters()[3].ParameterType;
                            var load=Enum.Parse(loadType,"Capture");
                            Call(form,"CaptureFromBitmap",bitmap,new Rectangle(10,10,300,200),source.Location,load);
                            Application.DoEvents();
                            Assert(form.Visible && form.ClientSize==source.Size && form.PointToScreen(Point.Empty)==source.Location,"snapshot physical size/origin mismatch");
                            var pixels=(Bitmap)snapType.GetField("main_image",All).GetValue(form);
                            Assert(pixels.Size==source.Size && pixels.GetPixel(150,100).ToArgb()==Color.Magenta.ToArgb(),"wrong snapshot crop");
                            form.Close();
                            Console.WriteLine("PASS "+Field(monitor,"Device")+" visible snapshot exact physical size and position");
                        }
                    }
                    finally {preset.SetValue(settings,previous);}
                }
            }
            Assert(dpis.Count>0,"no valid monitors");
            if(Array.IndexOf(args,"--require-mixed")>=0)Assert(dpis.Count>1,"Mixed DPI not actually present.");
            Console.WriteLine("PASS physical size/position/zoom; actual distinct DPI count="+dpis.Count);
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
