using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace Kiritori.Services.Extensions
{
    internal static class ExtensionsZip
    {
        // Official tool archives contain a small, exact flat file allowlist.
        // Never extract arbitrary paths or overwrite active files.
        public static void ExtractVerified(string zipPath, string targetDir, ExtensionManifest manifest, CancellationToken ct)
        {
            var expected = new HashSet<string>(manifest.Install.Files, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = entry.FullName;
                    if (!expected.Contains(name) || !seen.Add(name) || entry.Length != manifest.Install.FileSizes[name])
                        throw new InvalidDataException("Unexpected, duplicate or oversized module archive entry.");
                    var destination = Path.Combine(targetDir, name);
                    using (var source = entry.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        ExtensionsManager.CopyBounded(source, output, manifest.Install.FileSizes[name], null, ct);
                    if (!ExtensionsUtil.VerifySha256(destination, manifest.Install.FileSha256[name]))
                        throw new InvalidDataException("Module file SHA256 verification failed.");
                }
            }
            if (seen.Count != expected.Count) throw new InvalidDataException("Missing module archive entry.");
        }
    }
}
