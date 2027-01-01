using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Kiritori.Services.History;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public sealed class HistoryPreviewLoaderTests
    {
        [Theory]
        [InlineData(1920,1080,1440,810)]
        [InlineData(3440,1440,1440,603)]
        [InlineData(1000,3000,333,1000)]
        [InlineData(500,200,500,200)]
        [InlineData(1,8000,1,1000)]
        public void PreviewFitsWithoutUpscaling(int w,int h,int expectedW,int expectedH)
        {
            Assert.True(HistoryPreviewLoader.TryGetPreviewSize(w,h,out var actual));
            Assert.Equal(expectedW,actual.Width);
            Assert.Equal(expectedH,actual.Height);
        }

        [Theory]
        [InlineData(0,100)]
        [InlineData(100,-1)]
        [InlineData(100000,100000)]
        public void RejectsInvalidOrExcessiveSourcePixels(int w,int h)
        {
            Assert.False(HistoryPreviewLoader.TryGetPreviewSize(w,h,out _));
        }

        [Fact]
        public void MissingUnreadableAndCancelledAreDistinct()
        {
            string path=Path.Combine(Path.GetTempPath(),"Kiritori-test-"+Guid.NewGuid().ToString("N")+".png");
            try
            {
                using(var result=HistoryPreviewLoader.Load(path,CancellationToken.None))
                {
                    Assert.Equal(HistoryPreviewStatus.Missing,result.Status);
                    Assert.False(result.FileAvailable);
                }
                File.WriteAllText(path,"invalid image content");
                using(var result=HistoryPreviewLoader.Load(path,CancellationToken.None))
                {
                    Assert.Equal(HistoryPreviewStatus.Unreadable,result.Status);
                    Assert.True(result.FileAvailable);
                }
                using(var cancellation=new CancellationTokenSource())
                {
                    cancellation.Cancel();
                    using(var result=HistoryPreviewLoader.Load(path,cancellation.Token))
                        Assert.Equal(HistoryPreviewStatus.Cancelled,result.Status);
                }
            }
            finally { if(File.Exists(path))File.Delete(path); }
        }

        [Fact]
        public void OwnedBoundedFrameDoesNotLockOriginalFile()
        {
            string path=Path.Combine(Path.GetTempPath(),"Kiritori-test-"+Guid.NewGuid().ToString("N")+".png");
            try
            {
                using(var source=new Bitmap(1920,1080))
                {
                    using(var g=Graphics.FromImage(source))g.Clear(Color.Teal);
                    source.Save(path,ImageFormat.Png);
                }
                var original=File.ReadAllBytes(path);
                using(var result=HistoryPreviewLoader.Load(path,CancellationToken.None))
                {
                    Assert.Equal(HistoryPreviewStatus.Ready,result.Status);
                    Assert.True(result.FileAvailable);
                    using(var preview=result.TakeFrame())
                    {
                        Assert.Equal(new Size(1440,810),preview.Size);
                        Assert.Equal(Color.Teal.ToArgb(),preview.GetPixel(100,100).ToArgb());
                        using(var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                            Assert.True(exclusive.Length>0);
                        Assert.Equal(original,File.ReadAllBytes(path));
                    }
                    Assert.Null(result.Frame);
                }
            }
            finally { if(File.Exists(path))File.Delete(path); }
        }

        [Fact]
        public void LargeFilesAreRejectedBeforeDecode()
        {
            string path=Path.Combine(Path.GetTempPath(),"Kiritori-test-"+Guid.NewGuid().ToString("N")+".png");
            try
            {
                using(var stream=new FileStream(path,FileMode.CreateNew))
                    stream.SetLength(HistoryPreviewLoader.MaxPreviewFileBytes+1);
                using(var result=HistoryPreviewLoader.Load(path,CancellationToken.None))
                {
                    Assert.Equal(HistoryPreviewStatus.TooLarge,result.Status);
                    Assert.True(result.FileAvailable);
                    Assert.Null(result.Frame);
                }
            }
            finally { if(File.Exists(path))File.Delete(path); }
        }
        [Fact]
        public void ThumbnailDecodeIsSmallReadOnlyAndCancellable()
        {
            string path=Path.Combine(Path.GetTempPath(),"Kiritori-thumb-"+Guid.NewGuid().ToString("N")+".png");
            try
            {
                using(var source=new Bitmap(1600,900))
                {
                    using(var g=Graphics.FromImage(source))g.Clear(Color.DarkCyan);
                    source.Save(path,ImageFormat.Png);
                }
                using(var result=HistoryPreviewLoader.LoadThumbnail(path,96,54,CancellationToken.None))
                {
                    Assert.Equal(HistoryPreviewStatus.Ready,result.Status);
                    Assert.Equal(new Size(96,54),result.Frame.Size);
                    Assert.Equal(Color.DarkCyan.ToArgb(),result.Frame.GetPixel(48,27).ToArgb());
                    using(var exclusive=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                        Assert.True(exclusive.Length>0);
                }
                using(var cancellation=new CancellationTokenSource())
                {
                    cancellation.Cancel();
                    using(var result=HistoryPreviewLoader.LoadThumbnail(path,96,54,cancellation.Token))
                        Assert.Equal(HistoryPreviewStatus.Cancelled,result.Status);
                }
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Write))
                    stream.SetLength(HistoryPreviewLoader.MaxPreviewFileBytes+1);
                using(var result=HistoryPreviewLoader.LoadThumbnail(path,96,54,CancellationToken.None))
                {
                    Assert.Equal(HistoryPreviewStatus.TooLarge,result.Status);
                    Assert.Null(result.Frame);
                }
            }
            finally { if(File.Exists(path))File.Delete(path); }
        }
    }
}

