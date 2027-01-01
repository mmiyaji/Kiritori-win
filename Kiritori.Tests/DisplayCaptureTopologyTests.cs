using System;
using System.Drawing;
using Kiritori.Views.Capture;
using Xunit;

namespace Kiritori.Tests
{
    public class DisplayCaptureTopologyTests
    {
        private static DisplayCaptureTopology.Monitor M(string d, int x, int y, int w, int h, int handle, bool primary=false) =>
            new DisplayCaptureTopology.Monitor(d, new Rectangle(x,y,w,h), new IntPtr(handle), primary);

        [Fact]
        public void ReconnectionAndSwapAreDetectedEvenWithSameBounds()
        {
            var main = M("DISPLAY1",0,0,12,8,1,true);
            var sub = M("DISPLAY3",12,0,8,12,3);
            var original = new DisplayCaptureTopology(new[] {main,sub});
            Assert.True(original.SameAs(new DisplayCaptureTopology(new[] {sub,main})));
            Assert.False(original.SameAs(new DisplayCaptureTopology(new[] {main})));
            Assert.False(original.SameAs(new DisplayCaptureTopology(new[] {main,M("DISPLAY3",12,0,8,12,30)})));
            Assert.False(original.SameAs(new DisplayCaptureTopology(new[] {
                M("DISPLAY3",0,0,12,8,3,true), M("DISPLAY1",12,0,8,12,1)})));
            Assert.False(original.SameAs(new DisplayCaptureTopology(new[] {main,M("DISPLAY3",-8,0,8,12,3)})));
            Assert.False(original.SameAs(new DisplayCaptureTopology(new[] {main,M("DISPLAY3",12,0,12,8,3)})));
        }

        [Fact]
        public void ComposeUsesPhysicalOffsetsAndLeavesGapsBlack()
        {
            var monitors = new[] {
                M("DISPLAY2",-8,-4,8,12,2),
                M("DISPLAY1",0,0,12,8,1,true),
                M("DISPLAY3",12,1,5,7,3)
            };
            var topology = new DisplayCaptureTopology(monitors);
            Assert.Equal(new Rectangle(-8,-4,25,12),topology.Bounds);
            using (var bitmap = topology.Compose((g,m,offset) =>
            {
                using (var b = new SolidBrush(m.Device=="DISPLAY1" ? Color.Red : m.Device=="DISPLAY2" ? Color.Blue : Color.Green))
                    g.FillRectangle(b,new Rectangle(offset,m.Bounds.Size));
            }))
            {
                Assert.Equal(Color.Blue.ToArgb(),bitmap.GetPixel(0,0).ToArgb());
                Assert.Equal(Color.Red.ToArgb(),bitmap.GetPixel(8,4).ToArgb());
                Assert.Equal(Color.Green.ToArgb(),bitmap.GetPixel(20,5).ToArgb());
                Assert.Equal(Color.Black.ToArgb(),bitmap.GetPixel(20,0).ToArgb());
            }
        }

        [Fact]
        public void MirrorRectangleCapturedOnceAndPrimaryWins()
        {
            var topology = new DisplayCaptureTopology(new[] {
                M("DISPLAY2",0,0,8,8,2),
                M("DISPLAY1",0,0,8,8,1,true)
            });
            int writes=0;
            using (var bitmap=topology.Compose((g,m,offset) => {writes++; Assert.Equal("DISPLAY1",m.Device); g.Clear(Color.Red);}))
            {
                Assert.Equal(1,writes);
                Assert.Equal(Color.Red.ToArgb(),bitmap.GetPixel(7,7).ToArgb());
            }
        }

        [Fact]
        public void PartialCaptureFailsInsteadOfReturningWrongImage()
        {
            var topology = new DisplayCaptureTopology(new[] {M("DISPLAY1",0,0,8,8,1,true),M("DISPLAY2",8,0,8,8,2)});
            Assert.Throws<InvalidOperationException>(() => topology.Compose((g,m,p) =>
            {
                if(m.Device=="DISPLAY2") throw new InvalidOperationException("disconnected");
                g.Clear(Color.Red);
            }));
        }
    }
}
