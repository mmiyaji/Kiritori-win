using Kiritori.Services.Logging;
using Kiritori.Helpers;
using Kiritori.Services.Recording;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kiritori.Services.Extensions
{
    internal static class ExtensionsManager
    {
        private const string ToolId = "ffmpeg";
        private const string OwnerMarker = ".kiritori-managed-module";
        private const long MaximumArchiveBytes = 256L * 1024 * 1024;
        private const long MaximumFileBytes = 384L * 1024 * 1024;
        private static readonly Regex Digest = new Regex("^[A-Fa-f0-9]{64}$", RegexOptions.CultureInvariant);
        private static readonly Regex Generated = new Regex(@"^tool-[0-9]+\.[0-9]+\.[0-9]+-r[0-9]+-[a-f0-9]{32}$", RegexOptions.CultureInvariant);
        private static string ToolRoot => ExtensionsPaths.Expand("bin/ffmpeg");
        internal struct DownloadProgress
        {
            public int Percent;
            public string Stage;
            public string Phase; // Stable identifier; independent of UI language.
            public long BytesReceived;
            public long TotalBytes;
        }

        private static bool IsTool(string id) => string.Equals(id, ToolId, StringComparison.OrdinalIgnoreCase);
        private static bool IsLanguage(string id) => id != null && id.StartsWith("lang_", StringComparison.OrdinalIgnoreCase);
        public static ExtensionState State => ExtensionState.Load();
        public static void InvalidateRepoCache() { } // Only authoritative embedded manifests are read.
        private static List<ExtensionManifest> Catalog()
        {
            // Do not trust stale adjacent, local or parent catalog files after an exe-only update.
            var entries = ExtensionsEmbedded.LoadEmbedded().Where(m => IsTool(m.Id)).ToList();
            foreach (var entry in entries) ValidateManifest(entry);
            if (entries.Select(m => m.TypedVersion.ToString()).Distinct().Count() != entries.Count)
                throw new InvalidDataException("Duplicate authoritative module versions.");
            return entries.OrderByDescending(m => m.TypedVersion).ToList();
        }
        public static IEnumerable<ExtensionManifest> LoadRepoManifests()
        {
            // Include historical approved pins as embedded manifests for previous-version
            // operation, but expose only the latest compatible version in the UI.
            return Catalog().Where(m => !m.Retired && Compatible(m)).Take(1).ToList();
        }
        public static ExtensionManifest LoadManifest(string path)
        {
            using (var fs = File.OpenRead(path)) return (ExtensionManifest)ExtensionManifest.Serializer().ReadObject(fs);
        }
        private static ExtensionManifest SelectOfficial(ExtensionManifest requested)
        {
            if (requested == null || !IsTool(requested.Id) || requested.Kind != "tool") throw new InvalidOperationException("Unknown optional tool.");
            var current = LoadRepoManifests().FirstOrDefault();
            if (current == null || current.Version != requested.Version || current.PackageRevision != requested.PackageRevision ||
                current.UpstreamBuild != requested.UpstreamBuild || current.Download.Sha256 != requested.Download?.Sha256)
                throw new InvalidOperationException("Selected module is no longer the authoritative compatible package.");
            return current; // Never use caller-supplied paths, digest, or URL.
        }
        private static bool SameSet(string[] actual, params string[] expected) =>
            actual != null && actual.Length == expected.Length && new HashSet<string>(actual, StringComparer.Ordinal).SetEquals(expected);

        internal static bool IsOfficialReleaseUri(Uri uri) =>
            uri != null && uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
            string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo) &&
            Regex.IsMatch(uri.AbsolutePath, @"^/mmiyaji/Kiritori-win/releases/download/[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$");

        private static bool IsPinnedReleaseAsset(ExtensionManifest.DownloadInfo asset)
        {
            if (asset == null || asset.Size <= 0 || asset.Size > MaximumArchiveBytes || !Digest.IsMatch(asset.Sha256 ?? "") ||
                !Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.UserInfo))
                return false;
            return IsOfficialReleaseUri(uri);
        }

        private static void ValidateManifest(ExtensionManifest m)
        {
            var v = m.TypedVersion;
            if (!IsTool(m.Id) || m.Kind != "tool" || string.IsNullOrWhiteSpace(m.UpstreamBuild) ||
                !Uri.TryCreate(m.Download?.Url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                !Digest.IsMatch(m.Download.Sha256 ?? "") || m.Download.Size <= 0 || m.Download.Size > MaximumArchiveBytes ||
                m.Install?.TargetDir != "bin/ffmpeg" || m.Install.Files == null || m.Install.Files.Length != 2 ||
                !m.Install.Files.Contains("ffmpeg.exe") || !m.Install.Files.Contains("LICENSE.txt") ||
                m.Install.FileSha256?.Count != 2 || m.Install.FileSizes?.Count != 2 ||
                m.Requires?.Architecture != "x64" || m.Requires.Encoders == null ||
                !m.Requires.Encoders.Contains("libx264") ||
                !Version.TryParse(m.Requires.OsMin, out _) || !Version.TryParse(m.Requires.AppMin, out _))
                throw new InvalidDataException("Invalid embedded module manifest.");
            foreach (var name in m.Install.Files)
                if (!m.Install.FileSha256.TryGetValue(name, out var hash) || !Digest.IsMatch(hash ?? "") ||
                    !m.Install.FileSizes.TryGetValue(name, out var size) || size <= 0 || size > MaximumFileBytes)
                    throw new InvalidDataException("Invalid embedded module file pin.");

            if (!IsPinnedReleaseAsset(m.Download)) throw new InvalidDataException("Unapproved module release origin.");
            if (m.Requires.NetworkDisabled)
            {
                if (m.License != "GPL-3.0-or-later" || !SameSet(m.Requires.Protocols, "file", "pipe") ||
                    !SameSet(m.Requires.Demuxers, "rawvideo") || !SameSet(m.Requires.Decoders, "rawvideo") ||
                    !SameSet(m.Requires.Encoders, "libx264", "gif") ||
                    !IsPinnedReleaseAsset(m.Source) || !IsPinnedReleaseAsset(m.Verification?.Download) ||
                    m.Verification.FileSha256?.Count != 2 || m.Verification.FileSizes?.Count != 2)
                    throw new InvalidDataException("Incomplete recorder-only provenance or capability pin.");
                var release = m.Download.Url.Substring(0, m.Download.Url.LastIndexOf('/') + 1);
                if (!m.Source.Url.StartsWith(release, StringComparison.Ordinal) ||
                    !m.Verification.Download.Url.StartsWith(release, StringComparison.Ordinal))
                    throw new InvalidDataException("Binary, corresponding source and verifier must belong to the same release.");
                foreach (var name in m.Install.Files)
                    if (!m.Verification.FileSha256.TryGetValue(name, out var hash) || !Digest.IsMatch(hash ?? "") ||
                        !m.Verification.FileSizes.TryGetValue(name, out var size) || size <= 0 || size > MaximumFileBytes)
                        throw new InvalidDataException("Invalid diagnostic verifier file pin.");
            }
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OsInfo
        {
            public uint Size, Major, Minor, Build, Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Csd;
        }
        [DllImport("ntdll.dll")] private static extern int RtlGetVersion(ref OsInfo info);
        [StructLayout(LayoutKind.Sequential)]
        private struct SystemInfo
        {
            public ushort Architecture, Reserved;
            public uint PageSize;
            public IntPtr MinimumAddress, MaximumAddress, ProcessorMask;
            public uint ProcessorCount, ProcessorType, AllocationGranularity;
            public ushort ProcessorLevel, ProcessorRevision;
        }
        [DllImport("kernel32.dll")] private static extern void GetNativeSystemInfo(out SystemInfo info);
        internal static bool Compatible(ExtensionManifest m)
        {
            try
            {
                var os = new OsInfo { Size = (uint)Marshal.SizeOf(typeof(OsInfo)) };
                if (RtlGetVersion(ref os) != 0) return false;
                GetNativeSystemInfo(out var native);
                return native.Architecture == 9 && m.Requires.Architecture == "x64" &&
                    new Version((int)os.Major, (int)os.Minor, (int)os.Build) >= Version.Parse(m.Requires.OsMin) &&
                    Assembly.GetExecutingAssembly().GetName().Version >= Version.Parse(m.Requires.AppMin);
            }
            catch { return false; }
        }
        private static bool Match(ExtensionState.Item item, ExtensionManifest m) =>
            item.PackageRevision == m.PackageRevision && item.Version == m.Version && item.UpstreamBuild == m.UpstreamBuild;
        private static bool LegacyMatch(ExtensionState.Item item, ExtensionManifest m) =>
            item.PackageRevision == 0 && !string.IsNullOrEmpty(m.LegacyVersion) && item.Version == m.LegacyVersion;
        private static ExtensionManifest ManifestFor(ExtensionState.Item item) =>
            Catalog().FirstOrDefault(m => Match(item, m) || LegacyMatch(item, m));

        private static void NoReparse(string path)
        {
            var root = Path.GetFullPath(ExtensionsPaths.Root).TrimEnd(Path.DirectorySeparatorChar);
            var full = Path.GetFullPath(path);
            if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) &&
                !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Module path outside root.");
            for (var p = full; p != null; p = Path.GetDirectoryName(p))
            {
                if ((Directory.Exists(p) || File.Exists(p)) &&
                    (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Module reparse paths are not supported.");
                if (p.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
            }
        }
        private static bool IsDirectToolDirectory(string path, ExtensionManifest manifest)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var full = Path.GetFullPath(path);
                if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(ToolRoot), StringComparison.OrdinalIgnoreCase)) return false;
                var name = Path.GetFileName(full);
                if (!Generated.IsMatch(name) && name != manifest?.LegacyVersion) return false;
                NoReparse(full);
                return true;
            }
            catch { return false; }
        }
        private static string LegacyDirectory(ExtensionManifest m) => Path.Combine(ToolRoot, m.LegacyVersion);
        private static string ItemDirectory(ExtensionState.Item item, ExtensionManifest m) =>
            !string.IsNullOrWhiteSpace(item.Location) ? item.Location : LegacyMatch(item, m) ? LegacyDirectory(m) : null;
        private static bool PinnedFiles(string directory, ExtensionManifest m)
        {
            try
            {
                if (!IsDirectToolDirectory(directory, m) || !Directory.Exists(directory)) return false;
                foreach (var file in m.Install.Files)
                {
                    var p = Path.Combine(directory, file);
                    NoReparse(p);
                    if (!File.Exists(p) || new FileInfo(p).Length != m.Install.FileSizes[file] ||
                        !ExtensionsUtil.VerifySha256(p, m.Install.FileSha256[file])) return false;
                }
                return true;
            }
            catch { return false; }
        }
        public static bool IsInstalled(string id)
        {
            if (!IsTool(id)) return false;
            if (!State.Items.TryGetValue(id, out var item) || !item.Installed) return false;
            var manifest = ManifestFor(item);
            return manifest != null && Compatible(manifest) && PinnedFiles(ItemDirectory(item, manifest), manifest);
        }
        public static bool IsEnabled(string id)
        {
            return IsTool(id) && State.Items.TryGetValue(id, out var item) && item.Enabled;
        }
        internal static bool HasManagedSelection() => State.Items.TryGetValue(ToolId, out var item) && item.Installed
            && (item.PackageRevision > 0 || ManifestFor(item) != null);
        internal static bool IsExplicitlyDisabled(string id) =>
            IsTool(id) && State.Items.TryGetValue(id, out var item) && item.Installed && !item.Enabled;
        internal static bool RequiresSecurityUpgrade(string id)
        {
            if (!IsTool(id) || !State.Items.TryGetValue(id, out var item) || !item.Installed) return false;
            return ManifestFor(item)?.Retired == true;
        }

        public static string InstalledVersion(string id)
        {
            if (!IsTool(id) || !State.Items.TryGetValue(id, out var item) || !item.Installed) return null;
            var m = ManifestFor(item);
            return m == null ? item.Version : m.DisplayVersion;
        }
        internal static bool IsUpdate(ExtensionManifest desired)
        {
            if (!State.Items.TryGetValue(ToolId, out var item) || !item.Installed) return true;
            var old = ManifestFor(item);
            return old == null || old.TypedVersion.CompareTo(desired.TypedVersion) < 0;
        }
        internal static bool CanInstall(ExtensionManifest desired)
        {
            try { EnsureNoDowngrade(State, desired); return Compatible(desired); } catch { return false; }
        }
        private static void EnsureNoDowngrade(ExtensionState state, ExtensionManifest desired)
        {
            if (!state.Items.TryGetValue(ToolId, out var item) || !item.Installed) return;
            var known = ManifestFor(item);
            ModuleVersion old;
            if (known != null) old = known.TypedVersion;
            else if (!ModuleVersion.TryParse(item.Version, Math.Max(1, item.PackageRevision), out old))
                return; // old external discovery labels are not managed installations
            if (old.CompareTo(desired.TypedVersion) > 0)
                throw new InvalidOperationException("A newer module is installed; automatic downgrade is not permitted.");
        }
        public static string GetInstallDir(string id) => InstalledDirectory(id, true);
        internal static string InstalledDirectory(string id, bool requireEnabled = false)
        {
            if (!IsTool(id) || !State.Items.TryGetValue(id, out var item) || !item.Installed || (requireEnabled && !item.Enabled)) return null;
            var manifest = ManifestFor(item);
            if (manifest == null || !Compatible(manifest) || (requireEnabled && manifest.Retired)) return null;
            var path = ItemDirectory(item, manifest);
            return PinnedFiles(path, manifest) ? path : null;
        }
        internal static ExtensionManifest ManagedManifest(string directory)
        {
            if (!State.Items.TryGetValue(ToolId, out var item) || !item.Installed || !item.Enabled) return null;
            var manifest = ManifestFor(item);
            return manifest != null && !manifest.Retired && string.Equals(directory, ItemDirectory(item, manifest), StringComparison.OrdinalIgnoreCase)
                ? manifest : null;
        }
        // A named mutex covers separate portable processes sharing a module root.
        // All work inside it is synchronous (mutex ownership is thread-affine).
        private static T Locked<T>(CancellationToken ct, Func<T> action)
        {
            string key;
            using (var sha = SHA256.Create())
                key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(ExtensionsPaths.Root).ToUpperInvariant()))).Replace("-", "");
            using (var mutex = new Mutex(false, @"Local\Kiritori.Extensions." + key))
            {
                bool acquired = false;
                var deadline = DateTime.UtcNow.AddSeconds(5);
                try
                {
                    while (!acquired)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { acquired = mutex.WaitOne(100); }
                        catch (AbandonedMutexException) { acquired = true; }
                        if (!acquired && DateTime.UtcNow >= deadline) throw new IOException("Another module operation is in progress.");
                    }
                    return action();
                }
                finally { if (acquired) mutex.ReleaseMutex(); }
            }
        }
        public static void SetEnabled(string id, bool enabled)
        {
            if (!IsTool(id)) return;
            Locked(CancellationToken.None, () => {
                var state = State;
                if (!state.Items.TryGetValue(id, out var item) || !item.Installed)
                    throw new InvalidOperationException("No managed module installed.");
                item.Enabled = enabled;
                ExtensionState.SaveState(state);
                return true;
            });
        }
        public static void Enable(string id, bool enabled) => SetEnabled(id, enabled);

        public static void RepairStateIfMissing()
        {
            Locked(CancellationToken.None, () => {
                var state = State;
                bool changed = false;
                foreach (var id in state.Items.Keys.Where(IsLanguage).ToArray()) { state.Items.Remove(id); changed = true; }
                // Only migrate the exact old managed pin. Never scan arbitrary directories
                // or treat a PATH executable, disk i18n or partial extraction as installed.
                if (!state.Items.TryGetValue(ToolId, out var item))
                {
                    foreach (var candidate in Catalog())
                    {
                        if (string.IsNullOrEmpty(candidate.LegacyVersion) || !Compatible(candidate)) continue;
                        var path = LegacyDirectory(candidate);
                        if (!PinnedFiles(path, candidate)) continue;
                        state.Items[ToolId] = NewItem(candidate, path, null, true);
                        changed = true; break;
                    }
                }
                else if (item.Installed && item.PackageRevision == 0)
                {
                    var m = ManifestFor(item);
                    if (m != null && Compatible(m) && PinnedFiles(ItemDirectory(item, m), m))
                    {
                        state.Items[ToolId] = NewItem(m, ItemDirectory(item, m), null, item.Enabled);
                        changed = true;
                    }
                    else if (m == null)
                    {
                        // External discovery records from old versions are not an install.
                        state.Items.Remove(ToolId); changed = true;
                    }
                }
                if (changed) ExtensionState.SaveState(state);
                return true;
            });
        }
        private static ExtensionState.Item NewItem(ExtensionManifest m, string path, string previous, bool enabled) =>
            new ExtensionState.Item { Installed = true, Enabled = enabled, Version = m.Version, PackageRevision = m.PackageRevision,
                UpstreamBuild = m.UpstreamBuild, Location = path, PreviousLocation = previous };
        private static bool OwnedGenerated(string path)
        {
            if (!IsDirectToolDirectory(path, null) || !Generated.IsMatch(Path.GetFileName(path))) return false;
            try
            {
                var marker = Path.Combine(path, OwnerMarker);
                NoReparse(marker);
                return File.Exists(marker) && new FileInfo(marker).Length <= 128 &&
                    File.ReadAllText(marker) == Path.GetFileName(path);
            }
            catch { return false; }
        }
        private static bool KnownModuleFilesOnly(string path)
        {
            var allowed = new HashSet<string>(new[] { "ffmpeg.exe", "LICENSE.txt", OwnerMarker }, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                if (!allowed.Contains(Path.GetFileName(entry)) || Directory.Exists(entry)) return false;
                NoReparse(entry);
            }
            return true;
        }
        private static void DeleteKnownModuleDirectory(string path)
        {
            if (!KnownModuleFilesOnly(path)) throw new IOException("Unknown module directory content retained.");
            // The owner marker is the durable evidence for retrying cleanup.
            // Remove it only after all module files are gone; a mapped EXE
            // or antivirus lock must not turn an owned directory into an orphan.
            foreach (var entry in Directory.EnumerateFiles(path).OrderBy(entry =>
                string.Equals(Path.GetFileName(entry), OwnerMarker, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
                File.Delete(entry);
            Directory.Delete(path, false);
        }
        private static void TryDeleteOwnedGenerated(string path)
        {
            if (!OwnedGenerated(path)) return;
            try { DeleteKnownModuleDirectory(path); }
            catch (Exception ex) { Log.Warn("Module old version cleanup deferred: " + ex.GetType().Name, "Extensions"); }
        }
        // Keep the durable active selection and one verified predecessor.
        // Retry older owned generations after an explicit successful install
        // or uninstall, never scan/delete arbitrary external or legacy files.
        private static void PruneOwnedGenerations(ExtensionState state)
        {
            try
            {
                state.Items.TryGetValue(ToolId, out var active);
                if (!Directory.Exists(ToolRoot)) return;
                NoReparse(ToolRoot);
                foreach (var path in Directory.GetDirectories(ToolRoot, "tool-*", SearchOption.TopDirectoryOnly))
                {
                    if (string.Equals(path, active?.Location, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(path, active?.PreviousLocation, StringComparison.OrdinalIgnoreCase)) continue;
                    TryDeleteOwnedGenerated(path);
                }
            }
            catch (Exception ex) { Log.Warn("Module old generation cleanup deferred: " + ex.GetType().Name, "Extensions"); }
        }

        public static void Uninstall(string id)
        {
            if (!IsTool(id)) return;
            Locked(CancellationToken.None, () => {
                var state = State;
                state.Items.TryGetValue(id, out var item);
                var m = item == null ? null : ManifestFor(item);
                var path = m == null ? null : ItemDirectory(item, m);

                // Explicit removal must survive startup repair: retained legacy
                // files are historical evidence, not a new installation.
                // Commit the empty selection before touching any payload. If the
                // index cannot be published, the active generation stays intact.
                state.Items[id] = new ExtensionState.Item { Installed = false, Enabled = false };
                ExtensionState.SaveState(state);

                // Never remove unverified legacy content or user-added files.
                // Cleanup is best-effort after the durable logical removal.
                TryDeleteOwnedGenerated(path);
                if (path != null && m != null && Path.GetFileName(path) == m.LegacyVersion && PinnedFiles(path, m))
                {
                    try { DeleteKnownModuleDirectory(path); }
                    catch (Exception ex) { Log.Warn("Module removal cleanup deferred: " + ex.GetType().Name, "Extensions"); }
                }
                TryDeleteOwnedGenerated(item?.PreviousLocation);
                PruneOwnedGenerations(state);
                return true;
            });
        }

        public static string Install(ExtensionManifest m) => InstallAsync(m, null, CancellationToken.None).GetAwaiter().GetResult();
        public static string InstallWithProgress(ExtensionManifest m, IProgress<int> progress = null) =>
            InstallAsync(m, progress == null ? null : new InlineProgress<DownloadProgress>(p => progress.Report(p.Percent)),
                CancellationToken.None).GetAwaiter().GetResult();
        private sealed class InlineProgress<T> : IProgress<T>
        {
            private readonly Action<T> _report;
            public InlineProgress(Action<T> report) { _report = report; }
            public void Report(T value) => _report(value);
        }
        public static Task<string> InstallAsync(ExtensionManifest request, IProgress<DownloadProgress> progress, CancellationToken ct) =>
            Task.Run(() => Locked(ct, () => InstallCore(SelectOfficial(request), progress, ct, null)), ct);
        // Offline verified archive uses the identical transaction and official pin.
        // Useful for deterministic fault-injection without allowing custom manifests.
        internal static Task<string> InstallPinnedArchiveAsync(ExtensionManifest request, string archive, IProgress<DownloadProgress> progress, CancellationToken ct) =>
            Task.Run(() => Locked(ct, () => InstallCore(SelectOfficial(request), progress, ct, archive)), ct);

        private static string InstallCore(ExtensionManifest m, IProgress<DownloadProgress> progress, CancellationToken ct, string archive)
        {
            var oldState = State;
            EnsureNoDowngrade(oldState, m);
            oldState.Items.TryGetValue(ToolId, out var oldItem);
            ct.ThrowIfCancellationRequested();
            NoReparse(ToolRoot);
            Directory.CreateDirectory(ToolRoot);
            NoReparse(ToolRoot);
            var suffix = Guid.NewGuid().ToString("N");
            var stage = Path.Combine(ToolRoot, ".stage-" + suffix);
            var final = Path.Combine(ToolRoot, "tool-" + m.Version + "-r" + m.PackageRevision + "-" + suffix);
            var zip = Path.Combine(stage, "archive.zip");
            var payload = Path.Combine(stage, "payload");
            bool published = false;
            Directory.CreateDirectory(stage);
            try
            {
                Directory.CreateDirectory(payload);
                progress?.Report(new DownloadProgress { Percent = 0, Phase = "download", Stage = SR.T("Extensions.InstallDialog.Downloading", "Downloading...") });
                using (var output = new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (archive != null)
                        using (var input = File.OpenRead(archive)) CopyBounded(input, output, m.Download.Size, null, ct);
                    else Download(m, output, progress, ct);
                    output.Flush(true);
                }
                ct.ThrowIfCancellationRequested();
                progress?.Report(new DownloadProgress { Percent = 100, Phase = "verify", Stage = SR.T("Extensions.InstallDialog.Verifying", "Verifying...") });
                if (new FileInfo(zip).Length != m.Download.Size || !ExtensionsUtil.VerifySha256(zip, m.Download.Sha256))
                    throw new InvalidDataException("Pinned module archive verification failed.");
                progress?.Report(new DownloadProgress { Percent = -1, Phase = "extract", Stage = SR.T("Extensions.InstallDialog.Extracting", "Extracting...") });
                ExtensionsZip.ExtractVerified(zip, payload, m, ct);
                ct.ThrowIfCancellationRequested();
                if (!FfmpegLocator.Probe(Path.Combine(payload, "ffmpeg.exe"), m, ct))
                    throw new InvalidDataException("Module binary version, architecture or encoders don't match.");
                ct.ThrowIfCancellationRequested();
                File.WriteAllText(Path.Combine(payload, OwnerMarker), Path.GetFileName(final));
                MoveVerifiedPayload(payload, final, ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var oldManifest = oldItem == null ? null : ManifestFor(oldItem);
                    var oldDir = oldManifest == null ? null : ItemDirectory(oldItem, oldManifest);
                    var previous = oldItem != null && oldItem.Installed && oldManifest != null && PinnedFiles(oldDir, oldManifest) ? oldDir : null;
                    var next = oldState.Copy();
                    next.Items[ToolId] = NewItem(m, final, previous, true);
                    progress?.Report(new DownloadProgress { Percent = -1, Phase = "activate", Stage = SR.T("Extensions.InstallDialog.Activating", "Activating...") });
                    ct.ThrowIfCancellationRequested();
                    ExtensionState.SaveState(next);
                    published = true; // Cancellation after commit is not a rollback.
                    if (oldItem?.PreviousLocation != previous) TryDeleteOwnedGenerated(oldItem?.PreviousLocation);
                    if (oldDir != previous) TryDeleteOwnedGenerated(oldDir);
                    PruneOwnedGenerations(next);
                    Log.Info("Extension installed: " + m.DisplayVersion, "Extensions");
                    return final;
                }
                finally
                {
                    if (!published) TryDeleteOwnedGenerated(final);
                }
            }
            finally
            {
                try { Directory.Delete(stage, true); }
                catch (Exception ex) { Log.Warn("Module staging cleanup deferred: " + ex.GetType().Name, "Extensions"); }
            }
        }
        // Windows security scanning can briefly hold an extracted executable after
        // its capability probe exits. Retry only an unpublished, still-present
        // source directory, and never replace or detach an existing generation.
        private static void MoveVerifiedPayload(string payload, string final, CancellationToken ct)
        {
            for (int attempt = 0; ; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                NoReparse(payload);
                NoReparse(Path.GetDirectoryName(final));
                try { Directory.Move(payload, final); return; }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) &&
                    attempt < 5 && Directory.Exists(payload) && !Directory.Exists(final) && !File.Exists(final))
                {
                    if (ct.WaitHandle.WaitOne(100 * (attempt + 1))) ct.ThrowIfCancellationRequested();
                }
            }
        }
        internal static void CopyBounded(Stream source, Stream output, long expected, Action<long> progress, CancellationToken ct)
            => CopyBoundedWithDeadline(source, output, expected, progress, ct, TimeSpan.FromMinutes(3));

        internal static void CopyBoundedWithDeadline(Stream source, Stream output, long expected, Action<long> progress, CancellationToken ct, TimeSpan deadline)
        {
            var buf = new byte[128 * 1024];
            long total = 0;
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (started.Elapsed > deadline) throw new TimeoutException("Module transfer exceeded its deadline.");
                int count = source.Read(buf, 0, buf.Length);
                if (count == 0) break;
                total += count;
                if (total > expected) throw new InvalidDataException("Module stream exceeded declared size.");
                output.Write(buf, 0, count);
                progress?.Invoke(total);
            }
            if (total != expected) throw new InvalidDataException("Module stream size mismatch.");
        }
        private static void Download(ExtensionManifest m, Stream output, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            DownloadPinnedReleaseAsset(new Uri(m.Download.Url), m.Download.Size, output, progress, ct, TimeSpan.FromMinutes(3));
        }

        // Shared authenticated HTTPS transport for embedded, version-pinned GitHub release assets.
        // OCR may be much larger than FFmpeg; permit a longer bounded total transfer.
        internal static void DownloadPinnedReleaseAsset(Uri uri, long size, Stream output,
            IProgress<DownloadProgress> progress, CancellationToken ct, TimeSpan deadline)
        {
            if (!IsOfficialReleaseUri(uri) || size <= 0 || size > 2L * 1024 * 1024 * 1024)
                throw new InvalidDataException("Unapproved module release origin or size.");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int redirect = 0; redirect <= 5; redirect++)
            {
                ct.ThrowIfCancellationRequested();
                if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) ||
                    !new[] { "github.com", "release-assets.githubusercontent.com", "objects.githubusercontent.com", "github-releases.githubusercontent.com" }
                        .Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("Module download redirected outside approved GitHub release hosts.");
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.AllowAutoRedirect = false;
                request.Timeout = 30000;
                request.ReadWriteTimeout = 30000;
                request.UserAgent = "Kiritori module installer";
                try
                {
                    using (ct.Register(request.Abort))
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        var status = (int)response.StatusCode;
                        if (status >= 300 && status < 400)
                        {
                            var location = response.Headers[HttpResponseHeader.Location];
                            if (string.IsNullOrEmpty(location)) throw new InvalidDataException("Invalid module redirect.");
                            uri = new Uri(uri, location); continue;
                        }
                        if (status != 200 || (response.ContentLength >= 0 && response.ContentLength != size))
                            throw new InvalidDataException("Unexpected module download length/status.");
                        var remaining = deadline - clock.Elapsed;
                        if (remaining <= TimeSpan.Zero) throw new TimeoutException("Module transfer exceeded its deadline.");
                        using (var input = response.GetResponseStream())
                        {
                            int lastPercent = -1;
                            var reportClock = System.Diagnostics.Stopwatch.StartNew();
                            CopyBoundedWithDeadline(input, output, size, bytes =>
                            {
                                int percent = (int)(bytes * 100 / size);
                                if (percent == lastPercent && reportClock.ElapsedMilliseconds < 1000) return;
                                lastPercent = percent;
                                reportClock.Restart();
                                progress?.Report(new DownloadProgress { Percent = percent, BytesReceived = bytes, TotalBytes = size,
                                    Phase = "download", Stage = SR.T("Extensions.InstallDialog.Downloading", "Downloading...") });
                            }, ct, remaining);
                        }
                        return;
                    }
                }
                catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
            }
            throw new InvalidDataException("Too many module redirects.");
        }
    }
}
