// Compile this probe together with Kiritori/Services/Recording/GifWriter.cs and /r:System.Drawing.dll.
// No screen capture: all input frames and outputs are synthetic and use a private temp directory.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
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
                ExpectFailure(() => GifWriter.SaveAnimatedGif(new[] { a, broken }, delays, existing, true));
                if (!File.ReadAllBytes(existing).SequenceEqual(before)) throw new Exception("Failed export replaced original file");
                string missing = Path.Combine(dir, "incomplete.gif");
                ExpectFailure(() => GifWriter.SaveAnimatedGif(new[] { a, broken }, delays, missing, true));
                if (File.Exists(missing)) throw new Exception("Failed export left a partial destination");
                if (Directory.GetFiles(dir).Length != 1) throw new Exception("Orphaned temporary output");
                // A viewer still holding the destination must not turn the old file into an incomplete GIF.
                using (var held = File.Open(existing, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool locked = false;
                    try { GifWriter.SaveAnimatedGif(new[] { b, a }, delays, existing, true); }
                    catch (IOException) { locked = true; }
                    catch (UnauthorizedAccessException) { locked = true; }
                    if (!locked) throw new Exception("Expected replacement of an open file to fail");
                }
                if (!File.ReadAllBytes(existing).SequenceEqual(before) || Directory.GetFiles(dir).Length != 1)
                    throw new Exception("Failed publication damaged the original file or left a staged file");
                GifWriter.SaveAnimatedGif(new[] { b, a }, delays, "existing.gif", true);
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
            }
            Console.WriteLine("PASS: failed new and existing exports, cleanup, relative export, two-frame round trip, frame delays and loop");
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