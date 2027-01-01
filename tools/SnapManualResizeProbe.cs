using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using System.Collections.Generic;

internal static class SnapManualResizeProbe
{
    private const BindingFlags S=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    private const BindingFlags I=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static Type snapType, anchorType;
    private static void Need(bool ok,string label){if(!ok)throw new InvalidOperationException(label);}
    private static object Call(object target,string name,params object[] args)=>target.GetType().GetMethod(name,I).Invoke(target,args);
    private static object Read(object target,string name)=>target.GetType().GetField(name,I).GetValue(target);
    private static void Write(object target,string name,object value)=>target.GetType().GetField(name,I).SetValue(target,value);
    private static object Anchor(string name)=>Enum.Parse(anchorType,name);
    private static string SwapH(string a) => a.Replace("Left","$").Replace("Right","Left").Replace("$","Right");
    private static string SwapV(string a) => a.Replace("Top","$").Replace("Bottom","Top").Replace("$","Bottom");

    private static void VerifyGripGeometry()
    {
        var m=snapType.GetMethod("HitTestResizeAnchor",S);
        int probes=0;
        int[] sizes={1,2,3,4,5,6,8,10,15,20,31,40,71,100};
        foreach(int dpi in new[]{96,120,144,168,192,240,288})
        foreach(int w in sizes)
        foreach(int h in sizes)
        {
            var size=new Size(w,h);
            Func<int,int,string> hit=(x,y)=>m.Invoke(null,new object[]{size,new Point(x,y),dpi}).ToString();
            Need(hit(w/2,h/2)=="None","center must be movable "+size+" dpi "+dpi);
            Need(hit(-1,0)=="None"&&hit(w,0)=="None"&&hit(0,h)=="None","outside grip");
            if(w<=2||h<=2)
                Need(hit(0,0)=="None"&&hit(w-1,h-1)=="None","tiny/sliver move only");
            // Use representative pixel positions including start/end and
            // boundaries around all scaled grip extents.
            var xs=new HashSet<int>{0,w-1,w/2,Math.Min(1,w-1),Math.Max(w-2,0)};
            var ys=new HashSet<int>{0,h-1,h/2,Math.Min(1,h-1),Math.Max(h-2,0)};
            int grip=Math.Max(12,18*dpi/96),band=Math.Max(6,6*dpi/96);
            foreach(int q in new[]{grip-1,grip,band-1,band})
            {
                if(q>=0&&q<w){xs.Add(q);xs.Add(w-q-1);}
                if(q>=0&&q<h){ys.Add(q);ys.Add(h-q-1);}
            }
            foreach(int x in xs)
            foreach(int y in ys)
            {
                string a=hit(x,y);
                Need(hit(w-1-x,y)==SwapH(a),"horizontal mirror "+size+" "+x+","+y+" dpi "+dpi+" "+a);
                Need(hit(x,h-1-y)==SwapV(a),"vertical mirror "+size+" "+x+","+y+" dpi "+dpi+" "+a);
                probes+=3;
            }
        }
        Console.WriteLine("PASS tiny grip symmetry/reserved center: "+probes+" points 96–288 DPI");
    }

    private static void VerifyResizeBounds()
    {
        var m=snapType.GetMethod("CalculateManualResizeBounds",S);
        var start=new Rectangle(-530,170,300,200);
        int count=0;
        foreach(string anchor in new[]{"Left","Right","Top","Bottom","TopLeft","TopRight","BottomLeft","BottomRight"})
        foreach(var delta in new[]{new Point(0,0),new Point(24,16),new Point(-24,-16),new Point(600,400),new Point(-600,-400),new Point(17,-140),new Point(-90,34)})
        foreach(var minimum in new[]{new Size(1,1),new Size(25,50),new Size(150,20)})
        foreach(bool shift in new[]{false,true})
        {
            var b=(Rectangle)m.Invoke(null,new object[]{start,delta,Anchor(anchor),shift,1.5f,minimum});
            Need(b.Width>=minimum.Width&&b.Height>=minimum.Height,"positive min");
            Need(anchor.Contains("Left")?b.Right==start.Right:b.Left==start.Left,"opposite X anchor "+anchor+" "+b);
            Need(anchor.Contains("Top")?b.Bottom==start.Bottom:b.Top==start.Top,"opposite Y anchor "+anchor+" "+b);
            bool corner=(anchor.Contains("Left")||anchor.Contains("Right"))&&(anchor.Contains("Top")||anchor.Contains("Bottom"));
            if(shift&&corner)Need(Math.Abs(b.Width-1.5*b.Height)<=1.25,"shift aspect at clamp "+b);
            else
            {
                int ew=Math.Max(minimum.Width,start.Width+(anchor.Contains("Left")?-delta.X:anchor.Contains("Right")?delta.X:0));
                int eh=Math.Max(minimum.Height,start.Height+(anchor.Contains("Top")?-delta.Y:anchor.Contains("Bottom")?delta.Y:0));
                Need(ew==b.Width&&eh==b.Height,"free-stretch exact dimension "+anchor+" "+b);
            }
            count++;
        }
        Console.WriteLine("PASS free-stretch / Shift ratio / anchored minimum: "+count+" geometry cases");
    }

