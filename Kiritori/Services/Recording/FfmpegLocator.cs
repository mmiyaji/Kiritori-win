using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Kiritori.Services.Extensions;
using Kiritori.Services.Logging;

namespace Kiritori.Services.Recording
{
    internal static class FfmpegLocator
    {
        public static string Resolve(bool autoInstall = true, IWin32Window owner = null) =>
            Resolve(autoInstall, owner, CancellationToken.None);

        internal static string Resolve(bool autoInstall, IWin32Window owner, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            // Explicit external tool is user-owned; never register/uninstall it as managed.
            var cfgPath = TryNormalize(Properties.Settings.Default.FfmpegPath);
            if (IsExternal(cfgPath) && Probe(cfgPath, null, ct)) return cfgPath;
            if (ExtensionsManager.IsExplicitlyDisabled("ffmpeg")) return null;
            var ext = TryFromExtension(ct);
            if (ext != null) return ext;
            // The managed pinned binary is the default; an external executable is used only
            // when the user explicitly configured its absolute path. Never implicitly run PATH
            // or adjacent binaries, or a retired security pin.
            if (autoInstall && (!ExtensionsManager.IsInstalled("ffmpeg") ||
                ExtensionsManager.RequiresSecurityUpgrade("ffmpeg")) &&
                ExtensionsAuto.TryEnsure("ffmpeg", owner, prompt: true, throwOnDecline: true))
                return TryFromExtension(ct);
            return null;
        }
        private static bool IsExternal(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                string managed = Path.GetFullPath(ExtensionsPaths.Expand("bin/ffmpeg")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return !Path.GetFullPath(path).StartsWith(managed, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
        private static string TryFromExtension(CancellationToken ct)
        {
            var directory = ExtensionsManager.GetInstallDir("ffmpeg");
            ct.ThrowIfCancellationRequested();
            if (directory == null) return null;
            var manifest = ExtensionsManager.ManagedManifest(directory);
            var executable = Path.Combine(directory, "ffmpeg.exe");
            return manifest != null && Probe(executable, manifest, ct) ? executable : null;
        }
        internal static bool Probe(string executable, ExtensionManifest expected, CancellationToken ct)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable) ||
                    !ValidMachine(executable, expected != null)) return false;
                var version = RunProbe(executable, "-hide_banner -version", ct);
                var match = Regex.Match(version, @"(?m)^ffmpeg version ([^\s]+)");
                if (!match.Success || (expected != null && match.Groups[1].Value != expected.UpstreamBuild)) return false;
                if (expected != null && (!version.Contains("--enable-gpl") || !version.Contains("--enable-version3") ||
                    !version.Contains("--enable-libx264"))) return false;
                var encoders = RunProbe(executable, "-hide_banner -encoders", ct);
                foreach (var encoder in expected?.Requires.Encoders ?? new[] { "libx264" })
                    if (!Regex.IsMatch(encoders, @"(?m)^\s*V[^\s]*\s+" + Regex.Escape(encoder) + @"\s")) return false;
                if (expected?.Requires.NetworkDisabled == true)
                {
                    if (!version.Contains("--disable-network") || !version.Contains("--disable-avdevice") ||
                        !ExactListedNames(encoders, @"(?m)^\s*V\S{5}\s+([A-Za-z0-9_]+)\s", expected.Requires.Encoders) ||
                        !ExactListedNames(RunProbe(executable, "-hide_banner -decoders", ct),
                            @"(?m)^\s*V\S{5}\s+([A-Za-z0-9_]+)\s", expected.Requires.Decoders) ||
                        !ExactListedNames(RunProbe(executable, "-hide_banner -demuxers", ct),
                            @"(?m)^\s*D\s+([A-Za-z0-9_]+)\s", expected.Requires.Demuxers) ||
                        !ExactProtocols(RunProbe(executable, "-hide_banner -protocols", ct), expected.Requires.Protocols))
                        return false;
                }
                return true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            catch (Exception ex)
            {
                Log.Debug("FFmpeg capability probe failed: " + ex.GetType().Name, "REC");
                return false;
            }
        }
        private static bool ValidMachine(string path, bool managed)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                if (stream.Length < 64 || reader.ReadUInt16() != 0x5a4d) return false;
                stream.Position = 0x3c;
                int offset = reader.ReadInt32();
                if (offset < 64 || offset > stream.Length - 6) return false;
                stream.Position = offset;
                if (reader.ReadUInt32() != 0x00004550) return false;
                ushort machine = reader.ReadUInt16();
                return managed ? machine == 0x8664 :
                    machine == 0x014c || (Environment.Is64BitOperatingSystem && (machine == 0x8664 || machine == 0xaa64));
            }
        }
        private static string ReadBounded(StreamReader reader)
        {
            var result = new StringBuilder();
            var buf = new char[4096];
            int count;
            while ((count = reader.Read(buf, 0, buf.Length)) > 0)
            {
                if (result.Length + count > 512 * 1024) throw new InvalidDataException("FFmpeg probe output limit.");
                result.Append(buf, 0, count);
            }
            return result.ToString();
        }
        private static string RunProbe(string executable, string arguments, CancellationToken ct)
        {
            using (var p = new Process { StartInfo = new ProcessStartInfo {
                FileName = Path.GetFullPath(executable), WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(executable)),
                Arguments = arguments, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden } })
            {
                if (!p.Start()) throw new IOException("FFmpeg probe could not start.");
                using (ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } }))
                {
                    var stdout = Task.Run(() => ReadBounded(p.StandardOutput));
                    var stderr = Task.Run(() => ReadBounded(p.StandardError));
                    try
                    {
                        if (!p.WaitForExit(5000) || !Task.WaitAll(new Task[] { stdout, stderr }, 1000))
                            throw new TimeoutException("FFmpeg probe timed out.");
                        ct.ThrowIfCancellationRequested();
                        if (p.ExitCode != 0) throw new IOException("FFmpeg probe failed.");
                        return stdout.Result + "\n" + stderr.Result;
                    }
                    finally
                    {
                        try { if (!p.HasExited) { p.Kill(); p.WaitForExit(1000); } } catch { }
                        // Observe late reader failures after process termination.
                        foreach (var task in new[] { stdout, stderr })
                            if (!task.IsCompleted) task.ContinueWith(t => { var ignored = t.Exception; },
                                TaskContinuationOptions.OnlyOnFaulted);
                            else if (task.IsFaulted) { var ignored = task.Exception; }
                    }
                }
            }
        }
        private static bool ExactListedNames(string output, string pattern, IEnumerable<string> expected) =>
            new HashSet<string>(Regex.Matches(output, pattern).Cast<Match>().Select(m => m.Groups[1].Value),
                StringComparer.Ordinal).SetEquals(expected);

        private static bool ExactProtocols(string output, IEnumerable<string> expected)
        {
            var sets = new[] { new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal) };
            int section = -1;
            foreach (string line in output.Split(new[] { (char)13, (char)10 }, StringSplitOptions.RemoveEmptyEntries))
            {
                var value = line.Trim();
                if (value == "Input:") { section = 0; continue; }
                if (value == "Output:") { section = 1; continue; }
                if (section >= 0 && Regex.IsMatch(value, @"^[\w.-]+$")) sets[section].Add(value);
            }
            return sets.All(set => set.SetEquals(expected));
        }
        private static string TryNormalize(string p)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(p)) return null;
                p = p.Replace('/', '\\');
                // Path.IsPathRooted alone permits C:relative and root-relative
                // paths on Windows. Do not let cwd choose a binary.
                bool driveAbsolute = p.Length >= 3 && char.IsLetter(p[0]) && p[1] == ':' && p[2] == '\\';
                bool unc = p.StartsWith(@"\\", StringComparison.Ordinal) && !p.StartsWith(@"\\?\", StringComparison.Ordinal)
                    && !p.StartsWith(@"\\.\", StringComparison.Ordinal);
                return driveAbsolute || unc ? Path.GetFullPath(p) : null;
            }
            catch { return null; }
        }
    }
}
