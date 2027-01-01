using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kiritori.Services.Updates;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public sealed class PortableBetaUpdateTests
    {
        private const string Api = "https://api.github.com/repos/mmiyaji/Kiritori-win/releases";
        private const string AssetRoot = "https://github.com/mmiyaji/Kiritori-win/releases/download/";
        private const string Digest = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        private static PortableReleaseVersion VersionOf(string value)
        {
            Assert.True(PortableReleaseVersion.TryParse(value, out var version), value);
            return version;
        }

        [Theory]
        [InlineData("1.8.1-beta.1", "1.8.1-beta.2")]
        [InlineData("1.8.1-beta.2", "1.8.1-beta.10")]
        [InlineData("1.8.1-beta.10", "1.8.1")]
        [InlineData("1.8.1", "1.8.2-beta.1")]
        [InlineData("26.1231.1", "27.0101.1-beta.1")]
        public void Orders_beta_and_stable_semantically(string older, string newer)
        {
            Assert.True(VersionOf(older).CompareTo(VersionOf(newer)) < 0);
            Assert.True(VersionOf(newer).CompareTo(VersionOf(older)) > 0);
        }

        [Theory]
        [InlineData("1.8.1-beta.0")]
        [InlineData("1.8.1-beta.01")]
        [InlineData("1.8.1.0-beta.1")]
        [InlineData("1.8.1-BETA.1")]
        [InlineData("1.8.1-beta.2147483648")]
        [InlineData("1.8.1-beta.1+hash")]
        [InlineData("1.8.1-beta.1\n")]
        [InlineData("65535.1.2")]
        [InlineData("1.2.65536")]
        [InlineData("1.8.1-rc.1")]
        [InlineData("v1.8.1")]
        public void Rejects_unsupported_or_out_of_range_versions(string value)
        {
            Assert.False(PortableReleaseVersion.TryParse(value, out _));
        }

        [Fact]
        public async Task Default_requests_only_stable_latest_and_cannot_select_beta()
        {
            var requests = new List<string>();
            Task<byte[]> Fetch(Uri url, CancellationToken token)
            {
                requests.Add(url.AbsoluteUri);
                return Task.FromResult(Bytes(Release("v1.8.1-beta.2", true)));
            }
            var result = await PortableRelease.CheckAsync(VersionOf("1.8.0"), fetchMetadata: Fetch);
            Assert.Null(result);
            Assert.Equal(new[] { Api + "/latest" }, requests);
        }

        [Fact]
        public async Task Beta_opt_in_selects_highest_valid_release_across_disordered_pages()
        {
            var requests = new List<string>();
            var first = new List<string>
            {
                Release("v1.8.1-beta.10", true),
                Release("v1.8.1", false),
                Release("v9.0.0-beta.1", true, draft: true),
                Release("v9.0.1-beta.1", true, published: false),
                Release("v9.0.2-beta.1", false),
                Release("v9.0.3", true),
                Release("v9.0.4-beta.1", true, digest: "sha256:bad"),
                Release("v9.0.5-beta.1", true, size: 1073741825),
                Release("v9.0.6-beta.1", true, url: "https://example.invalid/Kiritori.exe"),
                Release("v9.0.7-rc.1", true),
                Release("v9.0.8-beta.1", true, duplicate: true),
                "{\"tag_name\":\"v9.0.9-beta.1\",\"published_at\":\"2026-01-01T00:00:00Z\"}",
                "null"
            };
            while (first.Count < 30) first.Add(Release("v1.7.0", false));
            Task<byte[]> Fetch(Uri url, CancellationToken token)
            {
                requests.Add(url.AbsoluteUri);
                var json = requests.Count == 1 ? List(first.ToArray())
                    : List(Release("v1.8.2-beta.2", true), Release("v1.8.2-beta.10", true), Release("v1.8.1", false));
                return Task.FromResult(Bytes(json));
            }
            var result = await PortableRelease.CheckAsync(VersionOf("1.8.0"), true, Fetch);
            Assert.NotNull(result);
            Assert.Equal("1.8.2-beta.10", result.ReleaseVersion.Value);
            Assert.True(result.IsPrerelease);
            Assert.Equal(new Version(1, 8, 2, 0), result.ReleaseVersion.AssemblyVersion);
            Assert.Equal(new[] { Api + "?per_page=30&page=1", Api + "?per_page=30&page=2" }, requests);
        }

        [Fact]
        public void Final_release_wins_same_base_regardless_of_list_order()
        {
            var stable = Release("v1.8.1", false);
            var beta = Release("v1.8.1-beta.99", true);
            foreach (var json in new[] { List(stable, beta), List(beta, stable) })
            using (var stream = new MemoryStream(Bytes(json)))
            {
                var result = PortableRelease.ReadReleaseList(stream, VersionOf("1.8.0"), true, out var count);
                Assert.Equal(2, count);
                Assert.Equal("1.8.1", result.ReleaseVersion.Value);
                Assert.False(result.IsPrerelease);
            }
        }

        [Fact]
        public async Task Opting_out_waits_for_newer_stable_and_allows_same_base_promotion()
        {
            var current = VersionOf("1.8.1-beta.4");
            PortableRelease result = await PortableRelease.CheckAsync(current, false,
                (uri, token) => Task.FromResult(Bytes(Release("v1.8.0", false))));
            Assert.Null(result);
            result = await PortableRelease.CheckAsync(current, false,
                (uri, token) => Task.FromResult(Bytes(Release("v1.8.1", false))));
            Assert.Equal("1.8.1", result.ReleaseVersion.Value);
            Assert.False(result.IsPrerelease);
            result = await PortableRelease.CheckAsync(VersionOf("1.8.1"), true,
                (uri, token) => Task.FromResult(Bytes(List(Release("v1.8.1-beta.99", true)))));
            Assert.Null(result);
        }

        [Fact]
        public void Mixed_assets_select_only_the_bare_portable_executable_and_preserve_CalVer()
        {
            var mixed = Release("v27.0105.1-beta.1", true).Replace("\"assets\":[",
                "\"assets\":[{\"name\":\"Kiritori-27.0105.1.zip\"},{\"name\":\"lang-ja-27.0105.1.zip\"},");
            using (var stream = new MemoryStream(Bytes(List(mixed))))
            {
                var candidate = PortableRelease.ReadReleaseList(stream, VersionOf("26.1231.1"), true, out _);
                Assert.Equal("27.0105.1-beta.1", candidate.ReleaseVersion.Value);
                Assert.Equal(new Version(27, 105, 1, 0), candidate.ReleaseVersion.AssemblyVersion);
                Assert.Equal(Digest.Substring(7), candidate.Sha256);
            }
            using (var stream = new MemoryStream(Bytes(List(Release("v27.0105.1-beta.1", true), Release("v27.105.1-beta.1", true)))))
                Assert.Throws<InvalidDataException>(() => PortableRelease.ReadReleaseList(stream, VersionOf("26.1231.1"), true, out _));
            using (var stream = new MemoryStream(Bytes(List(Release("v27.0105.1-beta.1", true), Release("v27.105.1-beta.1", true), Release("v27.0105.1", false)))))
                Assert.Equal("27.0105.1", PortableRelease.ReadReleaseList(stream, VersionOf("26.1231.1"), true, out _).ReleaseVersion.Value);
        }

        [Fact]
        public async Task Compact_CalVer_does_not_repeat_or_downgrade_a_padded_internal_candidate()
        {
            var paddedBeta = VersionOf("27.0105.1-beta.1");
            var compactBeta = VersionOf("27.105.1-beta.1");
            var paddedStable = VersionOf("27.0105.1");
            var compactStable = VersionOf("27.105.1");
            Assert.Equal(0, paddedBeta.CompareTo(compactBeta));
            Assert.Equal(0, paddedStable.CompareTo(compactStable));
            Assert.Equal(new Version(27, 105, 1, 0), compactStable.AssemblyVersion);
            Assert.Null(await PortableRelease.CheckAsync(paddedBeta, true,
                (uri, token) => Task.FromResult(Bytes(List(Release("v27.105.1-beta.1", true))))));
            Assert.Null(await PortableRelease.CheckAsync(compactBeta, true,
                (uri, token) => Task.FromResult(Bytes(List(Release("v27.0105.1-beta.1", true))))));
            Assert.Null(await PortableRelease.CheckAsync(paddedStable, false,
                (uri, token) => Task.FromResult(Bytes(Release("v27.105.1", false)))));
            Assert.Null(await PortableRelease.CheckAsync(compactStable, true,
                (uri, token) => Task.FromResult(Bytes(List(Release("v27.0105.1-beta.99", true), Release("v27.0105.1", false))))));
            var promoted = await PortableRelease.CheckAsync(paddedBeta, false,
                (uri, token) => Task.FromResult(Bytes(Release("v27.105.1", false))));
            Assert.Equal("27.105.1", promoted.ReleaseVersion.Value);
            using (var stream = new MemoryStream(Bytes(List(Release("v27.0105.1", false), Release("v27.105.1", false)))))
                Assert.Throws<InvalidDataException>(() => PortableRelease.ReadReleaseList(stream, VersionOf("26.1231.1"), true, out _));
        }

        [Fact]
        public async Task Release_scan_has_a_fixed_page_and_metadata_bound()
        {
            var calls = 0;
            var full = Bytes(List(Enumerable.Repeat(Release("v1.7.0", false), 30).ToArray()));
            await Assert.ThrowsAsync<InvalidDataException>(() => PortableRelease.CheckAsync(VersionOf("1.8.0"), true,
                (uri, token) => { calls++; return Task.FromResult(full); }));
            Assert.Equal(10, calls);
            await Assert.ThrowsAsync<InvalidDataException>(() => PortableRelease.CheckAsync(VersionOf("1.8.0"), true,
                (uri, token) => Task.FromResult(new byte[2 * 1024 * 1024 + 1])));
        }

        [Fact]
        public void Beta_and_same_base_final_require_exact_PE_product_identity()
        {
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KiritoriBetaIdentity-" + Guid.NewGuid().ToString("N")));
            try
            {
                var beta1 = EmitVersionedExe(root.FullName, "1.8.1-beta.1");
                var beta2 = EmitVersionedExe(root.FullName, "1.8.1-beta.2");
                var stable = EmitVersionedExe(root.FullName, "1.8.1");
                var wrongFile = EmitVersionedExe(root.FullName, "1.8.1-beta.2", "9.9.9.0");
                var stableResourceBetaManaged = EmitVersionedExe(root.FullName, "1.8.1-beta.2", productVersion: "1.8.1");
                var betaResourceStableManaged = EmitVersionedExe(root.FullName, "1.8.1", productVersion: "1.8.1-beta.2");
                var noMarker = EmitVersionedExe(root.FullName, "1.8.1-beta.2", ready: false);
                var expectedBeta = VersionOf("1.8.1-beta.2");
                var expectedStable = VersionOf("1.8.1");
                Assert.True(expectedBeta.RequiresExactProductVersion(VersionOf("1.8.0")));
                Assert.True(expectedStable.RequiresExactProductVersion(expectedBeta));
                Assert.True(expectedBeta.VerifyFile(beta2, true));
                Assert.True(expectedStable.VerifyFile(stable, true));
                Assert.False(expectedBeta.VerifyFile(noMarker, true));
                Assert.True(expectedBeta.RequiresStartupConfirmation(VersionOf("1.8.0")));
                Assert.True(expectedStable.RequiresStartupConfirmation(expectedBeta));
                Assert.False(expectedStable.RequiresStartupConfirmation(VersionOf("1.8.0")));
                Assert.Throws<InvalidDataException>(() => expectedStable.VerifyFile(stableResourceBetaManaged, true));
                Assert.Throws<InvalidDataException>(() => expectedStable.VerifyFile(stableResourceBetaManaged, false));
                Assert.Throws<InvalidDataException>(() => expectedBeta.VerifyFile(betaResourceStableManaged, true));
                Assert.Throws<InvalidDataException>(() => expectedBeta.VerifyFile(beta1, true));
                Assert.Throws<InvalidDataException>(() => expectedBeta.VerifyFile(stable, true));
                Assert.Throws<InvalidDataException>(() => expectedBeta.VerifyFile(wrongFile, true));
                Assert.Throws<InvalidDataException>(() => expectedStable.VerifyFile(beta2, true));
                Assert.Throws<InvalidDataException>(() => expectedStable.VerifyFile(beta2, false));
                Assert.Throws<InvalidDataException>(() => VersionOf("1.8.2-beta.1").VerifyFile(beta2, true));
                using (var stream = File.OpenRead(stableResourceBetaManaged))
                    Assert.Throws<InvalidDataException>(() => expectedStable.VerifyManagedIdentity(stream, true));
                var calver = EmitVersionedExe(root.FullName, "27.0105.1-beta.1", "27.105.1.0",
                    assemblyVersion: new Version(27, 105, 1, 0));
                Assert.True(VersionOf("27.0105.1-beta.1").VerifyFile(calver, true));
                Assert.Throws<InvalidDataException>(() => VersionOf("27.105.1-beta.1").VerifyFile(calver, true));
            }
            finally { root.Delete(true); }
        }

        [Fact]
        public void Channel_default_and_opt_out_are_persisted_without_other_settings()
        {
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KiritoriBetaPreferences-" + Guid.NewGuid().ToString("N")));
            try
            {
                string path = Path.Combine(root.FullName, "portable-update-channel.txt");
                var prefs = new PortableUpdatePreferences(path);
                Assert.False(prefs.LoadIncludePrereleases());
                File.WriteAllText(path, "BETA");
                Assert.False(prefs.LoadIncludePrereleases());
                File.WriteAllText(path, new string('x', 4096));
                Assert.False(prefs.LoadIncludePrereleases());
                prefs.SaveIncludePrereleases(true);
                Assert.True(new PortableUpdatePreferences(path).LoadIncludePrereleases());
                prefs.SaveIncludePrereleases(false);
                Assert.False(new PortableUpdatePreferences(path).LoadIncludePrereleases());
                Assert.Single(Directory.GetFiles(root.FullName));
            }
            finally { root.Delete(true); }
        }

        [Fact]
        public void Failed_opt_out_cannot_resurrect_beta_when_preferences_reopen()
        {
            bool persisted = true, fail = true;
            int reads = 0;
            var session = new PortableUpdateChannelSession(() => { reads++; return persisted; }, include =>
            {
                if (fail) throw new IOException("write failure");
                persisted = include;
            });
            Assert.True(session.LoadIncludePrereleases());
            Assert.Throws<IOException>(() => session.SaveIncludePrereleases(false));
            Assert.True(persisted);
            Assert.True(session.IsBlocked);
            Assert.False(session.LoadIncludePrereleases());
            Assert.False(session.LoadIncludePrereleases()); // reopen, same process
            Assert.Equal(1, reads);
            fail = false;
            session.SaveIncludePrereleases(false);
            Assert.False(session.IsBlocked);
            Assert.False(session.LoadIncludePrereleases());
            session.SaveIncludePrereleases(true);
            Assert.True(session.LoadIncludePrereleases());
        }

        [Fact]
        public void ModernStableRequiresReadyMarkerAndExactProductVersionAcrossAllChannels()
        {
            var current = VersionOf("27.105.1");
            var next = VersionOf("27.106.1");
            Assert.True(next.RequiresExactProductVersion(current));
            Assert.True(next.RequiresStartupConfirmation(current));
            Assert.True(next.RequiresStartupConfirmation(VersionOf("1.8.0")));
            Assert.True(VersionOf("27.0106.1").RequiresStartupConfirmation(current));
            Assert.False(VersionOf("1.8.1").RequiresStartupConfirmation(VersionOf("1.8.0")));
            var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KiritoriModernIdentity-" + Guid.NewGuid().ToString("N")));
            try
            {
                var assembly = new Version(27, 106, 1, 0);
                var exact = EmitVersionedExe(root.FullName, "27.106.1", "27.106.1.0", assemblyVersion: assembly);
                var noMarker = EmitVersionedExe(root.FullName, "27.106.1", "27.106.1.0", ready: false, assemblyVersion: assembly);
                var alias = EmitVersionedExe(root.FullName, "27.0106.1", "27.106.1.0", assemblyVersion: assembly);
                Assert.True(next.VerifyFile(exact, next.RequiresExactProductVersion(current)));
                Assert.False(next.VerifyFile(noMarker, next.RequiresExactProductVersion(current)));
                Assert.Throws<InvalidDataException>(() => next.VerifyFile(alias, next.RequiresExactProductVersion(current)));
            }
            finally { root.Delete(true); }
        }

        private static string EmitVersionedExe(string root, string informationalVersion, string fileVersion = "1.8.1.0",
            string productVersion = null, bool ready = true, Version assemblyVersion = null)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
            const string name = "Kiritori.exe";
            var version = new AssemblyName("Kiritori") { Version = assemblyVersion ?? new Version(1, 8, 1, 0) };
            var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(version, AssemblyBuilderAccess.Save, directory.FullName);
            assembly.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyInformationalVersionAttribute).GetConstructor(new[] { typeof(string) }),
                new object[] { informationalVersion }));
            assembly.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyFileVersionAttribute).GetConstructor(new[] { typeof(string) }),
                new object[] { fileVersion }));
            if (ready) assembly.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyMetadataAttribute).GetConstructor(new[] { typeof(string), typeof(string) }),
                new object[] { "Kiritori.UpdateReady", "1" }));
            if (productVersion == null) assembly.DefineVersionInfoResource();
            else assembly.DefineVersionInfoResource("Kiritori", productVersion, "Test", "Test", "Test");
            assembly.DefineDynamicModule("Kiritori", name);
            assembly.Save(name);
            var path = Path.Combine(directory.FullName, name);
            Assert.Equal(productVersion ?? informationalVersion, FileVersionInfo.GetVersionInfo(path).ProductVersion);
            Assert.Equal(informationalVersion, PortableExecutableMetadata.Read(path).InformationalVersion);
            return path;
        }

        private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);
        private static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";
        private static string Release(string tag, bool prerelease, bool draft = false, bool published = true,
            string digest = Digest, long size = 3, string url = null, bool duplicate = false)
        {
            var asset = "{\"name\":\"Kiritori.exe\",\"state\":\"uploaded\",\"size\":" + size +
                ",\"browser_download_url\":\"" + (url ?? AssetRoot + tag + "/Kiritori.exe") +
                "\",\"digest\":\"" + digest + "\"}";
            return "{\"tag_name\":\"" + tag + "\",\"draft\":" + (draft ? "true" : "false") +
                ",\"prerelease\":" + (prerelease ? "true" : "false") +
                ",\"published_at\":" + (published ? "\"2026-01-01T00:00:00Z\"" : "null") +
                ",\"assets\":[" + asset + (duplicate ? "," + asset : "") + "]}";
        }
    }
}