    private static void Hold(int ms)
    {
        var until=DateTime.UtcNow.AddMilliseconds(ms);
        while(DateTime.UtcNow<until){Application.DoEvents();Thread.Sleep(5);}
    }
    private static void VerifyDisplay(Form f, PictureBox picture, Image same, string stage)
    {
        Need(picture.SizeMode==PictureBoxSizeMode.StretchImage,stage+" changed preview to non-stretch mid-gesture");
        Need(ReferenceEquals(picture.Image,same),stage+" replaced source mid-gesture");
        Need(picture.ClientSize==f.ClientSize,stage+" viewport not filling client");
        var geometry=snapType.GetNestedType("AnnotationDisplayGeometry",BindingFlags.NonPublic);
        var parameters=new object[]{picture,Read(f,"main_image"),Rectangle.Empty};
        Need((bool)geometry.GetMethod("TryGetDisplayImageRect",S).Invoke(null,parameters),"annotation image rect missing");
        Need((Rectangle)parameters[2]==picture.ClientRectangle,"annotation mapping disagrees with stretch viewport");
    }
    private static void VerifyFinal(Form f,PictureBox picture,Image source)
    {
        Need(!(bool)Read(f,"_isResizeInteractive"),"preview still active");
        Need(picture.SizeMode==PictureBoxSizeMode.Normal,"not committed to Normal exact-size bitmap");
        Need(picture.Image!=null&&picture.Image.Size==f.ClientSize,"final bitmap dimensions != actual viewport");
        Need(!ReferenceEquals(source,picture.Image),"preview source left as normal unscaled");
    }

    private static void VerifyLifetime()
    {
        // No application window is shown. Test the same actual Form methods
        // and event paths with a synthetic image and pumped WinForms timer.
        using(var f=(Form)Activator.CreateInstance(snapType,new object[]{null}))
        {
            var picture=(PictureBox)Read(f,"pictureBox1");
            var bitmap=new Bitmap(301,203);
            using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.CornflowerBlue);g.FillRectangle(Brushes.Orange,225,165,70,30);}
            Call(f,"SetImageAndResetZoom",bitmap,null);
            Call(f,"StartZoomAnimationToScale",2f,160);
            Need((bool)Read(f,"_isZoomAnimating"),"precondition active zoom");
            Write(f,"_isResizing",true);
            Call(f,"BeginResizePreview");
            Need(!(bool)Read(f,"_isZoomAnimating"),"active keyboard zoom not cancelled");
            var source=picture.Image;
            Need(ReferenceEquals(source,Read(f,"main_image")),"static preview unexpectedly cloned source");
            foreach(var size in new[]{new Size(410,230),new Size(530,317),new Size(240,420),new Size(289,179)})
            {
                f.ClientSize=size;
                // Stay held beyond the old 120ms debounce.
                Hold(210);
                VerifyDisplay(f,picture,source,"held "+size);
                Call(f,"SnapWindow_ResizeEnd",f,EventArgs.Empty);
                VerifyDisplay(f,picture,source,"incidental native end "+size);
            }
            Call(f,"FinishMouseResize",false);
            VerifyFinal(f,picture,source);
            var committed=picture.Image;
            Call(f,"FinishMouseResize",false);
            Call(f,"SnapWindow_ResizeEnd",f,EventArgs.Empty);
            Need(ReferenceEquals(committed,picture.Image),"release committed again");
            // Capture loss calls the identical completion path.
            Write(f,"_isResizing",true);
            Call(f,"BeginResizePreview");
            source=picture.Image;
            f.ClientSize=new Size(233,117);
            Hold(200);
            VerifyDisplay(f,picture,source,"capture lost setup");
            Call(f,"PictureBox1_CaptureChanged",picture,EventArgs.Empty);
            VerifyFinal(f,picture,source);
            committed=picture.Image;
            Call(f,"PictureBox1_CaptureChanged",picture,EventArgs.Empty);
            Call(f,"SnapWindow_ResizeEnd",f,EventArgs.Empty);
            Need(ReferenceEquals(committed,picture.Image),"capture-loss committed twice");

