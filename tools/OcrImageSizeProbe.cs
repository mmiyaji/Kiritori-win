// Windows integration probe: only generated bitmaps, no screen/clipboard/config access.
// csc /nologo /r:System.Drawing.dll OcrImageSizeProbe.cs
// OcrImageSizeProbe.exe <path-to-built-Kiritori.exe>  (requires an installed English Windows OCR language)
using System;
using System.Collections;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

internal static class OcrImageSizeProbe
{
    private static int Main(string[] args)
    {
        if (args.Length != 1) { Console.Error.WriteLine("Expected path to Kiritori.exe"); return 2; }
        try
        {
            var app = Assembly.LoadFrom(Path.GetFullPath(args[0]));
            var provider = app.CreateInstance("Kiritori.Services.Ocr.WindowsOcrProvider");
            var languages = (string[])provider.GetType().GetMethod("GetSupportedLanguages").Invoke(provider, null);
            var english = languages.FirstOrDefault(lang => string.Equals(lang.Split('-')[0], "en", StringComparison.OrdinalIgnoreCase));
            if (english == null) { Console.Error.WriteLine("SKIP: English Windows OCR pack is not installed."); return 2; }
            // Derive sizes from the actual OS limit so a change in Windows does not weaken these cases.
            var engineType = Type.GetType("Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType=WindowsRuntime", true);
            int limit = Convert.ToInt32(engineType.GetProperty("MaxImageDimension").GetValue(null));
            Console.WriteLine("Windows OCR limit: " + limit);
            Check(app, provider, english, 480, 120, 45, 32, true);
            Check(app, provider, english, limit / 2 + 1000, 140, limit / 3, 35, true);
            Check(app, provider, english, limit + 1100, 140, limit * 2 / 3, 35, false);
            Check(app, provider, english, 400, limit + 337, 55, limit * 3 / 4, true);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException()); return 1; }
    }

    private static void Check(Assembly app, object provider, string language, int width, int height, int x, int y, bool preprocess)
    {
        using (var bmp = new Bitmap(width, height))
        using (var font = new Font("Arial", 32, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.DrawString("CAPTURE READY", font, Brushes.Black, x, y);
            }
            var options = app.CreateInstance("Kiritori.Services.Ocr.OcrOptions");
            var type = options.GetType();
            type.GetProperty("Preprocess").SetValue(options, preprocess);
            type.GetProperty("LanguageTag").SetValue(options, language);
            type.GetProperty("ReturnWithBoundingBoxes").SetValue(options, true);
            var task = (Task)provider.GetType().GetMethod("RecognizeAsync").Invoke(provider, new[] { bmp, options });
            task.GetAwaiter().GetResult();
            var result = task.GetType().GetProperty("Result").GetValue(task);
            var text = (string)result.GetType().GetProperty("Text").GetValue(result);
            if (text.IndexOf("CAPTURE READY", StringComparison.OrdinalIgnoreCase) < 0)
                throw new InvalidOperationException("Unexpected OCR text for " + width + "x" + height + ": " + text);
            var words = (IEnumerable)result.GetType().GetProperty("Words").GetValue(result);
            foreach (var word in words)
            {
                if (!string.Equals((string)word.GetType().GetProperty("Text").GetValue(word), "CAPTURE", StringComparison.OrdinalIgnoreCase)) continue;
                var bounds = (Rectangle)word.GetType().GetProperty("Bounds").GetValue(word);
                if (Math.Abs(bounds.Left - x) > 12 || Math.Abs(bounds.Top - y) > 18 ||
                    bounds.Width < 80 || bounds.Width > 185 || bounds.Height < 12 || bounds.Height > 43 ||
                    !new Rectangle(0, 0, width, height).Contains(bounds))
                    throw new InvalidOperationException("Word box is not in source coordinates: " + bounds);
                Console.WriteLine("PASS " + width + "x" + height + ", preprocess=" + preprocess + ", CAPTURE bounds=" + bounds);
                return;
            }
            throw new InvalidOperationException("Missing word box");
        }
    }
}