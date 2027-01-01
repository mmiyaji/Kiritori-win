using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Forms;

internal static class AnnotationMosaicProbe
{
    const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    static Type type;
    static object Kind(string value) { return Enum.Parse(type.GetNestedType("AnnotationShapeKind",BindingFlags.NonPublic),value); }
    static object Get(object obj,string name) { return obj.GetType().GetField(name,Instance).GetValue(obj); }
    static void Set(object obj,string name,object val) { obj.GetType().GetField(name,Instance).SetValue(obj,val); }
    static object Call(object obj,string name,params object[] args) {return obj.GetType().GetMethod(name,Instance).Invoke(obj,args);}
    static void Assert(bool value,string message) {if(!value)throw new Exception(message);}
    static object Make(object win,Point start,Point end,int block) {
        var shape=Call(win,"CreateSpecialAnnotationShape",Kind("Mosaic"),start);
        Set(shape,"End",end); Set(shape,"MosaicBlockSize",block);
        return shape;
    }
    static Color Average(Bitmap src,Rectangle bounds,int block,int x,int y) {
        int left=bounds.Left+((x-bounds.Left)/block)*block;
        int top=bounds.Top+((y-bounds.Top)/block)*block;
        left=Math.Min(left,Math.Max(bounds.Left,bounds.Right-block));
        top=Math.Min(top,Math.Max(bounds.Top,bounds.Bottom-block));
        int endX=Math.Min(bounds.Right,left+block),endY=Math.Min(bounds.Bottom,top+block);
        int r=0,g=0,b=0,a=0,n=0;
        for(int yy=top; yy<endY; yy++)for(int xx=left;xx<endX;xx++) {
            var c=src.GetPixel(xx,yy);r+=c.R;g+=c.G;b+=c.B;a+=c.A;n++;
        }
        return Color.FromArgb(a/n,r/n,g/n,b/n);
    }
    static void Fill(Bitmap src) {
        for(int y=0;y<src.Height;y++)for(int x=0;x<src.Width;x++)
            src.SetPixel(x,y,Color.FromArgb(255,(x*19+y*3)%256,(x*7+y*31)%256,(x*13+y*17)%256));
    }
    [STAThread]
    static int Main(string[] args)
    {
        try {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            type=Assembly.LoadFrom(args[0]).GetType("Kiritori.SnapWindow",true);
            using(var win=(Form)Activator.CreateInstance(type,new object[]{null}))
            using(var src=new Bitmap(24,22,PixelFormat.Format32bppArgb)) {
                Fill(src);
                Set(win,"main_image",src);
                var shapes=(IList)Get(win,"_annotations");
                var shape=Make(win,new Point(2,3),new Point(11,12),4);
                shapes.Add(shape);
                var bounds=new Rectangle(2,3,9,9);
                using(var export=(Bitmap)Call(win,"CloneCurrentBitmapWithAnnotations",src)) {
                    for(int y=0;y<src.Height;y++)for(int x=0;x<src.Width;x++) {
                        var expected=bounds.Contains(x,y)?Average(src,bounds,4,x,y):src.GetPixel(x,y);
                        Assert(export.GetPixel(x,y).ToArgb()==expected.ToArgb(),"partial block/export pixel "+x+","+y+" expected "+expected+" actual "+export.GetPixel(x,y));
                    }
                    Assert(export.GetPixel(bounds.Right-1,bounds.Bottom-1).ToArgb() != src.GetPixel(bounds.Right-1,bounds.Bottom-1).ToArgb(), "raw 1x1 corner exposed");
                    using(var target=new Bitmap(48,44,PixelFormat.Format32bppArgb))
                    using(var g=Graphics.FromImage(target)) {
                        g.InterpolationMode=InterpolationMode.NearestNeighbor;g.PixelOffsetMode=PixelOffsetMode.Half;
                        g.DrawImage(src,new Rectangle(0,0,48,44),new Rectangle(0,0,24,22),GraphicsUnit.Pixel);
                        Call(win,"RenderAnnotationsToClient",g,new Rectangle(0,0,48,44),src.Size,false);
                        for(int y=bounds.Top*2;y<bounds.Bottom*2;y++)for(int x=bounds.Left*2;x<bounds.Right*2;x++)
                            Assert(target.GetPixel(x,y).ToArgb()==export.GetPixel(x/2,y/2).ToArgb(),"2x preview/export block alignment: "+x+","+y);
                    }
                }
                Console.WriteLine("PASS partial-edge shifted full block averages, no raw corner, outside unchanged, 2x preview/export alignment");
                // SourceCopy must overwrite a previously drawn annotation or pixels
                // in the region, while preserving the immediately adjacent pixels.
                using(var target=new Bitmap(24,22,PixelFormat.Format32bppArgb))
                using(var g=Graphics.FromImage(target)){
                    g.Clear(Color.Magenta);
                    Call(win,"RenderAnnotationsToClient",g,new Rectangle(0,0,24,22),src.Size,false);
                    for(int y=0;y<src.Height;y++)for(int x=0;x<src.Width;x++){
                        var expected=bounds.Contains(x,y)?Average(src,bounds,4,x,y):Color.Magenta;
                        Assert(target.GetPixel(x,y).ToArgb()==expected.ToArgb(),"masked pixel/neighbor "+x+","+y);
                    }
                }
                // Fractional zoom/offset must cover the entire mapped
                // selection, without spilling over at the far edges.
                foreach(var viewport in new[]{new Rectangle(3,2,12,11),new Rectangle(2,3,10,9),new Rectangle(1,2,31,29)})
                using(var target=new Bitmap(40,40,PixelFormat.Format32bppArgb))
                using(var g=Graphics.FromImage(target))
                {
                    g.Clear(Color.Magenta);
                    Call(win,"RenderAnnotationsToClient",g,viewport,src.Size,false);
                    var mapped=(Rectangle)Call(win,"ImageRectToClientRect",viewport,src.Size,bounds);
                    for(int y=0;y<40;y++)for(int x=0;x<40;x++)
                        Assert((target.GetPixel(x,y).ToArgb()!=Color.Magenta.ToArgb())==mapped.Contains(x,y),"fractional zoom clip gap/spill "+viewport+" "+x+","+y);
                }
                Console.WriteLine("PASS prior overlaid pixels completely replaced inside mosaic, surrounding pixels preserved; 50%, 41.7%, 129.2% zoom clips");
                Set(win,"_selectedAnnotationIndex",0);
                Call(win,"SetAnnotationMosaicBlockSize",8);
                using(var export=(Bitmap)Call(win,"CloneCurrentBitmapWithAnnotations",src)){}
                Call(win,"UndoLastAnnotation");
                Assert(((IList)Get(win,"_mosaicCache")).Count==0,"undo retained dead shape cache");
                using(var export=(Bitmap)Call(win,"CloneCurrentBitmapWithAnnotations",src))
                    Assert(export.GetPixel(3,4)==Average(src,bounds,4,3,4),"undo block average");
                Call(win,"RedoAnnotation");
                Assert(((IList)Get(win,"_mosaicCache")).Count==0,"redo retained dead shape cache");
                using(var export=(Bitmap)Call(win,"CloneCurrentBitmapWithAnnotations",src))
                    Assert(export.GetPixel(3,4)==Average(src,bounds,8,3,4),"redo block average");
                shapes=(IList)Get(win,"_annotations");
                for(int i=0;i<15;i++)shapes.Add(Make(win,new Point(i%4,i%3),new Point(20,18),4));
                using(var export=(Bitmap)Call(win,"CloneCurrentBitmapWithAnnotations",src)){}
                var cache=(IList)Get(win,"_mosaicCache");
                long bytes=0; foreach(var entry in cache) {var pixels=(Bitmap)Get(entry,"Pixels");bytes+=(long)pixels.Width*pixels.Height*4;}
                Assert(cache.Count<=8 && bytes<=64L*1024*1024,"native cache over limit");
                Call(win,"ClearAnnotations");
                Assert(cache.Count==0,"clear retained native cache");
                Console.WriteLine("PASS undo/redo exact pixels, stale cache release, 8 entries / 64 MiB cap, clear release");
                Set(win,"main_image",null);
            }
            // Imported image formats are not always native 32bpp ARGB.
            // The same source read must support indexed, RGB and PArgb.
            var build=type.GetMethod("BuildMosaicPixels",Static);
            foreach(var format in new[]{PixelFormat.Format24bppRgb,PixelFormat.Format32bppPArgb,PixelFormat.Format32bppRgb,PixelFormat.Format8bppIndexed})
            using(var source=new Bitmap(24,22,format))
            {
                if(format==PixelFormat.Format8bppIndexed) {var palette=source.Palette;palette.Entries[0]=Color.CornflowerBlue;source.Palette=palette;}
                else using(var g=Graphics.FromImage(source))g.Clear(Color.CornflowerBlue);
                using(var grid=(Bitmap)build.Invoke(null,new object[]{source,new Rectangle(3,2,9,9),4}))
                    Assert(grid.GetPixel(0,0).ToArgb()==source.GetPixel(3,2).ToArgb(),"pixel conversion for "+format);
            }
            Console.WriteLine("PASS RGB24, RGB32, PArgb32, indexed8 pixel inputs");
            return 0;
        }catch(Exception e){Console.Error.WriteLine(e.GetBaseException());return 1;}
    }
}
