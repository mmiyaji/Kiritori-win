using System;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
internal static class DisplayOverlayEntryProbe
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetProp(IntPtr hwnd,string name);
    const BindingFlags All=BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static void Assert(bool b,string m){if(!b)throw new InvalidOperationException(m);}
    static object Call(object o,string n,params object[] a)=>o.GetType().GetMethod(n,All).Invoke(o,a);
    [STAThread] static int Main(string[] args)
    {
        try {
            Assert(args.Length==1,"assembly required");
            SetProcessDpiAwarenessContext(new IntPtr(-4));SetThreadDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            var asm=Assembly.LoadFrom(System.IO.Path.GetFullPath(args[0]));
            var optType=asm.GetType("Kiritori.Services.Logging.LoggerOptions",true);
            var opt=Activator.CreateInstance(optType);
            optType.GetField("Enabled").SetValue(opt,false);
            asm.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            var t=asm.GetType("Kiritori.ScreenWindow",true);
            using(var form=(Form)Activator.CreateInstance(t,new object[]{null,null}))
            {
                try
                {
                    Assert(!form.Visible && GetProp(form.Handle,"NonRudeHWND")==new IntPtr(1),
                        "Shell non-fullscreen property not set before Show");
                    foreach(var mode in new[]{"showScreenAll","showScreenOCR","showScreenLive","ShowScreenFixed"})
                    {
                        Call(form,mode,mode=="ShowScreenFixed"?new object[]{200,100}:new object[0]);
                        Assert(form.Visible && form.Opacity==1.0 && (bool)Call(form,"CaptureSurfaceCurrent"),mode+" did not show verified overlay");
                        Assert(GetProp(form.Handle,"NonRudeHWND")==new IntPtr(1),mode+" lost Shell non-fullscreen property");
                        var bounds=form.Bounds;
                        Console.WriteLine("PASS "+mode+" verified overlay "+bounds);
                        var message=Message.Create(form.Handle,0x007E,IntPtr.Zero,IntPtr.Zero);
                        t.GetMethod("WndProc",All).Invoke(form,new object[]{message});
                        var timer=Stopwatch.StartNew();
                        while(form.Visible && timer.ElapsedMilliseconds<2000){Application.DoEvents();Thread.Sleep(10);}
                        Assert(!form.Visible,mode+" did not close after display change");
                        Assert(t.GetField("baseBmp",All).GetValue(form)==null,"old snapshot not cleaned");
                        Console.WriteLine("PASS "+mode+" display event cancelled & released snapshot");
                    }
                    Call(form,"showScreenAll");
                    Assert(form.Visible && (bool)Call(form,"CaptureSurfaceCurrent"),"reopen failed after changes");
                    Assert(GetProp(form.Handle,"NonRudeHWND")==new IntPtr(1),"reopened overlay lost non-fullscreen property");
                    Console.WriteLine("PASS reopened after display changes and non-fullscreen marking");
                }
                finally {Call(form,"CloseScreen");}
            }
            Console.WriteLine("PASS real capture overlay entry points in test desktop; no screenshot saved");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
