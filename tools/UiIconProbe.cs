using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Diagnostics;

internal static class UiIconProbe
{
    [DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process,uint flag);
    static Type Icon, Kind; static MethodInfo DrawMethod;
    static void Draw(Graphics g, Rectangle bounds, object kind, Color col, int px)
    {
        DrawMethod.Invoke(null,new object[]{g,bounds,kind,col,px});
    }
    static void Assert(bool ok,string message){if(!ok)throw new Exception(message);}
    static Rectangle Coverage(Bitmap b)
    {
        int l=b.Width,t=b.Height,r=-1,d=-1;
        for(int y=0;y<b.Height;y++) for(int x=0;x<b.Width;x++)
            if(b.GetPixel(x,y).A>=100){l=Math.Min(l,x);t=Math.Min(t,y);r=Math.Max(r,x);d=Math.Max(d,y);}
        return r<0?Rectangle.Empty:Rectangle.FromLTRB(l,t,r+1,d+1);
    }
    static void Main(string[] a)
    {
        try{
            var asm=Assembly.LoadFrom(a[0]);
            Icon=asm.GetType("Kiritori.Helpers.UiIcon",true);
            Kind=asm.GetType("Kiritori.Helpers.UiIconKind",true);
            DrawMethod=Icon.GetMethod("Draw",BindingFlags.Static|BindingFlags.NonPublic);
            var names=Enum.GetNames(Kind).Where(x=>x!="None").ToArray();
            int total=0;
            foreach(int dpi in new[]{96,120,144,192})
                foreach(int dip in new[]{16,18,20})
                    foreach(string n in names)
                    {
                        int sz=(int)Math.Round(dpi*dip/96f);
                        using(var b=new Bitmap(sz+12,sz+12,PixelFormat.Format32bppArgb))
                        using(var g=Graphics.FromImage(b))
                        {
                            g.Clear(Color.Transparent);
                            g.TranslateTransform(1,1);
                            var before=g.Transform.Elements;
                            var smoothing=g.SmoothingMode;
                            Draw(g,new Rectangle(5,5,sz,sz),Enum.Parse(Kind,n),Color.FromArgb(255,31,41,55),sz);
                            Assert(before.SequenceEqual(g.Transform.Elements)&&smoothing==g.SmoothingMode,"graphics state changed "+n);
                            Rectangle aabb=Coverage(b);
                            Assert(!aabb.IsEmpty && aabb.Left>=6 && aabb.Top>=6 && aabb.Right<=6+sz&&aabb.Bottom<=6+sz,"out of bounds/blank "+n+" "+sz+" "+aabb);
                            Assert(aabb.Width>=Math.Ceiling(sz*.40)&&aabb.Height>=Math.Ceiling(sz*(n=="More"?.10:.20)),"unreadably small glyph "+n+" "+sz+" "+aabb);
                        }
                        total++;
                    }
            string outDir=a[1]; Directory.CreateDirectory(outDir);
            int cols=8, cell=146, rows=(names.Length+cols-1)/cols;
            foreach(bool dark in new[]{false,true})
            {
                var bg=dark?Color.FromArgb(37,39,43):Color.White;
                var fg=dark?Color.WhiteSmoke:Color.FromArgb(31,41,55);
                using(var b=new Bitmap(cols*cell,rows*84))
                using(var g=Graphics.FromImage(b))
                using(var brush=new SolidBrush(fg))
                using(var font=new Font("Segoe UI",10))
                {
                    g.Clear(bg);
                    for(int i=0;i<names.Length;i++)
                    {
                        int x=(i%cols)*cell,y=(i/cols)*84;
                        var k=Enum.Parse(Kind,names[i]);
                        g.DrawString(names[i],font,brush,x+4,y+6);
                        Draw(g,new Rectangle(x+4,y+26,34,30),k,fg,16);
                        Draw(g,new Rectangle(x+38,y+26,34,30),k,fg,18);
                        Draw(g,new Rectangle(x+72,y+26,34,30),k,fg,20);
                        Draw(g,new Rectangle(x+106,y+26,36,30),k,fg,32);
                    }
                    b.Save(Path.Combine(outDir,dark?"icons-dark.png":"icons-light.png"),ImageFormat.Png);
                }
            }
            using(var b=new Bitmap(64,64))
            using(var g=Graphics.FromImage(b))
            using(var proc=Process.GetCurrentProcess())
            {
                var kinds=names.Select(n=>Enum.Parse(Kind,n)).ToArray();
                for(int i=0;i<names.Length;i++) Draw(g,new Rectangle(0,0,64,64),kinds[i],Color.Black,20);
                GC.Collect();GC.WaitForPendingFinalizers();
                int before=GetGuiResources(proc.Handle,0);
                var sw=Stopwatch.StartNew();
                for(int i=0;i<10000;i++) Draw(g,new Rectangle(0,0,64,64),kinds[i%kinds.Length],Color.Black,20);
                sw.Stop();GC.Collect();GC.WaitForPendingFinalizers();
                int after=GetGuiResources(proc.Handle,0);
                Assert(after-before<=1,"GDI object growth "+before+" -> "+after);
                Console.WriteLine("PASS common icons="+names.Length+" bounds/state="+total+" draw10000="+sw.ElapsedMilliseconds+"ms GDI="+before+"->"+after);
            }
        }catch(Exception ex){Console.Error.WriteLine(ex.GetBaseException());Environment.ExitCode=1;}
    }
}
