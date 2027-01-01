using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Kiritori.Services.Recording;
using Kiritori.Views.LiveCapture;
using Xunit;

public sealed class LiveCaptureTimingTests
{
    private const long F = 10000000;
    [Theory, InlineData(5), InlineData(10), InlineData(15), InlineData(30), InlineData(60)]
    public void PhasePreservesRateWithoutDoubleThrottling(int fps)
    {
        foreach (int source in new[] { fps, 120 })
        {
            var gate = new FrameRateDeadline(F);
            int count = 0;
            for (int i = 0; i < source * 60; i++)
                if (gate.TryTake((long)Math.Round(i * (double)F / source), fps)) count++;
            Assert.Equal(fps * 60, count);
        }
    }

    [Fact]
    public void LongStallResumesWithoutBacklogAndRateChangesImmediately()
    {
        var gate = new FrameRateDeadline(F);
        Assert.True(gate.TryTake(0, 60));
        Assert.False(gate.TryTake(1, 60));
        Assert.True(gate.TryTake(10 * F, 60));
        Assert.False(gate.TryTake(10 * F + 1, 60));
        Assert.True(gate.TryTake(10 * F + 1, 1));
        Assert.True(gate.TryTake(10 * F + 2, 60));
        Assert.True(gate.TryTake(10 * F + 2, 0));
        Assert.True(gate.TryTake(10 * F + 2, 0));
    }

    [Theory, InlineData(60,false,false,0,0,1), InlineData(60,false,true,30,15,30),
     InlineData(5,true,true,0,30,30), InlineData(60,true,true,0,30,60),
     InlineData(0,true,true,30,15,0), InlineData(0,true,true,0,0,5)]
    public void RecordingDemandIsIndependent(int preview,bool active,bool adaptive,int mp4,int gif,int expected)
        => Assert.Equal(expected, LiveFrameDemand.ProducerFps(preview,active,adaptive,mp4,gif));

    [Theory, InlineData(60,60,false), InlineData(10,30,true), InlineData(10,0,true), InlineData(0,30,false)]
    public void IndependentSamplingOnlyIfNecessary(int preview,int producer,bool expected)
        => Assert.Equal(expected,LiveFrameDemand.NeedsPreviewSampling(preview,producer));

    [Fact]
    public void ExactPixelComparisonCatchesSingleOffGridChange()
    {
        using (var a = new Bitmap(64,64,PixelFormat.Format32bppArgb))
        using (var b = (Bitmap)a.Clone())
        {
            Assert.True(LiveFrameEquality.SamePixels(a,b));
            b.SetPixel(11,17,Color.Red);
            Assert.False(LiveFrameEquality.SamePixels(a,b));
        }
    }
    private static CaptureSourceIdentity.Display D(int id,string name,int x,int y,int w,int h) =>
        new CaptureSourceIdentity.Display { Handle=(IntPtr)id,Name=name,Bounds=new Rectangle(x,y,w,h) };

    [Fact]
    public void CaptureSourceRejectsRelevantButNotUnrelatedTopologyChange()
    {
        var region = new Rectangle(-50,10,100,100);
        var current = new List<CaptureSourceIdentity.Display> {D(1,"A",-1920,0,1920,1080),D(2,"B",0,0,1920,1080),D(3,"C",1920,0,1920,1080)};
        var identity = CaptureSourceIdentity.Capture(region,r=>current);
        Assert.True(identity.Matches(region));
        current.Reverse();
        Assert.True(identity.Matches(region));
        current[0]=D(33,"Other",1920,0,2560,1080);
        Assert.True(identity.Matches(region));
        current[1]=D(2,"C",0,0,1920,1080);
        Assert.False(identity.Matches(region));
        current[1]=D(2,"B",0,-50,1920,1080);
        Assert.False(identity.Matches(region));
        current.RemoveAt(1);
        Assert.False(identity.Matches(region));
        current=null;
        Assert.False(identity.Matches(region));
    }

    [Fact]
    public void OptimizedGifPreservesOnePixelChangesAndDuration()
    {
        string output = Path.Combine(Path.GetTempPath(),"Kiritori-test-"+Guid.NewGuid().ToString("N")+".gif");
        var frames = new List<Bitmap>();
        try
        {
            for (int i=0;i<10;i++)
            {
                var bitmap=new Bitmap(320,180,PixelFormat.Format32bppArgb);
                using(var graphics=Graphics.FromImage(bitmap)) graphics.Clear(Color.White);
                bitmap.SetPixel(11,17,i%2==0?Color.Red:Color.Blue);
                frames.Add(bitmap);
            }
            GifWriter.SaveAnimatedGif(frames,new int[]{10,10,10,10,10,10,10,10,10,10},output,true);
            using(var image=Image.FromFile(output))
            {
                var dimension=new FrameDimension(image.FrameDimensionsList[0]);
                Assert.Equal(10,image.GetFrameCount(dimension));
                var delays=image.GetPropertyItem(0x5100).Value;
                int duration=0;
                for(int i=0;i<delays.Length;i+=4)duration+=BitConverter.ToInt32(delays,i);
                Assert.Equal(100,duration);
                for(int i=0;i<10;i++)
                {
                    image.SelectActiveFrame(dimension,i);
                    using(var frame=new Bitmap(image))
                    {
                        Assert.Equal((i%2==0?Color.Red:Color.Blue).ToArgb(),frame.GetPixel(11,17).ToArgb());
                        Assert.Equal(Color.White.ToArgb(),frame.GetPixel(0,0).ToArgb());
                    }
                }
            }
        }
        finally
        {
            foreach(var bitmap in frames) bitmap.Dispose();
            if(File.Exists(output))File.Delete(output);
        }
    }
}
