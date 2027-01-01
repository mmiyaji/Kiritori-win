using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kiritori.Services.Recording;
using Xunit;

public sealed class GifPublicationTests
{
    private static Bitmap Frame(Color color)
    {
        var image = new Bitmap(32,24);
        using (var graphics=Graphics.FromImage(image)) graphics.Clear(color);
        return image;
    }

    [Fact]
    public async Task ExactSaveCannotOverwriteAndUniqueSavePublishesBothRacingRecordings()
    {
        string directory=Path.Combine(Path.GetTempPath(),"Kiritori-gif-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string preferred=Path.Combine(directory,"recorded.gif");
        byte[] preserved={1,2,3,4,5};
        File.WriteAllBytes(preferred,preserved);
        try
        {
            using(var red=Frame(Color.Red))
            using(var blue=Frame(Color.Blue))
            {
                var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Assert.ThrowsAny<IOException>(()=>GifWriter.SaveAnimatedGif(new[]{red},new[]{10},preferred,true));
                Assert.Equal(preserved,File.ReadAllBytes(preferred));
                var first=Task.Run(async ()=>{await gate.Task;return GifWriter.SaveAnimatedGifUnique(new[]{red},
                    new[]{10},preferred,true,CancellationToken.None);});
                var second=Task.Run(async ()=>{await gate.Task;return GifWriter.SaveAnimatedGifUnique(new[]{blue},
                    new[]{10},preferred,true,CancellationToken.None);});
                gate.SetResult(true);
                string[] paths=await Task.WhenAll(first,second);
                Assert.NotEqual(preferred,paths[0]);
                Assert.NotEqual(preferred,paths[1]);
                Assert.NotEqual(paths[0],paths[1]);
                Assert.Equal(preserved,File.ReadAllBytes(preferred));
                using(var output=new Bitmap(paths[0]))
                    Assert.Equal(Color.Red.ToArgb(),output.GetPixel(4,4).ToArgb());
                using(var output=new Bitmap(paths[1]))
                    Assert.Equal(Color.Blue.ToArgb(),output.GetPixel(4,4).ToArgb());
                Assert.Equal(3,Directory.GetFiles(directory).Length);
                Assert.Empty(Directory.GetFiles(directory,".kiritori-gif-*"));
            }
        }
        finally
        {
            foreach(string file in Directory.GetFiles(directory))File.Delete(file);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void CancellationNeverPublishesOrReplacesExistingFile()
    {
        string directory=Path.Combine(Path.GetTempPath(),"Kiritori-gif-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string preferred=Path.Combine(directory,"recorded.gif");
        byte[] preserved={5,4,3,2,1};
        File.WriteAllBytes(preferred,preserved);
        try
        {
            using(var image=Frame(Color.Red))
            using(var cancellation=new CancellationTokenSource())
            {
                cancellation.Cancel();
                Assert.Throws<OperationCanceledException>(()=>GifWriter.SaveAnimatedGifUnique(new[]{image},new[]{10},
                    preferred,true,cancellation.Token));
                Assert.Equal(preserved,File.ReadAllBytes(preferred));
                Assert.Single(Directory.GetFiles(directory));
            }
        }
        finally
        {
            foreach(string file in Directory.GetFiles(directory))File.Delete(file);
            Directory.Delete(directory);
        }
    }
    // Hold the palette pass after its first frame while staging output exists.
    // A real cancellation must remove that stage and never publish a partial file.
    private sealed class HeldFrames : IList<Bitmap>
    {
        private readonly Bitmap[] _frames;
        private readonly TaskCompletionSource<bool> _entered;
        private readonly ManualResetEventSlim _release;
        public HeldFrames(Bitmap first, Bitmap second, TaskCompletionSource<bool> entered, ManualResetEventSlim release)
        { _frames=new[]{first,second};_entered=entered;_release=release; }
        public IEnumerator<Bitmap> GetEnumerator()
        {
            yield return _frames[0];
            _entered.TrySetResult(true);
            if(!_release.Wait(10000)) throw new TimeoutException("Test did not release palette pass.");
            yield return _frames[1];
        }
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
        public int Count=>_frames.Length;
        public bool IsReadOnly=>true;
        public Bitmap this[int i]{get=>_frames[i];set=>throw new NotSupportedException();}
        public int IndexOf(Bitmap item)=>Array.IndexOf(_frames,item);
        public bool Contains(Bitmap item)=>IndexOf(item)>=0;
        public void CopyTo(Bitmap[] array,int arrayIndex)=>_frames.CopyTo(array,arrayIndex);
        public void Add(Bitmap item)=>throw new NotSupportedException();
        public void Clear()=>throw new NotSupportedException();
        public void Insert(int index,Bitmap item)=>throw new NotSupportedException();
        public bool Remove(Bitmap item)=>throw new NotSupportedException();
        public void RemoveAt(int index)=>throw new NotSupportedException();
    }

    [Fact]
    public async Task CancellationDuringPalettePassRemovesStagedFileWithoutPublishing()
    {
        string directory=Path.Combine(Path.GetTempPath(),"Kiritori-gif-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string preferred=Path.Combine(directory,"recorded.gif");
        byte[] preserved={9,8,7,6};
        File.WriteAllBytes(preferred,preserved);
        try
        {
            using(var first=Frame(Color.Red))
            using(var second=Frame(Color.Blue))
            using(var cancellation=new CancellationTokenSource())
            using(var release=new ManualResetEventSlim(false))
            {
                var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var frames=new HeldFrames(first,second,entered,release);
                var task=Task.Run(()=>GifWriter.SaveAnimatedGifUnique(frames,new[]{10,10},
                    preferred,true,cancellation.Token));
                try
                {
                    Assert.Same(entered.Task, await Task.WhenAny(entered.Task,Task.Delay(10000)));
                    Assert.Single(Directory.GetFiles(directory,".kiritori-gif-*"));
                    Assert.False(task.IsCompleted);
                    cancellation.Cancel();
                    release.Set();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(async ()=>{await task;});
                    Assert.Equal(preserved,File.ReadAllBytes(preferred));
                    Assert.Single(Directory.GetFiles(directory));
                }
                finally
                {
                    cancellation.Cancel();
                    release.Set();
                    try { await task; } catch { }
                }
            }
        }
        finally
        {
            foreach(string file in Directory.GetFiles(directory))File.Delete(file);
            Directory.Delete(directory);
        }
    }
}

