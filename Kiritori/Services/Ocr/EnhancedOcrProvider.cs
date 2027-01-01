using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kiritori.Helpers;
using Kiritori.Services.Extensions;

namespace Kiritori.Services.Ocr
{
    // A deliberately selected, offline optional engine. The ordinary Windows
    // OCR path has no native/runtime dependency on this module.
    internal sealed class EnhancedOcrProvider : IOcrProvider
    {
        public string Name => "PaddleOCR";
        public bool IsAvailable() => EnhancedOcrModule.IsPresent;
        public string[] GetSupportedLanguages() => new[] { "ja", "en", "zh-Hans", "zh-Hant" };
        public Task<OcrResult> RecognizeAsync(Bitmap bitmap, OcrOptions options)
            => EnhancedOcrModule.RecognizeAsync(bitmap, options?.ReturnWithBoundingBoxes == true);
    }

    internal static class EnhancedOcrModule
    {
        [DataContract] private sealed class Reply
        {
            [DataMember(Name = "protocol")] public int Protocol { get; set; }
            [DataMember(Name = "lines")] public Line[] Lines { get; set; }
        }
        [DataContract] private sealed class Line
        {
            [DataMember(Name = "text")] public string Text { get; set; }
            [DataMember(Name = "left")] public int Left { get; set; }
            [DataMember(Name = "top")] public int Top { get; set; }
            [DataMember(Name = "right")] public int Right { get; set; }
            [DataMember(Name = "bottom")] public int Bottom { get; set; }
        }

        private const string Worker = "Kiritori.Ocr.Worker.exe";
        private const int MaxPixels = 16_000_000, MaxOutput = 2_000_000;
        private static readonly PinnedOcrPackage Package = new PinnedOcrPackage(
            "bin/ocr-enhanced", "Kiritori.Services.Ocr.OcrModulePin.json", Worker, "ocr-paddle-v", "Kiritori-OCR-PP-OCRv6-Small-");
        private static string ActiveDir => Package.ActiveDir;
        internal static string Version => Package.Version;
        internal static long ArchiveSize => Package.ArchiveSize;
        internal static string PreviousVersion => Package.PreviousVersion;
        internal static string ArchiveSha => Package.ArchiveSha;
        internal static Uri ReleaseUri => Package.ReleaseUri;
        internal static Task<string> DownloadAsync(IProgress<ExtensionsManager.DownloadProgress> progress, CancellationToken ct)
            => Package.DownloadAndInstallAsync(progress, ct);
        internal static bool IsPresent => Package.IsPresent;
        internal static Task InstallAsync(string path) => Package.InstallAsync(path);
        internal static Task UninstallAsync() => Package.UninstallAsync();

        private static string ReadBounded(StreamReader reader, int max)
        {
            var text = new StringBuilder();
            var buffer = new char[4096]; int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (text.Length + read > max) throw new InvalidDataException("OCR output exceeds the limit.");
                text.Append(buffer, 0, read);
            }
            return text.ToString();
        }

        internal static Task<OcrResult> RecognizeAsync(Bitmap bitmap, bool includeBoxes)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            return Task.Run(async () =>
            {
                if ((long)bitmap.Width * bitmap.Height > MaxPixels)
                    throw new InvalidOperationException("Enhanced OCR image exceeds the 16 megapixel limit.");
                if (!await Package.Gate.WaitAsync(1000).ConfigureAwait(false))
                    throw new InvalidOperationException("Enhanced OCR is busy.");
                List<FileStream> held = null;
                try
                {
                    Package.EnsureBase();
                    held = Package.OpenVerified(ActiveDir);
                    using (var encoded = new MemoryStream())
                    {
                        // Compose alpha to white before sending; OCR never sees hidden RGB.
                        using (var flattened = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format24bppRgb))
                        using (var graphics = Graphics.FromImage(flattened))
                        {
                            graphics.Clear(Color.White);
                            graphics.DrawImageUnscaled(bitmap, 0, 0);
                            flattened.Save(encoded, ImageFormat.Png);
                        }
                        encoded.Position = 0;
                        using (var proc = new Process { StartInfo = new ProcessStartInfo {
                            FileName = Path.Combine(ActiveDir, Worker), WorkingDirectory = ActiveDir,
                            Arguments = "--stdin-v1", UseShellExecute = false, CreateNoWindow = true,
                            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
                        } })
                        {
                            // Do not discover native libraries from arbitrary PATH entries.
                            proc.StartInfo.EnvironmentVariables["PATH"] = Environment.SystemDirectory;
                            proc.StartInfo.EnvironmentVariables["OMP_THREAD_LIMIT"] = "2";
                            if (!BinaryProcessInput.Start(proc)) throw new IOException("Enhanced OCR worker could not start.");
                            try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                            var stdout = Task.Run(() => ReadBounded(proc.StandardOutput, MaxOutput));
                            var stderr = Task.Run(() => ReadBounded(proc.StandardError, 4096));
                            var writer = Task.Run(() => {
                                try { encoded.CopyTo(proc.StandardInput.BaseStream); }
                                finally { proc.StandardInput.Close(); }
                            });
                            var jobs = new Task[] { stdout, stderr, writer };
                            try
                            {
                                if (!proc.WaitForExit(30000) || !Task.WaitAll(jobs, 1500))
                                    throw new TimeoutException("Enhanced OCR timed out.");
                                if (proc.ExitCode != 0) throw new InvalidOperationException("Enhanced OCR failed.");
                                return Parse(stdout.Result, bitmap.Size, includeBoxes);
                            }
                            finally
                            {
                                try { if (!proc.HasExited) { proc.Kill(); proc.WaitForExit(2000); } } catch { }
                                foreach (var job in jobs)
                                    if (!job.IsCompleted) _ = job.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                                    else if (job.IsFaulted) { var ignored = job.Exception; }
                            }
                        }
                    }
                }
                finally
                {
                    if (held != null) foreach (var f in held) f.Dispose();
                    Package.Gate.Release();
                }
            });
        }

        internal static OcrResult Parse(string json, Size bounds, bool includeBoxes)
        {
            Reply result;
            using (var source = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                result = (Reply)new DataContractJsonSerializer(typeof(Reply)).ReadObject(source);
            if (result == null || result.Protocol != 1 || result.Lines == null || result.Lines.Length > 10000)
                throw new InvalidDataException("Invalid OCR worker response.");
            var lines = new List<OcrTextLine>();
            foreach (var line in result.Lines)
            {
                if (line == null || string.IsNullOrWhiteSpace(line.Text)) continue;
                if (line.Text.Length > 10000 || line.Text.Any(char.IsControl) ||
                    line.Left < 0 || line.Top < 0 || line.Right > bounds.Width || line.Bottom > bounds.Height ||
                    line.Right <= line.Left || line.Bottom <= line.Top)
                    throw new InvalidDataException("Invalid OCR line.");
                var box = new OcrWordBox { Text = line.Text, Bounds = Rectangle.FromLTRB(line.Left, line.Top, line.Right, line.Bottom) };
                lines.Add(new OcrTextLine(line.Text, new[] { box }));
            }
            // Model emits line polygons, not native word boxes. Do not mislabel them as words.
            return new OcrResult { Text = OcrTextFormatter.Format(lines, null),
                UnformattedText = string.Join("\r\n", lines.Select(l => l.NativeText)),
                LanguageTag = null, Words = null };
        }
    }
}
