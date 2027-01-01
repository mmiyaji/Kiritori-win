using System;
using System.Drawing;
using Kiritori.Helpers;
using Kiritori.Views.Capture;
using Xunit;

namespace Kiritori.Tests
{
    public class CapturePixelGeometryTests
    {
        [Theory]
        [InlineData(100, 3500, 70)]
        [InlineData(125, 3500, 70)]
        [InlineData(150, -1000, -200)]
        [InlineData(175, 20, -800)]
        public void UiDpiMustNotScaleDesktopOriginsOr100PercentContent(int dpiPercent,int x,int y)
        {
            // A former logical rectangle is deliberately wrong: the explicit
            // physical source must take precedence at every DPI.
            var source = new Rectangle(x,y,301,199);
            var oldLogical = new Rectangle((int)Math.Round(x*100.0/dpiPercent),
                (int)Math.Round(y*100.0/dpiPercent), (int)Math.Round(301*100.0/dpiPercent),
                (int)Math.Round(199*100.0/dpiPercent));
            Assert.Equal(source,DpiUtil.ResolvePhysicalCapture(source,oldLogical));
            Assert.Equal(source,DpiUtil.ResolvePhysicalCapture(Rectangle.Empty,source));
            Assert.Equal(new Size(301,199),DpiUtil.ZoomPhysicalSize(source,1f));
            Assert.Equal(new Size(602,398),DpiUtil.ZoomPhysicalSize(source,2f));
        }

        [Fact]
        public void ScaleOnlyChangeInvalidatesActiveSnapshotWithoutScalingCoordinates()
        {
            var a = new DisplayCaptureTopology.Monitor("MAIN",new Rectangle(0,0,3440,1440),new IntPtr(1),true,100);
            var b = new DisplayCaptureTopology.Monitor("SUB",new Rectangle(3440,0,1080,1920),new IntPtr(2),false,100);
            var changed = new DisplayCaptureTopology.Monitor("SUB",b.Bounds,b.Handle,false,125);
            var before=new DisplayCaptureTopology(new[]{a,b});
            var after=new DisplayCaptureTopology(new[]{a,changed});
            Assert.Equal(before.Bounds,after.Bounds);
            Assert.Equal(before.BitmapOffset(b),after.BitmapOffset(changed));
            Assert.False(before.SameAs(after));
        }

        [Fact]
        public void CropAcross3440PixelSeamKeeps48PixelsFromEachDisplay()
        {
            // 100% main screen next to a 125% (or 150%) secondary screen.
            // Their physical seam remains x=3440; UI DPI is not part of bitmaps.
            var topology = new DisplayCaptureTopology(new[] {
                new DisplayCaptureTopology.Monitor("MAIN", new Rectangle(0,0,3440,100), new IntPtr(1),true),
                new DisplayCaptureTopology.Monitor("SUB", new Rectangle(3440,0,1080,100), new IntPtr(2),false)
            });
            using(var bitmap=topology.Compose((g,m,offset)=>{
                using(var b=new SolidBrush(m.Primary?Color.Red:Color.Blue))g.FillRectangle(b,new Rectangle(offset,m.Bounds.Size));
            }))
            using(var crop=bitmap.Clone(new Rectangle(3392,20,96,50),bitmap.PixelFormat))
            {
                Assert.Equal(new Size(96,50),crop.Size);
                for(int x=0;x<96;x++) Assert.Equal((x<48?Color.Red:Color.Blue).ToArgb(),crop.GetPixel(x,25).ToArgb());
            }
        }
    }
}
