using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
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
    // Shared pinned ZIP installation and verification for optional OCR engines.
    internal sealed class PinnedOcrPackage
    {
        [DataContract] private sealed class Pin
        {
            [DataMember(Name = "version")] public string Version { get; set; }
            [DataMember(Name = "protocol")] public int Protocol { get; set; }
            [DataMember(Name = "archiveSha256")] public string ArchiveSha { get; set; }
            [DataMember(Name = "archiveSize")] public long ArchiveSize { get; set; }
            [DataMember(Name = "files")] public FilePin[] Files { get; set; }
        }
        [DataContract] private sealed class FilePin
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "sha256")] public string Sha { get; set; }
        }
        private readonly Lazy<Pin> Expected;
        private readonly Lazy<Pin[]> Historical;
        internal readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);
        private readonly string relativeDirectory, executable, releaseTagPrefix, assetPrefix;

        internal PinnedOcrPackage(string relativeDirectory, string resource, string executable, string releaseTagPrefix, string assetPrefix)
        {
            this.relativeDirectory = relativeDirectory;
            this.executable = executable;
            this.releaseTagPrefix = releaseTagPrefix;
            this.assetPrefix = assetPrefix;
            Expected = new Lazy<Pin>(() => ReadPin(resource));
            Historical = new Lazy<Pin[]>(() => Assembly.GetExecutingAssembly().GetManifestResourceNames()
                .Where(name => name.StartsWith(resource + ".History.", StringComparison.Ordinal))
                .Select(ReadPin)
                .Where(pin => !string.Equals(pin.ArchiveSha, Expected.Value.ArchiveSha, StringComparison.OrdinalIgnoreCase) &&
                    OcrModuleVersion.Parse(pin.Version).CompareTo(OcrModuleVersion.Parse(Expected.Value.Version)) < 0)
                .OrderByDescending(pin => OcrModuleVersion.Parse(pin.Version))
                .GroupBy(pin => pin.ArchiveSha, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .ToArray());
        }

        private static Pin ReadPin(string resource)
        {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
            {
                if (source == null) throw new InvalidDataException("OCR module pin unavailable.");
                var pin = (Pin)new DataContractJsonSerializer(typeof(Pin)).ReadObject(source);
                if (pin == null || pin.Protocol != 1 || pin.Files == null || pin.Files.Length == 0 ||
                    pin.ArchiveSize <= 0 || !IsDigest(pin.ArchiveSha) || string.IsNullOrWhiteSpace(pin.Version) ||
                    pin.Files.Any(f => f == null || f.Size <= 0 || !IsDigest(f.Sha) ||
                        string.IsNullOrWhiteSpace(f.Name) || f.Name.Split('/').Any(part => part.Length == 0 || part == "." || part == "..") ||
                        f.Name.IndexOfAny(new[] { '\\', ':' }) >= 0) ||
                    pin.Files.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != pin.Files.Length)
                    throw new InvalidDataException("Unsupported OCR module pin.");
                OcrModuleVersion.Parse(pin.Version);
                return pin;
            }
        }

        private static bool IsDigest(string value) => value != null && value.Length == 64 &&
            value.All(c => c >= '0' && c <= '9' || c >= 'A' && c <= 'F' || c >= 'a' && c <= 'f');

        private string BaseDir => ExtensionsPaths.Expand(relativeDirectory);
        private string DirectoryFor(Pin pin) => PathBoundary.ResolveUnder(BaseDir, pin.ArchiveSha);
        internal string ActiveDir => DirectoryFor(Expected.Value);
        internal string Version => Expected.Value.Version;
        internal long ArchiveSize => Expected.Value.ArchiveSize;
        internal string ArchiveSha => Expected.Value.ArchiveSha;
        internal Uri ReleaseUri
        {
            get
            {
                var uri = new Uri("https://github.com/mmiyaji/Kiritori-win/releases/download/" + releaseTagPrefix + Version + "/" + assetPrefix + OcrModuleVersion.Parse(Version).AssetVersion + "-win-x64.zip");
                if (!ExtensionsManager.IsOfficialReleaseUri(uri)) throw new InvalidDataException("Invalid OCR release pin.");
                return uri;
            }
        }
        internal bool IsPresent
        {
            get { try { EnsurePath(ActiveDir); return File.Exists(Path.Combine(ActiveDir, executable)); } catch { return false; } }
        }

        // Only embedded historical package identities count as a previous
        // version. Checking file existence here is intentionally cheap; hashes
        // are verified before cleanup or any execution, never on UI refresh.
        internal string PreviousVersion
        {
            get
            {
                try
                {
                    var present = Historical.Value.FirstOrDefault(p => { EnsurePath(DirectoryFor(p)); return File.Exists(Path.Combine(DirectoryFor(p), executable)); });
                    return present?.Version;
                }
                catch { return null; }
            }
        }

        private static void VerifyNotLink(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unexpected linked OCR module path.");
        }

        private static void EnsurePath(string path) => PathBoundary.EnsureNoReparseUnder(ExtensionsPaths.Root, path);

        internal void EnsureBase()
        {
            string bin = ExtensionsPaths.Expand("bin");
            EnsurePath(bin);
            EnsurePath(BaseDir);
            Directory.CreateDirectory(bin);
            EnsurePath(bin);
            Directory.CreateDirectory(BaseDir);
            EnsurePath(BaseDir);
        }

        private static string Sha(Stream input, CancellationToken ct)
        {
            using (var hash = SHA256.Create())
            {
                var buffer = new byte[128 * 1024];
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                {
                    ct.ThrowIfCancellationRequested();
                    hash.TransformBlock(buffer, 0, n, buffer, 0);
                }
                ct.ThrowIfCancellationRequested();
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return BitConverter.ToString(hash.Hash).Replace("-", "");
            }
        }

        private static void VerifyStream(Stream source, long size, string digest, CancellationToken ct)
        {
            if (source.Length != size || !string.Equals(Sha(source, ct), digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("OCR module checksum does not match this app version.");
        }

        private static IEnumerable<string> EnumerateFiles(string root)
        {
            VerifyNotLink(root);
            foreach (var file in Directory.GetFiles(root))
            {
                VerifyNotLink(file);
                yield return file;
            }
            foreach (var directory in Directory.GetDirectories(root))
                foreach (var file in EnumerateFiles(directory)) yield return file;
        }

        // Hold read locks on all executable/model assets through recognition.
        internal List<FileStream> OpenVerified(string root, CancellationToken ct = default(CancellationToken))
            => OpenVerifiedPin(root, Expected.Value, ct);

        private static List<FileStream> OpenVerifiedPin(string root, Pin package, CancellationToken ct)
        {
            EnsurePath(root);
            var pins = package.Files;
            var expected = new HashSet<string>(pins.Select(f => PathBoundary.ResolveUnder(root, f.Name)), StringComparer.OrdinalIgnoreCase);
            var actual = new HashSet<string>(EnumerateFiles(root), StringComparer.OrdinalIgnoreCase);
            if (!actual.SetEquals(expected)) throw new InvalidDataException("Unexpected OCR module files.");
            var held = new List<FileStream>();
            try
            {
                foreach (var pin in pins)
                {
                    string path = PathBoundary.ResolveUnder(root, pin.Name);
                    EnsurePath(path);
                    var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    held.Add(stream);
                    VerifyStream(stream, pin.Size, pin.Sha, ct);
                }
                return held;
            }
            catch { foreach (var stream in held) stream.Dispose(); throw; }
        }

        private static void Report(IProgress<ExtensionsManager.DownloadProgress> progress, string phase)
            => progress?.Report(new ExtensionsManager.DownloadProgress { Phase = phase, Percent = -1 });

        internal Task InstallAsync(string package) => Task.Run(async () =>
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try { InstallCore(package, null, CancellationToken.None); }
            finally { Gate.Release(); }
        });

        internal Task<string> DownloadAndInstallAsync(IProgress<ExtensionsManager.DownloadProgress> progress, CancellationToken ct)
            => DownloadAndInstallCoreAsync(progress, ct, (output, reporter, token) =>
            {
                try { ExtensionsManager.DownloadPinnedReleaseAsset(ReleaseUri, ArchiveSize, output, reporter, token, TimeSpan.FromMinutes(90)); }
                catch (WebException ex)
                {
                    bool missing = ex.Response is HttpWebResponse response && response.StatusCode == HttpStatusCode.NotFound;
                    ex.Response?.Dispose();
                    if (missing)
                        throw new IOException(SR.T("OcrEnhanced.DownloadUnavailable", "This package has not been published yet. You can install the verified local ZIP instead."));
                    throw;
                }
            });

        // Test-only source injection exercises the real download staging, exact
        // verifier and activation. No alternate URL is accepted by the app.
        internal Task<string> DownloadAndInstallCoreAsync(IProgress<ExtensionsManager.DownloadProgress> progress, CancellationToken ct,
            Action<Stream, IProgress<ExtensionsManager.DownloadProgress>, CancellationToken> transfer) => Task.Run(async () =>
        {
            await Gate.WaitAsync(ct).ConfigureAwait(false);
            string archive = null;
            bool ownsArchive = false;
            try
            {
                ct.ThrowIfCancellationRequested();
                EnsureBase();
                long required = checked(ArchiveSize + Expected.Value.Files.Sum(f => f.Size));
                if (new DriveInfo(Path.GetPathRoot(BaseDir)).AvailableFreeSpace < required)
                    throw new IOException(SR.T("OcrEnhanced.NotEnoughSpace", "Not enough free space to download and install this module."));
                archive = PathBoundary.ResolveUnder(BaseDir, "download-" + Guid.NewGuid().ToString("N") + ".zip");
                Report(progress, "download");
                EnsurePath(archive);
                using (var output = new FileStream(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsArchive = true;
                    transfer(output, progress, ct);
                    output.Flush(true);
                }
                ct.ThrowIfCancellationRequested();
                InstallCore(archive, progress, ct);
                return ActiveDir;
            }
            finally
            {
                if (ownsArchive && archive != null)
                {
                    try { EnsurePath(archive); VerifyNotLink(archive); File.Delete(archive); }
                    catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { }
                }
                Gate.Release();
            }
        }, ct);

        private void InstallCore(string package, IProgress<ExtensionsManager.DownloadProgress> progress, CancellationToken ct)
        {
            string stage = null;
            string backup = null;
            try
            {
                var pin = Expected.Value;
                ct.ThrowIfCancellationRequested();
                EnsureBase();
                using (var source = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Report(progress, "verify");
                    VerifyStream(source, pin.ArchiveSize, pin.ArchiveSha, ct);
                    Report(progress, "extract");
                    source.Position = 0;
                    stage = PathBoundary.ResolveUnder(BaseDir, "stage-" + Guid.NewGuid().ToString("N"));
                    EnsurePath(stage);
                    Directory.CreateDirectory(stage);
                    EnsurePath(stage);
                    var expected = pin.Files.ToDictionary(f => f.Name, StringComparer.Ordinal);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var zip = new ZipArchive(source, ZipArchiveMode.Read, true))
                    {
                        foreach (var entry in zip.Entries)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!expected.TryGetValue(entry.FullName, out var f) || !seen.Add(entry.FullName) ||
                                entry.Length != f.Size) throw new InvalidDataException("Unexpected OCR archive entry.");
                            string dest = PathBoundary.ResolveUnder(stage, f.Name);
                            EnsurePath(dest);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            EnsurePath(dest);
                            using (var input = entry.Open())
                            using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            {
                                byte[] buffer = new byte[81920]; long written = 0; int n;
                                while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    written += n;
                                    if (written > f.Size) throw new InvalidDataException("OCR archive size exceeded.");
                                    output.Write(buffer, 0, n);
                                }
                                if (written != f.Size) throw new InvalidDataException("OCR archive truncated.");
                            }
                        }
                    }
                    if (seen.Count != expected.Count) throw new InvalidDataException("OCR archive incomplete.");
                    foreach (var file in OpenVerified(stage, ct)) file.Dispose();
                }
                // Cancellation before activation preserves the installed generation.
                Report(progress, "activate");
                ct.ThrowIfCancellationRequested();
                // Publish only fully verified package. Retain old selection if promotion fails.
                EnsurePath(ActiveDir);
                EnsurePath(stage);
                if (Directory.Exists(ActiveDir))
                {
                    VerifyNotLink(ActiveDir);
                    backup = RetiredPath(pin);
                    EnsurePath(backup);
                    Directory.Move(ActiveDir, backup);
                }
                try { Directory.Move(stage, ActiveDir); stage = null; }
                catch
                {
                    if (backup != null && !Directory.Exists(ActiveDir))
                    {
                        EnsurePath(backup);
                        EnsurePath(ActiveDir);
                        Directory.Move(backup, ActiveDir);
                    }
                    throw;
                }
                if (backup != null) RemoveKnownFiles(backup, pin);
                CleanupHistorical();
                RetryRetiredCleanup();
            }
            finally
            {
                if (stage != null) RemoveKnownFiles(stage, Expected.Value);
            }
        }

        // Never remove unexpected files or follow a link. An incomplete or
        // modified retired directory remains quarantined, not executable.
        private string RetiredPath(Pin pin) =>
            PathBoundary.ResolveUnder(BaseDir, "retired-" + pin.ArchiveSha + "-" + Guid.NewGuid().ToString("N"));

        // Explicit successful update/uninstall only. Keep unknown or altered
        // historical directories; they cannot be executed by this release.
        private void CleanupHistorical()
        {
            Pin[] history;
            try { history = Historical.Value; }
            catch (Exception) { return; } // A malformed embedded history never touches old payloads.
            foreach (var pin in history)
            {
                try
                {
                    string old = DirectoryFor(pin);
                    if (!Directory.Exists(old)) continue;
                    EnsurePath(old);
                    foreach (var stream in OpenVerifiedPin(old, pin, CancellationToken.None)) stream.Dispose();
                    var retired = RetiredPath(pin);
                    EnsurePath(retired);
                    Directory.Move(old, retired);
                    RemoveKnownFiles(retired, pin);
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { }
            }
        }

        private void RetryRetiredCleanup()
        {
            try
            {
                EnsurePath(BaseDir);
                foreach (var pin in Historical.Value.Concat(new[] { Expected.Value }))
                {
                    string prefix = "retired-" + pin.ArchiveSha + "-";
                    foreach (var dir in Directory.GetDirectories(BaseDir, prefix + "*", SearchOption.TopDirectoryOnly))
                    {
                        string name = Path.GetFileName(dir);
                        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                            !Guid.TryParseExact(name.Substring(prefix.Length), "N", out _)) continue;
                        RemoveKnownFiles(dir, pin);
                    }
                }
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { } catch (InvalidDataException) { } catch (FormatException) { }
        }

        private static void RemoveKnownFiles(string root, Pin pin)
        {
            try
            {
                EnsurePath(root);
                if (!Directory.Exists(root)) return;
                var files = EnumerateFiles(root).ToArray();
                var allowed = new HashSet<string>(pin.Files.Select(p => PathBoundary.ResolveUnder(root, p.Name)), StringComparer.OrdinalIgnoreCase);
                if (files.Any(file => !allowed.Contains(file))) return; // Preserve unexpected user content.
                foreach (var file in files) { EnsurePath(file); File.Delete(file); }
                foreach (var sub in pin.Files.SelectMany(p => ParentDirectories(p.Name)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(p => p.Length))
                {
                    string path = PathBoundary.ResolveUnder(root, sub);
                    if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
                }
                if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (InvalidDataException) { }
        }

        private static IEnumerable<string> ParentDirectories(string name)
        {
            while (name.Contains("/"))
            {
                name = name.Substring(0, name.LastIndexOf('/'));
                yield return name;
            }
        }

        internal Task UninstallAsync() => Task.Run(async () =>
        {
            await Gate.WaitAsync().ConfigureAwait(false);
            try
            {
                EnsureBase();
                EnsurePath(ActiveDir);
                if (Directory.Exists(ActiveDir))
                {
                    VerifyNotLink(ActiveDir);
                    string retired = RetiredPath(Expected.Value);
                    EnsurePath(retired);
                    Directory.Move(ActiveDir, retired);
                    RemoveKnownFiles(retired, Expected.Value);
                }
                CleanupHistorical();
                RetryRetiredCleanup();
            }
            finally { Gate.Release(); }
        });

    }
}
