// Compile this probe together with Kiritori/Services/Recording/GifWriter.cs and /r:System.Drawing.dll.
// No screen capture: all input frames and outputs are synthetic and use a private temp directory.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kiritori.Services.Recording;

internal static class GifExportProbe
{
    private static int Main()
    {
        string original = Environment.CurrentDirectory;
        string dir = Path.Combine(Path.GetTempPath(), "KiritoriGifProbe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Environment.CurrentDirectory = dir;
            using (var a = new Bitmap(24, 18))
            using (var b = new Bitmap(24, 18))
            using (var broken = new Bitmap(24, 18))
            {
                broken.Dispose(); // Fault during the second frame, after the first one was encoded.
                using (var g = Graphics.FromImage(a)) g.Clear(Color.Red);
                using (var g = Graphics.FromImage(b)) g.Clear(Color.Blue);
                var delays = new[] { 7, 13 };
                string existing = Path.Combine(dir, "existing.gif");
                GifWriter.SaveAnimatedGif(new[] { a, b }, delays, existing, true);
                byte[] before = File.ReadAllBytes(existing);
                ExpectFailure(() => GifWriter.SaveAnimatedGifOverwriteConfirmed(new[] { a, broken }, delays, existing, true));
                if (!File.ReadAllBytes(existing).SequenceEqual(before)) throw new Exception("Failed export replaced original file");
                string missing = Path.Combine(dir, "incomplete.gif");
                ExpectFailure(() => GifWriter.SaveAnimatedGif(new[] { a, broken }, delays, missing, true));
                if (File.Exists(missing)) throw new Exception("Failed export left a partial destination");
                if (Directory.GetFiles(dir).Length != 1) throw new Exception("Orphaned temporary output");
                // A viewer still holding the destination must not turn the old file into an incomplete GIF.
                using (var held = File.Open(existing, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool locked = false;
                    try { GifWriter.SaveAnimatedGifOverwriteConfirmed(new[] { b, a }, delays, existing, true); }
                    catch (IOException) { locked = true; }
                    catch (UnauthorizedAccessException) { locked = true; }
                    if (!locked) throw new Exception("Expected replacement of an open file to fail");
                }
                if (!File.ReadAllBytes(existing).SequenceEqual(before) || Directory.GetFiles(dir).Length != 1)
                    throw new Exception("Failed publication damaged the original file or left a staged file");
                bool collisionRejected = false;
                try { GifWriter.SaveAnimatedGif(new[] { b, a }, delays, existing, true); }
                catch (IOException) { collisionRejected = true; }
                if (!collisionRejected || !File.ReadAllBytes(existing).SequenceEqual(before))
                    throw new Exception("Default export clobbered a previous recording");
                GifWriter.SaveAnimatedGifOverwriteConfirmed(new[] { b, a }, delays, "existing.gif", true);
                using (var image = new Bitmap("existing.gif"))
                {
                    if (image.GetFrameCount(FrameDimension.Time) != 2) throw new Exception("Frame count");
                    var times = image.GetPropertyItem(0x5100).Value;
                    if (BitConverter.ToInt32(times, 0) != 7 || BitConverter.ToInt32(times, 4) != 13) throw new Exception("Delays");
                    if (BitConverter.ToUInt16(image.GetPropertyItem(0x5101).Value, 0) != 0) throw new Exception("Loop count");
                    image.SelectActiveFrame(FrameDimension.Time, 0);
                    if (image.GetPixel(4, 4).B < 180) throw new Exception("First frame");
                    image.SelectActiveFrame(FrameDimension.Time, 1);
                    if (image.GetPixel(4, 4).R < 180) throw new Exception("Second frame");
                }
                if (Directory.GetFiles(dir).Length != 1) throw new Exception("Unexpected extra output");

                // Force two writers to target the same name concurrently while
                // a pre-existing recording owns that name. The atomic moves
                // must preserve it and publish both independent sequences.
                byte[] preserved = File.ReadAllBytes(existing);
                using (var red = (Bitmap)a.Clone())
                using (var blue = (Bitmap)b.Clone())
                {
                    var gate = new ManualResetEventSlim(false);
                    var first = Task.Run(() => { gate.Wait(); return GifWriter.SaveAnimatedGifUnique(
                        new[]{red}, new[]{10}, existing, true, CancellationToken.None); });
                    var second = Task.Run(() => { gate.Wait(); return GifWriter.SaveAnimatedGifUnique(
                        new[]{blue}, new[]{10}, existing, true, CancellationToken.None); });
                    gate.Set();
                    Task.WaitAll(first,second);
                    if (first.Result == second.Result || first.Result == existing || second.Result == existing)
                        throw new Exception("Concurrent auto-save names did not diverge");
                    if (!File.ReadAllBytes(existing).SequenceEqual(preserved)) throw new Exception("Auto-save clobbered existing file");
                    using (var image = new Bitmap(first.Result))
                        if (image.GetPixel(4,4).R < 180) throw new Exception("Red recording lost");
                    using (var image = new Bitmap(second.Result))
                        if (image.GetPixel(4,4).B < 180) throw new Exception("Blue recording lost");
                    gate.Dispose();
                }
                using (var cancellation = new CancellationTokenSource())
                {
                    cancellation.Cancel();
                    bool canceled = false;
                    try { GifWriter.SaveAnimatedGifUnique(new[]{a}, new[]{10},
                            Path.Combine(dir,"cancel.gif"), true,cancellation.Token); }
                    catch (OperationCanceledException) { canceled = true; }
                    if (!canceled || File.Exists(Path.Combine(dir,"cancel.gif")))
                        throw new Exception("Canceled output published");
                }
                if (Directory.GetFiles(dir).Length != 3) throw new Exception("Unexpected staging output after collisions/cancel");
            }
            Console.WriteLine("PASS: atomic no-clobber, explicit replacement, concurrent unique saves, cancellation, cleanup and round trip");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        finally
        {
            Environment.CurrentDirectory = original;
            // Only remove the known outputs created under this unique private directory.
            foreach (string candidate in Directory.GetFiles(dir)) File.Delete(candidate);
            Directory.Delete(dir);
        }
    }
    private static void ExpectFailure(Action save)
    {
        try { save(); }
        catch (ArgumentException) { return; }
        throw new Exception("Expected the disposed second frame to fail encoding");
    }
}