            // Native begin/end also commits only on explicit end.
            Call(f,"SnapWindow_ResizeBegin",f,EventArgs.Empty);
            source=picture.Image;
            f.ClientSize=new Size(370,111);
            Hold(200);
            VerifyDisplay(f,picture,source,"native held");
            Call(f,"SnapWindow_ResizeEnd",f,EventArgs.Empty);
            VerifyFinal(f,picture,source);
            committed=picture.Image;
            Call(f,"SnapWindow_ResizeEnd",f,EventArgs.Empty);
            Need(ReferenceEquals(committed,picture.Image),"native end committed twice");
        }
        Console.WriteLine("PASS real hidden form preview remains StretchImage across >120ms holds; zoom-cancel, release, capture lost, native end exactly once");
    }

    private static void VerifyResampledAlpha()
    {
        // Test the real final resize renderer, including the border samples
        // that GDI+ bicubic interpolation used to fade to transparent black.
        // The window stays hidden, and all bitmaps are synthetic.
        using(var f=(Form)Activator.CreateInstance(snapType,new object[]{null}))
        {
            var picture=(PictureBox)Read(f,"pictureBox1");
            foreach(var color in new[]{Color.FromArgb(255,40,120,220),Color.FromArgb(128,40,120,220)})
            foreach(var size in new[]{new Size(133,67),new Size(11,7),new Size(1,1)})
            {
                var source=new Bitmap(37,23,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using(var g=Graphics.FromImage(source))g.Clear(color);
                var original=source.GetPixel(0,0);
                Call(f,"SetImageAndResetZoom",source,null);
                f.ClientSize=size;
                Call(f,"RefreshFromOriginalHiQ");
                var final=(Bitmap)picture.Image;
                Need(final.Size==f.ClientSize&&!ReferenceEquals(final,source),"Expected exact-size final resample");
                for(int y=0;y<final.Height;y++)for(int x=0;x<final.Width;x++)
                {
                    var c=final.GetPixel(x,y);
                    Need(Math.Abs(original.A-c.A)<=1&&Math.Abs(original.R-c.R)<=3&&Math.Abs(original.G-c.G)<=3&&Math.Abs(original.B-c.B)<=3,
                        "Resample changed solid alpha/color at "+size+" "+x+","+y+": "+color+" -> "+c);
                }
                Need(source.GetPixel(0,0).ToArgb()==original.ToArgb(),"Resample modified source");
            }
            // Real transparency is not flattened: transparent / semi-opaque
            // regions and source dimensions survive the resize renderer.
            var alphaSource=new Bitmap(37,23,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using(var g=Graphics.FromImage(alphaSource))
            {
                g.Clear(Color.Transparent);
                g.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                using(var semi=new SolidBrush(Color.FromArgb(128,220,40,40)))g.FillRectangle(semi,18,0,19,23);
            }
            Call(f,"SetImageAndResetZoom",alphaSource,null);
            f.ClientSize=new Size(148,92);
            Call(f,"RefreshFromOriginalHiQ");
            var scaled=(Bitmap)picture.Image;
            Need(scaled.GetPixel(0,0).A==0&&scaled.GetPixel(30,30).A==0,"Transparent region lost");
            Need(Math.Abs(scaled.GetPixel(147,91).A-128)<=1&&Math.Abs(scaled.GetPixel(125,40).A-128)<=1,"Semi-transparent region lost");
            using(var output=(Bitmap)Call(f,"GetCurrentBitmapClone"))
                Need(output.Size==alphaSource.Size&&output.GetPixel(0,0).A==0&&output.GetPixel(36,22).A==128,"Export used resampled display or lost true alpha");
        }
        Console.WriteLine("PASS final resize: opaque borders remain opaque, semi-alpha and transparent areas retained, export source unchanged");
    }

    [STAThread] public static int Main(string[] args)
    {
        try
        {
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            Need(System.Configuration.ConfigurationManager.OpenExeConfiguration(System.Configuration.ConfigurationUserLevel.PerUserRoamingAndLocal)
                .FilePath.IndexOf("SnapManualResizeProbe",StringComparison.OrdinalIgnoreCase)>=0,"Unsafe config");
            Application.EnableVisualStyles();
            var asm=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            snapType=asm.GetType("Kiritori.SnapWindow",true);
            anchorType=asm.GetType("Kiritori.Helpers.ResizeAnchor",true);
            VerifyGripGeometry();VerifyResizeBounds();
            if(args.Length<2||args[1]!="--geometry-only"){VerifyLifetime();VerifyResampledAlpha();}
            return 0;
        }
        catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}
