using System.Text;
using System.Text.Json;
using RapidOcrNet;
using SkiaSharp;

internal static class Program
{
    private const int MaxPixels = 16_000_000, MaxInput = 70_000_000;
    private sealed record OcrLine(string text, int left, int top, int right, int bottom);


    public static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] != "--stdin-v1") return 2;
        try
        {
            // No paths/URLs from the host. Only a bounded PNG on the private pipe.
            using var input = Console.OpenStandardInput();
            using var memory = new MemoryStream();
            byte[] bytes = new byte[8192];
            int n;
            while ((n = input.Read(bytes, 0, bytes.Length)) > 0)
            {
                if (memory.Length + n > MaxInput) return 3;
                memory.Write(bytes, 0, n);
            }
            memory.Position = 0;
            using var codec = SKCodec.Create(memory);
            if (codec == null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
                codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                (long)codec.Info.Width * codec.Info.Height > MaxPixels) return 3;
            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap == null) return 3;
            // No downloads, model lookup from PATH, cloud or dynamic dependency load.
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            using var ocr = new RapidOcr();
            using var session = RapidOcr.GetDefaultSessionOptions(2);
            ocr.InitModels(RapidOcrModelSet.PPOCRv6Small with { DetModelPath = "models/v6/PP-OCRv6_det_small.onnx", RecModelPath = "models/v6/PP-OCRv6_rec_small.onnx", KeysPath = "models/v6/ppocrv6_small_dict.txt" }, session);
            var result = ocr.Detect(bitmap, RapidOcrOptions.PPOCRv6 with {
                LimitSideLen = 320, MaxSideLen = 2048
            });
            var lines = result.TextBlocks.Select(block => new OcrLine(
                block.Text, Math.Clamp(block.BoxPoints.Min(p => p.X),0,bitmap.Width),
                Math.Clamp(block.BoxPoints.Min(p => p.Y),0,bitmap.Height),
                Math.Clamp(block.BoxPoints.Max(p => p.X),0,bitmap.Width),
                Math.Clamp(block.BoxPoints.Max(p => p.Y),0,bitmap.Height)
            )).ToArray();
            if (lines.Length > 10000) return 4;
            using var json = new MemoryStream();
            using (var writer = new Utf8JsonWriter(json))
            {
                writer.WriteStartObject();
                writer.WriteNumber("protocol", 1);
                writer.WriteStartArray("lines");
                foreach (var line in lines)
                {
                    writer.WriteStartObject();
                    writer.WriteString("text", line.text);
                    writer.WriteNumber("left", line.left);
                    writer.WriteNumber("top", line.top);
                    writer.WriteNumber("right", line.right);
                    writer.WriteNumber("bottom", line.bottom);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            if (json.Length > 2_000_000) return 4;
            json.Position = 0;
            using var output = Console.OpenStandardOutput();
            json.CopyTo(output);
            return 0;
        }
        catch (Exception ex)
        {
            // Do not disclose OCR input, recognized text, or user paths.
            Console.Error.WriteLine(ex.GetType().Name);
            return 1;
        }
    }
}



