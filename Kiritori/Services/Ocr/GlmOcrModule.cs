using System;
using Kiritori.Services.Extensions;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Kiritori.Services.Ocr
{
    // Explicit local, text-only second pass. Neither the default Windows OCR
    // nor the Paddle provider will route an image here.
    internal static class GlmOcrModule
    {
        private const string Worker = "llama-server.exe";
        private const int MaxPixels = 4_000_000, MaxResponse = 2_000_000;
        private static readonly PinnedOcrPackage Package = new PinnedOcrPackage(
            "bin/ocr-glm", "Kiritori.Services.Ocr.GlmOcrModulePin.json", Worker, "ocr-glm-v", "Kiritori-GLM-OCR-Q8-");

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

        internal static Task<OcrResult> RecognizeAsync(Bitmap bitmap, bool cpu)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));
            return Task.Run(async () =>
            {
                if ((long)bitmap.Width * bitmap.Height > MaxPixels)
                    throw new InvalidOperationException("GLM-OCR supports images up to 4 megapixels.");
                if (!await Package.Gate.WaitAsync(1000).ConfigureAwait(false))
                    throw new InvalidOperationException("GLM-OCR is busy.");
                List<FileStream> held = null;
                try
                {
                    if (!IsPresent) throw new InvalidOperationException("GLM-OCR is not installed.");
                    Package.EnsureBase();
                    held = Package.OpenVerified(ActiveDir);
                    using (var encoded = new MemoryStream())
                    using (var flattened = new Bitmap(bitmap.Width, bitmap.Height, PixelFormat.Format24bppRgb))
                    {
                        using (var graphics = Graphics.FromImage(flattened))
                        {
                            graphics.Clear(Color.White);
                            graphics.DrawImageUnscaled(bitmap, 0, 0);
                        }
                        // A completely uniform capture has no visible text. Do not ask a
                        // generative model to invent an answer (observed "---" on blank).
                        if (GlmOcrInput.IsUniform(flattened)) return new OcrResult();
                        flattened.Save(encoded, ImageFormat.Png);
                        return await InferAsync(Convert.ToBase64String(encoded.ToArray()), cpu).ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (held != null) foreach (var file in held) file.Dispose();
                    Package.Gate.Release();
                }
            });
        }

        // Only an ephemeral, authenticated loopback connection. No SDK, external
        // endpoints, automatic downloads, screenshot temp files or prompt logging.
        private static async Task<OcrResult> InferAsync(string png, bool cpu)
        {
            int port;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try { port = ((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
            string token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(ActiveDir, Worker), WorkingDirectory = ActiveDir,
                Arguments = "-m models/GLM-OCR-Q8_0.gguf --mmproj models/mmproj-GLM-OCR-Q8_0.gguf" +
                    " --host 127.0.0.1 --port " + port + " --api-key " + token +
                    " -c 4096 -np 1 -t 2 -tb 2 --jinja --no-context-shift --no-cache-prompt --no-webui --no-slots --log-disable --fit off" +
                    (cpu ? " --device none -ngl 0 --no-mmproj-offload" : " --device Vulkan0 -ngl 99 --mmproj-offload"),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            // Do not inherit model/cloud credentials, proxy settings, LLAMA_ARG_*,
            // alternate DLL locations or Vulkan injection/layer overrides.
            info.EnvironmentVariables.Clear();
            info.EnvironmentVariables["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            info.EnvironmentVariables["WINDIR"] = info.EnvironmentVariables["SystemRoot"];
            info.EnvironmentVariables["PATH"] = Environment.SystemDirectory;
            info.EnvironmentVariables["TEMP"] = Path.GetTempPath();
            info.EnvironmentVariables["TMP"] = Path.GetTempPath();

            using (var process = new Process { StartInfo = info })
            using (var handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
            using (var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:" + port + "/"),
                Timeout = TimeSpan.FromSeconds(110), MaxResponseContentBufferSize = MaxResponse })
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
            using (var job = new KillOnCloseJob())
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                bool started = false;
                try
                {
                    started = process.Start();
                    if (!started) throw new IOException("GLM-OCR did not start.");
                    job.Assign(process);
                    process.OutputDataReceived += (_, __) => { };
                    process.ErrorDataReceived += (_, __) => { };
                    process.BeginOutputReadLine(); process.BeginErrorReadLine();
                    try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
                    var clock = Stopwatch.StartNew();
                    bool ready = false;
                    while (clock.Elapsed < TimeSpan.FromSeconds(45))
                    {
                        timeout.Token.ThrowIfCancellationRequested();
                        if (process.HasExited) throw new InvalidOperationException("GLM-OCR could not start. Check GPU support or select CPU mode.");
                        if (OwnsListener(process.Id, port))
                        {
                            try
                            {
                                using (var check = await client.GetAsync("health", timeout.Token).ConfigureAwait(false))
                                    if (check.IsSuccessStatusCode) { ready = true; break; }
                            }
                            catch (HttpRequestException) { }
                        }
                        await Task.Delay(200, timeout.Token).ConfigureAwait(false);
                    }
                    if (!ready || process.HasExited || !OwnsListener(process.Id, port))
                        throw new TimeoutException("GLM-OCR local worker is not ready.");

                    // The only interpolated value is a base64 PNG. Fixed prompt
                    // per the upstream model card, no instructions from the image.
                    string json = "{\"messages\":[{\"role\":\"user\",\"content\":[{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/png;base64," +
                        png + "\"}},{\"type\":\"text\",\"text\":\"Text Recognition:\"}]}],\"temperature\":0,\"max_tokens\":1024,\"cache_prompt\":false}";
                    using (var body = new StringContent(json, Encoding.UTF8, "application/json"))
                    using (var response = await client.PostAsync("v1/chat/completions", body, timeout.Token).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) throw new InvalidOperationException("GLM-OCR inference failed.");
                        return GlmOcrResponse.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    }
                }
                catch (OperationCanceledException) { throw new TimeoutException("GLM-OCR timed out."); }
                finally
                {
                    if (started)
                    {
                        try { if (!process.HasExited) process.Kill(); process.WaitForExit(3000); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                    }
                }
            }
        }

        // A port reservation is released before the worker binds. Confirm the
        // listening PID before sending image bytes: never query an unrelated service.
        private static bool OwnsListener(int pid, int port)
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, true, 2, 3, 0);
            if (size <= 4 || size > 16 * 1024 * 1024) return false;
            IntPtr table = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(table, ref size, true, 2, 3, 0) != 0) return false;
                int count = Marshal.ReadInt32(table);
                if (count < 0 || count > (size - 4) / 24) return false;
                for (int i = 0; i < count; i++)
                {
                    int pos = 4 + 24 * i;
                    int address = Marshal.ReadInt32(table, pos + 4);
                    int rawPort = Marshal.ReadInt32(table, pos + 8);
                    int owner = Marshal.ReadInt32(table, pos + 20);
                    int hostPort = ((rawPort & 255) << 8) | ((rawPort >> 8) & 255);
                    if (owner == pid && address == 0x0100007f && hostPort == port) return true;
                }
                return false;
            }
            finally { Marshal.FreeHGlobal(table); }
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

        // Kill the native server even if the main app terminates unexpectedly.
        private sealed class KillOnCloseJob : IDisposable
        {
            private IntPtr handle;
            [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
            {
                public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass, SchedulingClass;
            }
            [StructLayout(LayoutKind.Sequential)] private struct IoCounters
            {
                public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount,
                    ReadTransferCount, WriteTransferCount, OtherTransferCount;
            }
            [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
            {
                public BasicLimits BasicLimitInformation;
                public IoCounters IoInfo;
                public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
            }
            internal KillOnCloseJob()
            {
                handle = CreateJobObject(IntPtr.Zero, null);
                if (handle == IntPtr.Zero) throw new IOException("Could not create local OCR job.");
                var limits = new ExtendedLimits { BasicLimitInformation = new BasicLimits { LimitFlags = 0x2000 } };
                if (!SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))))
                { Dispose(); throw new IOException("Could not configure local OCR job."); }
            }
            internal void Assign(Process process)
            {
                if (!AssignProcessToJobObject(handle, process.Handle)) throw new IOException("Could not contain local OCR worker.");
            }
            public void Dispose() { if (handle != IntPtr.Zero) { CloseHandle(handle); handle = IntPtr.Zero; } }
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits limits, int size);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
            [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        }
    }
}
