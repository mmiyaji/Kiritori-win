using System;
using System.Configuration;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class SnapResizeProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,uint dx,uint dy,uint data,UIntPtr extraInfo);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    static object Field(object o,string n) => o.GetType().GetField(n,All).GetValue(o);
    static object Call(object o,string n,params object[] args) => o.GetType().GetMethod(n,All).Invoke(o,args);
    static object StaticCall(Type t,string n,params object[] args) => t.GetMethod(n,All).Invoke(null,args);
    static void Require(bool ok,string message){ if(!ok) throw new InvalidOperationException(message); }
    static void Pump(int ms){ var t=DateTime.UtcNow.AddMilliseconds(ms); while(DateTime.UtcNow<t){Application.DoEvents();Thread.Sleep(1);} }
    static Point Center(Rectangle r)=>new Point(r.Left+r.Width/2,r.Top+r.Height/2);
    static Rectangle Rect(object layout,string name)=>(Rectangle)Field(layout,name);
    static string Hit(object layout, Point p)=>Call(layout,"HitTest",p).ToString();
    static object Layout(Form snap)=>Call(snap,"GetHoverActionLayout");
    static void Move(Point p){Require(SetCursorPos(p.X,p.Y),"SetCursorPos failed");Pump(120);}
    static void Move(PictureBox pic,Point relative)=>Move(pic.PointToScreen(relative));
    static void Down(){mouse_event(0x0002,0,0,0,UIntPtr.Zero);Pump(75);}
    static void Up(){mouse_event(0x0004,0,0,0,UIntPtr.Zero);Pump(130);}
    static void Click(PictureBox pic,Point p){Move(pic,p);Down();Up();}
    static void Save(Form snap,string output)
    {
        Require(GetForegroundWindow()==snap.Handle,"Synthetic snap not foreground");
        var r=snap.RectangleToScreen(snap.ClientRectangle);
        Require(Screen.FromRectangle(r).Bounds.Contains(r),"Synthetic snap offscreen");
        using(var shot=new Bitmap(r.Width,r.Height))
        using(var g=Graphics.FromImage(shot)){g.CopyFromScreen(r.Location,Point.Empty,r.Size);shot.Save(output);}
    }
    static Bitmap Fixture(bool dark)
    {
        var b=new Bitmap(600,360);
        using(var g=Graphics.FromImage(b))
        {
            g.Clear(dark?Color.FromArgb(34,36,39):Color.FromArgb(249,250,252));
            using(var header=new SolidBrush(dark?Color.FromArgb(43,47,54):Color.FromArgb(230,237,246)))g.FillRectangle(header,0,0,600,64);
            using(var text=new SolidBrush(dark?Color.FromArgb(233,237,242):Color.FromArgb(30,42,60)))
            using(var title=new Font("Segoe UI",16,FontStyle.Bold))
            using(var body=new Font("Segoe UI",11))
            {
                g.DrawString("Demo - review request",title,text,26,18);
                g.DrawString("Attachment preview",title,text,26,91);
                g.DrawString("Check the selected file and confirm the details.",body,text,26,129);
                using(var bg=new SolidBrush(dark?Color.FromArgb(58,62,71):Color.FromArgb(235,240,247)))g.FillRectangle(bg,27,178,545,58);
                g.DrawString("report-example.csv",body,text,42,196);
                using(var blue=new SolidBrush(Color.FromArgb(56,116,179)))g.FillRectangle(blue,439,270,132,40);
                g.DrawString("Open",body,Brushes.White,483,280);
            }
        }
        return b;
    }
    static void CheckViewport(Form snap,PictureBox p)
    {
        Require(p.ClientSize==snap.ClientSize&&snap.ClientSize.Width>=1&&snap.ClientSize.Height>=1,"Zero or mismatched PictureBox/client");
        var geo=snap.GetType().GetNestedType("AnnotationDisplayGeometry",BindingFlags.NonPublic);
        var arg=new object[]{p,(Bitmap)Field(snap,"_originalImage"),Rectangle.Empty};
        bool visible=(bool)geo.GetMethod("TryGetDisplayImageRect",All).Invoke(null,arg);
        Require(visible&&(Rectangle)arg[2]==p.ClientRectangle,"Image or annotation viewport does not fill integer client: "+arg[2]);
    }
    static bool Shortcut(Form snap,string name)
    {
        var a=snap.GetType().Assembly;
        var type=a.GetType("Kiritori.Helpers.WindowShortcutMap",true);
        var action=a.GetType("Kiritori.Helpers.WindowShortcutAction",true);
        var map=type.GetProperty("Current",All).GetValue(null);
        var key=(Keys)type.GetMethod("GetKey",All).Invoke(map,new[]{Enum.Parse(action,name)});
        return (bool)Call(snap,"TryHandleEditorCommand",key,false);
    }
    static void AssertExport(Form snap,Size size)
    {
        using(var bmp=(Bitmap)Call(snap,"GetCurrentBitmapClone"))
        {
            Require(bmp!=null&&bmp.Size==size,"Display resize changed exported source dimensions");
        }
    }
    static string State(Form snap,PictureBox p) =>
        "client="+snap.ClientSize+" picture="+p.ClientSize+" image="+(p.Image==null?"null":p.Image.Size.ToString())+" mode="+p.SizeMode+" scale="+Field(snap,"_scale");
    [STAThread] static int Main(string[] args)
    {
        bool down=false;
        try {
            Require(args.Length==2,"binary and output required");
            var config=ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            Require(config.IndexOf("SnapResizeProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            var a=Assembly.LoadFrom(args[0]);var optType=a.GetType("Kiritori.Services.Logging.LoggerOptions",true);
            var opt=Activator.CreateInstance(optType);optType.GetField("Enabled").SetValue(opt,false);
            a.GetType("Kiritori.Services.Logging.Log",true).GetMethod("Configure",All).Invoke(null,new[]{opt});
            var t=a.GetType("Kiritori.SnapWindow",true);
            var sr=a.GetType("Kiritori.Helpers.SR",true);
            sr.GetMethod("SetCulture",All).Invoke(null,new object[]{"en"});
            var ar=Screen.PrimaryScreen.WorkingArea;
            using(var snap=(Form)Activator.CreateInstance(t,new object[]{null}))
            {
                t.GetProperty("SuppressHistory",All).SetValue(snap,true);
                snap.StartPosition=FormStartPosition.Manual;snap.Location=new Point(ar.Left+70,ar.Top+70);
                Call(snap,"SetImageAndResetZoom",Fixture(false),null);snap.Show();snap.Activate();Pump(200);
                var p=(PictureBox)Field(snap,"pictureBox1");
                Move(p,new Point(p.Width-2,p.Height-2)); var start=Cursor.Position;
                Down();down=true;Require((bool)Field(snap,"_isResizing"),"No actual mouse resize");
                SetCursorPos(start.X+90,start.Y+40);Pump(60);
                Console.WriteLine("drag first "+State(snap,p));Save(snap,Path.Combine(args[1],"01-drag-first.png"));
                var heldSize=snap.ClientSize; Require(Shortcut(snap,"ZoomIn")&&Shortcut(snap,"Annotation"),"Resize commands not consumed"); Pump(250); Require(snap.ClientSize==heldSize&&!(bool)Field(snap,"_annotationMode"),"Keyboard changed active resize");
                Console.WriteLine("drag held after debounce "+State(snap,p));Save(snap,Path.Combine(args[1],"02-drag-paused.png"));
                Require(p.SizeMode==PictureBoxSizeMode.StretchImage&&ReferenceEquals(p.Image,Field(snap,"_originalImage")),"Preview committed or allocated while mouse held");
                var prev=p.Image;
                SetCursorPos(start.X+170,start.Y+100);Pump(45);
                Console.WriteLine("drag resumed "+State(snap,p));Save(snap,Path.Combine(args[1],"03-drag-resumed.png"));
                Require(ReferenceEquals(prev,p.Image)&&p.Image.Size!=p.ClientSize&&p.SizeMode==PictureBoxSizeMode.StretchImage,"Preview bitmap/mode changed during resumed mouse drag"); CheckViewport(snap,p);
                Up();down=false;Pump(150);
                Console.WriteLine("released "+State(snap,p));Save(snap,Path.Combine(args[1],"04-drag-released.png"));
                Require(p.Image.Size==p.ClientSize&&p.SizeMode==PictureBoxSizeMode.Normal&&!(bool)Field(snap,"_isResizing")&&!(bool)Field(snap,"_isResizeInteractive"),"release did not settle"); CheckViewport(snap,p);
                AssertExport(snap,new Size(600,360));
                // Opposite-edge anchor must remain steady on a real top/left drag.
                var oldBounds=snap.Bounds;
                Move(p,new Point(2,2));var topLeft=Cursor.Position;
                Down();down=true; SetCursorPos(topLeft.X+45,topLeft.Y+25);Pump(80);
                Require(snap.Right==oldBounds.Right&&snap.Bottom==oldBounds.Bottom,"Opposite edge drifted");
                // Simulate OS capture loss during a real held drag.
                p.Capture=false;Pump(100);
                var committed=p.Image;
                Up();down=false;Pump(150);
                Require(!(bool)Field(snap,"_isResizing")&&!(bool)Field(snap,"_isResizeInteractive")&&ReferenceEquals(committed,p.Image),"Capture loss did not commit exactly once");
                CheckViewport(snap,p);
                Call(snap,"zoomOff");Pump(80);
                Require(snap.ClientSize==new Size(600,360),"100% reset after free resize");
                t.GetField("_smoothZoomEnabled",All).SetValue(snap,false);
                Call(snap,"ZoomToPercent",10);Pump(150);
                Console.WriteLine("Shortcut to 10% "+State(snap,p));Save(snap,Path.Combine(args[1],"05-key-zoom10.png"));
                Require(snap.ClientSize==new Size(60,36),"10% standard viewport mismatch"); CheckViewport(snap,p);
                snap.Close();Pump(70);
            }
            using(var snap=(Form)Activator.CreateInstance(t,new object[]{null}))
            using(var src=new Bitmap(64,32))
            {
                using(var g=Graphics.FromImage(src))g.Clear(Color.OrangeRed);
                t.GetProperty("SuppressHistory",All).SetValue(snap,true);
                var load=a.GetType("Kiritori.Helpers.LoadMethod",true);
                Call(snap,"CaptureFromBitmap",src,new Rectangle(2,3,7,5),new Point(ar.Left+100,ar.Top+100),Enum.Parse(load,"Capture"));
                snap.Activate();Pump(150);
                var p=(PictureBox)Field(snap,"pictureBox1");
                Console.WriteLine("tiny 7x5 capture "+State(snap,p));Save(snap,Path.Combine(args[1],"06-tiny-capture.png"));
                Require(snap.ClientSize==new Size(7,5)&&p.Image.Size==new Size(7,5)&&snap.PointToScreen(Point.Empty)==new Point(ar.Left+100,ar.Top+100),"Tiny capture physical client or position mismatch"); CheckViewport(snap,p);
                snap.Close();
            }
            foreach(var size in new[]{new Size(1,200),new Size(200,1),new Size(7,5),new Size(1,1),new Size(30,9)})
            using(var snap=(Form)Activator.CreateInstance(t,new object[]{null}))
            {
                snap.StartPosition=FormStartPosition.Manual;snap.Location=new Point(ar.Left+100,ar.Top+100);
                var bmp=new Bitmap(size.Width,size.Height);using(var g=Graphics.FromImage(bmp))g.Clear(Color.OrangeRed);
                Call(snap,"SetImageAndResetZoom",bmp,null);snap.Show();snap.Activate();Pump(60);
                var p=(PictureBox)Field(snap,"pictureBox1");
                Console.WriteLine("Initial "+size+" "+State(snap,p)); Require(snap.ClientSize==size,"Initial Show must preserve exact tiny viewport"); CheckViewport(snap,p);
                t.GetField("_smoothZoomEnabled",All).SetValue(snap,false);
                Call(snap,"ZoomToPercent",10);Pump(60);
                var geo=t.GetNestedType("AnnotationDisplayGeometry",BindingFlags.NonPublic);
                var arg=new object[]{p,(Bitmap)Field(snap,"_originalImage"),Rectangle.Empty};
                bool visible=(bool)geo.GetMethod("TryGetDisplayImageRect",All).Invoke(null,arg);
                Console.WriteLine("Zoom10 "+size+" "+State(snap,p)+" visible="+visible+" rect="+arg[2]); CheckViewport(snap,p); Require(visible&&p.SizeMode==PictureBoxSizeMode.StretchImage,"Tiny image vanished after zoom");
                Save(snap,Path.Combine(args[1],"tiny-"+size.Width+"x"+size.Height+".png"));
                // Repeated configured keyboard commands must remain bounded & visible.
                var floor=snap.ClientSize;
                for(int i=0;i<8;i++){Require(Shortcut(snap,"ZoomOut"),"Shortcut route missing");Pump(20);CheckViewport(snap,p);Require(snap.ClientSize.Width<=floor.Width&&snap.ClientSize.Height<=floor.Height,"Shrinking increased viewport");}
                Require(Shortcut(snap,"ZoomIn"),"Zoom-in shortcut route missing");Pump(40);CheckViewport(snap,p);
                Require(snap.ClientSize.Width>=floor.Width&&snap.ClientSize.Height>=floor.Height,"Zoom-in shrank tiny image");
                AssertExport(snap,size);
                Call(snap,"zoomOff"); Require(snap.ClientSize==size,"Reset changed original physical dimensions"); CheckViewport(snap,p);
                t.GetField("_smoothZoomEnabled",All).SetValue(snap,true);
                for(int i=0;i<12;i++){Require(Shortcut(snap,"ZoomOut"),"Smooth shortcut route missing");Pump(18);CheckViewport(snap,p);}
                Pump(400);CheckViewport(snap,p);
                Require(snap.ClientSize.Width<=size.Width&&snap.ClientSize.Height<=size.Height&&!(bool)Field(snap,"_isZoomAnimating"),"Smooth zoom-out never settled");
                AssertExport(snap,size);
                snap.Close();
            }
            foreach(var size in new[]{new Size(1,200),new Size(200,1),new Size(1,1)})
            using(var snap=(Form)Activator.CreateInstance(t,new object[]{null}))
            using(var src=new Bitmap(210,210))
            {
                using(var g=Graphics.FromImage(src))g.Clear(Color.OrangeRed);
                t.GetProperty("SuppressHistory",All).SetValue(snap,true);
                var load=a.GetType("Kiritori.Helpers.LoadMethod",true);
                Call(snap,"CaptureFromBitmap",src,new Rectangle(2,3,size.Width,size.Height),new Point(ar.Left+100,ar.Top+100),Enum.Parse(load,"Capture"));
                snap.Activate();Pump(100);
                var p=(PictureBox)Field(snap,"pictureBox1");
                Console.WriteLine("Real capture "+size+" "+State(snap,p));
                Require(snap.ClientSize==size&&snap.PointToScreen(Point.Empty)==new Point(ar.Left+100,ar.Top+100),"One-pixel physical capture mismatch");CheckViewport(snap,p);
                AssertExport(snap,size);snap.Close();
            }
            Console.WriteLine("PASS all three original symptom classes with real pointer, tiny capture, and shrinking");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{if(down)Up();}
    }
}




