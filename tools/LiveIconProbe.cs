using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.Reflection;
using System.Windows.Forms;
using System.IO;

internal static class LiveIconProbe
{
    const BindingFlags I=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    const BindingFlags S=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static void Assert(bool ok,string label) { if(!ok) throw new InvalidOperationException(label); }
    static void Set(object o,string n,object v) { o.GetType().GetField(n,I).SetValue(o,v); }
    static object Get(object o,string n) => o.GetType().GetField(n,I).GetValue(o);
    static object Call(object o,string n,params object[] args) => o.GetType().GetMethod(n,I).Invoke(o,args);
    static int Gray(Color c)=>(c.R*299+c.G*587+c.B*114)/1000;
    static void Count(Bitmap b, Rectangle r, out int dark, out int light)
    {
        dark=light=0;
        for(int x=r.Left;x<r.Right;x++)
        for(int y=r.Top;y<r.Bottom;y++)
        {
            int g=Gray(b.GetPixel(x,y));
            if(g<35)dark++;
            if(g>220)light++;
        }
    }
    static void VerifyGeometry(Type t)
    {
        var m=t.GetMethod("CalculateInlineCloseRect",S);
        var hm=t.GetMethod("CalculatePlaybackHudRect",S);
        int total=0;
        foreach(int dpi in new[]{96,120,144,168,192,240})
        {
            int grip=Math.Max(8,dpi*8/96);
            float scale=dpi/96f;
            foreach(int w in new[]{0,10,20,32,40,42,47,48,56,64,72,80,96,120,180,200,240,340,1000})
            foreach(int h in new[]{0,10,20,32,40,42,47,48,56,64,72,80,96,120,180,220,240,1000})
            {
                var size=new Size(w,h);
                var r=(Rectangle)m.Invoke(null,new object[]{size,dpi});
                var hud=(Rectangle)hm.Invoke(null,new object[]{size,dpi});
                Assert(!r.IntersectsWith(hud),"close target may not overlap playback hit rect");
                Assert(!r.Contains(new Point(w/2,h/2)),"never close from center");
                if(!r.IsEmpty)
                {
                    Assert(r.Top==w-r.Right,"equal inline close margins");
                    Assert(r.Top>grip && r.Left>grip && r.Bottom<=h-grip,"inline close clear of resize grip");
                    Assert(r.Width==r.Height && r.Width>=Math.Round(24*scale) && r.Width<=Math.Round(32*scale),"inline close target size");
                }
                int preferred=(int)Math.Round(32*scale), pad=(int)Math.Round(16*scale);
                var full=new Rectangle(w-pad-preferred,pad,preferred,preferred);
                if(Math.Min(w,h)>=preferred+2*pad && !full.IntersectsWith(hud) && !full.Contains(new Point(w/2,h/2)))
                    Assert(r==full,"preferred inline close layout when no HUD collision");
                total++;
            }
        }
        // Explicit regression sizes scaled to each DPI.
        foreach(int dpi in new[]{96,120,144,168,192,240})
        foreach(int dip in new[]{72,80})
        {
            int side=(int)Math.Round(dip*dpi/96f);
            var size=new Size(side,side);
            var r=(Rectangle)m.Invoke(null,new object[]{size,dpi});
            var hud=(Rectangle)hm.Invoke(null,new object[]{size,dpi});
            Assert(!hud.IsEmpty && r.IsEmpty,"central HUD remains sole target at 72/80 DIPs");
        }
        Console.WriteLine("PASS inline close geometry/HUD collision "+total+" combinations plus explicit 72/80 DIP");
    }
    static void VerifyPaint(Type t,string output)
    {
        using(var f=(Form)Activator.CreateInstance(t))
        {
            f.ClientSize=new Size(340,220);
            Set(f,"_captionHidden",true); Set(f,"_windowHot",true);
            Rectangle r=(Rectangle)Call(f,"GetCloseRect");
            Assert(!r.IsEmpty,"render target");
            Assert((bool)Call(f,"IsPointOverClose",new Point(r.Left+1,r.Top+1)),"hit inside painted target");
            Assert(!(bool)Call(f,"IsPointOverClose",new Point(r.Left-1,r.Top+1)),"no hit outside target");
            foreach(Color canvas in new[]{Color.White,Color.Black})
            foreach(bool hot in new[]{false,true})
            {
                Set(f,"_hoverClose",hot);
                using(var b=new Bitmap(f.ClientSize.Width,f.ClientSize.Height))
                using(var g=Graphics.FromImage(b))
                {
                    g.Clear(canvas); Call(f,"DrawInlineClose",g);
                    Color bg=b.GetPixel(r.Left+r.Width/2,r.Top+Math.Max(3,r.Height/8));
                    Assert(Gray(bg)<128 || SystemInformation.HighContrast,"visible plate");
                    int light,dark;
                    Count(b,Rectangle.Inflate(r,-4,-4),out dark,out light);
                    Assert(light>3 || SystemInformation.HighContrast,"glyph visible over plate");
                    Assert(b.GetPixel(0,0).ToArgb()==canvas.ToArgb(),"draw limited to target");
                    b.Save(Path.Combine(output,"LiveClose-"+canvas.Name+"-"+hot+".png"),ImageFormat.Png);
                }
            }
            Set(f,"_windowHot",false);
            Assert(!(bool)Call(f,"IsPointOverClose",new Point(r.Left+1,r.Top+1)),"hidden close not hittable");
            Set(f,"_windowHot",true); Set(f,"_captionHidden",false);
            Assert(!(bool)Call(f,"IsPointOverClose",new Point(r.Left+1,r.Top+1)),"caption-visible close not hittable");
        }
        Console.WriteLine("PASS inline close plate/contrast, hit visibility");
    }
    static void VerifyBadge(Assembly a,string output)
    {
        var type=a.GetType("Kiritori.Views.LiveCapture.TitleIconBadger",true);
        var stateType=a.GetType("Kiritori.Views.LiveCapture.LiveBadgeState",true);
        var draw=type.GetMethod("DrawBadge",S);
        string[] names={"Rendering","Recording","Paused","Stopped"};
        var sheet=new Bitmap(32*4,32*4);
        using(var sg=Graphics.FromImage(sheet))
        {
            sg.Clear(Color.White);
            int row=0;
            foreach(int size in new[]{16,20,24,32})
            {
                int col=0;
                foreach(string name in names)
                {
                    using(var b=new Bitmap(size,size,PixelFormat.Format32bppPArgb))
                    using(var g=Graphics.FromImage(b))
                    {
                        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        g.Clear(Color.FromArgb(50,0,0,0));
                        draw.Invoke(null,new object[]{g,new Size(size,size),Enum.Parse(stateType,name)});
                        sg.DrawImageUnscaled(b,col*32,row*32);
                    }
                    col++;
                }
                row++;
            }
        }
        using(sheet){sheet.Save(Path.Combine(output,"LiveBadges.png"),ImageFormat.Png);}
        using(var form=new Form())
        using(var badger=(IDisposable)Activator.CreateInstance(type,new object[]{form}))
        {
            foreach(int dpi in new[]{96,120,144,192,96})
            {
                Set(badger,"_dpi",dpi);
                foreach(string name in names)Call(badger,"SetState",Enum.Parse(stateType,name));
                Assert(((IDictionary)Get(badger,"_cache")).Count<=5,"bound badge native icon cache");
            }
        }
        Console.WriteLine("PASS badge shape preview + bounded cache across DPI");
    }
    static void VerifyGuides(Assembly a,string output)
    {
        var type=a.GetType("Kiritori.ScreenWindow",true);
        using(var f=(Form)Activator.CreateInstance(type,new object[]{null,new Func<int>(()=>96)}))
        {
            // Simulated mixed scaling + negative virtual desktop coordinates,
            // just as the physical canvas maps a pointer back to its monitor.
            var topologyType=a.GetType("Kiritori.Views.Capture.DisplayCaptureTopology",true);
            var monitorType=a.GetType("Kiritori.Views.Capture.DisplayCaptureTopology+Monitor",true);
            var monitors=Array.CreateInstance(monitorType,2);
            monitors.SetValue(Activator.CreateInstance(monitorType,new object[]{"right",new Rectangle(0,0,1920,1080),(IntPtr)1,true,100}),0);
            monitors.SetValue(Activator.CreateInstance(monitorType,new object[]{"left",new Rectangle(-2560,0,2560,1440),(IntPtr)2,false,150}),1);
            var topology=Activator.CreateInstance(topologyType,I,null,new object[]{monitors},null);
            Set(f,"captureTopology",topology);
            Assert(Math.Abs((float)Call(f,"GuideScale",new Point(10,10))-1.5f)<0.001f,"left mixed DPI from physical pointer");
            Assert(Math.Abs((float)Call(f,"GuideScale",new Point(2570,10))-1f)<0.001f,"right mixed DPI from physical pointer");
            Set(f,"captureTopology",null);
            foreach(int dpi in new[]{96,120,144,192})
            foreach(Color canvas in new[]{Color.White,Color.Black,Color.Gray})
            {
                Call(f,"OnHostDpiChanged",dpi);
                using(var b=new Bitmap(200,140))
                using(var g=Graphics.FromImage(b))
                {
                    g.Clear(canvas);
                    Call(f,"DrawGuideRectangle",g,new Rectangle(15,15,100,70),new Point(115,85));
                    Call(f,"DrawCrosshair",g,new Point(45,110));
                    Call(f,"DrawCursorGuideLines",g,new Point(160,100),b.Size);
                    int dark,light;
                    Count(b,new Rectangle(20,10,80,11),out dark,out light);
                    Assert(dark>10 && light>10,"contrast selection outline");
                    Count(b,new Rectangle(35,100,21,21),out dark,out light);
                    Assert(dark>10 && light>10,"contrast crosshair");
                    Count(b,new Rectangle(155,30,11,60),out dark,out light);
                    Assert(dark>10 && light>10,"contrast full guide");
                    Assert(b.GetPixel(0,0).ToArgb()==canvas.ToArgb(),"unrelated pixels unchanged");
                    b.Save(Path.Combine(output,"Guides-"+dpi+"-"+canvas.Name+".png"),ImageFormat.Png);
                }
            }
        }
        Console.WriteLine("PASS two-tone selection guides at 96/120/144/192 DPI");
    }
    [STAThread] public static int Main(string[] args)
    {
        try
        {
            Application.EnableVisualStyles();
            var a=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var type=a.GetType("Kiritori.Views.LiveCapture.LivePreviewWindow",true);
            Directory.CreateDirectory(args[1]);
            VerifyGeometry(type); VerifyPaint(type,args[1]); VerifyBadge(a,args[1]); VerifyGuides(a,args[1]);
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }
}



