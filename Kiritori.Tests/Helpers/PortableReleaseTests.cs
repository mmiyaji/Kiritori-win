using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Kiritori.Services.Updates;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public sealed class PortableReleaseTests
    {
        private const string Tag = "v1.8.0";
        private const string AssetUrl = "https://github.com/mmiyaji/Kiritori-win/releases/download/v1.8.0/Kiritori.exe";
        private const string Digest = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";

        [Fact]
        public void Accepts_newer_stable_portable_release()
        {
            var release = ReadRelease(new Version(1, 7, 0, 0), Asset());

            Assert.Equal(new Version(1, 8, 0), release.Version);
            Assert.Equal(Digest.Substring(7), release.Sha256);
        }

        [Theory]
        [InlineData("1.8")]
        [InlineData("1.8.0.0")]
        [InlineData("1.8.0.1")]
        [InlineData("1.9.0")]
        public void Ignores_same_and_older_release(string current)
        {
            Assert.Null(ReadRelease(new Version(current), string.Empty));
        }

        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void Ignores_drafts_and_prereleases(bool draft, bool prerelease)
        {
            Assert.Null(ReadRelease(new Version(1, 7, 0), Asset(), draft: draft, prerelease: prerelease));
        }

        [Theory]
        [InlineData("v1.8.0-alpha")]
        [InlineData("next")]
        [InlineData("v999999999999.0.0")]
        public void Rejects_invalid_tags(string tag)
        {
            Assert.Throws<InvalidDataException>(() => ReadRelease(new Version(1, 7, 0), Asset(), tag));
        }

        [Theory]
        [InlineData("https://example.com/Kiritori.exe", Digest, 3, "uploaded")]
        [InlineData("http://github.com/mmiyaji/Kiritori-win/releases/download/v1.8.0/Kiritori.exe", Digest, 3, "uploaded")]
        [InlineData("https://github.com/mmiyaji/Kiritori-win/releases/download/v1.7.0/Kiritori.exe", Digest, 3, "uploaded")]
        [InlineData(AssetUrl, "sha256:1234", 3, "uploaded")]
        [InlineData(AssetUrl, Digest, 0, "uploaded")]
        [InlineData(AssetUrl, Digest, 3, "starter")]
        public void Rejects_invalid_asset_metadata(string url, string digest, long size, string state)
        {
            Assert.Throws<InvalidDataException>(() => ReadRelease(new Version(1, 7, 0), Asset(url, digest, size, state)));
        }

        [Fact]
        public void Rejects_missing_and_duplicate_portable_assets()
        {
            Assert.Throws<InvalidDataException>(() => ReadRelease(new Version(1, 7, 0), string.Empty));
            Assert.Throws<InvalidDataException>(() => ReadRelease(new Version(1, 7, 0), Asset() + "," + Asset()));
        }

        [Fact]
        public void Accepts_official_asset_redirect()
        {
            const string url = "https://release-assets.githubusercontent.com/github-production-release-asset/1234/abc?rscd=xyz";
            Assert.Equal(url, PortableRelease.ReadAssetRedirect(url).AbsoluteUri);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("http://release-assets.githubusercontent.com/github-production-release-asset/1234/abc")]
        [InlineData("https://release-assets.githubusercontent.com.example.org/github-production-release-asset/1234/abc")]
        [InlineData("https://release-assets.githubusercontent.com:1234/github-production-release-asset/1234/abc")]
        [InlineData("https://release-assets.githubusercontent.com/elsewhere")]
        public void Rejects_unexpected_redirect(string url)
        {
            Assert.Throws<InvalidDataException>(() => PortableRelease.ReadAssetRedirect(url));
        }

        [Theory]
        [InlineData("abc", true)]
        [InlineData("abcd", false)]
        [InlineData("abb", false)]
        public void Verifies_length_and_sha256(string content, bool valid)
        {
            var release = ReadRelease(new Version(1, 7, 0), Asset());
            using (var file = new MemoryStream(Encoding.UTF8.GetBytes(content)))
            {
                if (valid)
                    release.VerifyContents(file);
                else
                    Assert.Throws<InvalidDataException>(() => release.VerifyContents(file));
            }
        }

        [Fact]
        public void Verifies_managed_assembly_identity_and_version()
        {
            var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "KiritoriReleaseTests-" + Guid.NewGuid()));
            try
            {
                const string fileName = "Kiritori.exe";
                var identity = new AssemblyName("Kiritori") { Version = new Version(1, 8, 0, 0) };
                var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(identity, AssemblyBuilderAccess.Save, directory.FullName);
                assembly.DefineDynamicModule("Kiritori", fileName);
                assembly.Save(fileName);
                var path = Path.Combine(directory.FullName, fileName);

                PortableRelease.VerifyAssembly(path, new Version(1, 8, 0));
                Assert.Throws<InvalidDataException>(() => PortableRelease.VerifyAssembly(path, new Version(1, 9, 0)));
                Assert.Throws<InvalidDataException>(() =>
                    PortableRelease.VerifyAssembly(typeof(PortableReleaseTests).Assembly.Location, typeof(PortableReleaseTests).Assembly.GetName().Version));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static PortableRelease ReadRelease(Version current, string assets, string tag = Tag, bool draft = false, bool prerelease = false)
        {
            var json = "{\"tag_name\":\"" + tag + "\",\"draft\":" + (draft ? "true" : "false")
                + ",\"prerelease\":" + (prerelease ? "true" : "false") + ",\"published_at\":\"2026-01-01T00:00:00Z\",\"assets\":[" + assets + "]}";
            using (var jsonStream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return PortableRelease.ReadMetadata(jsonStream, current);
        }

        private static string Asset(string url = AssetUrl, string digest = Digest, long size = 3, string state = "uploaded")
        {
            return "{\"name\":\"Kiritori.exe\",\"state\":\"" + state + "\",\"size\":" + size
                + ",\"browser_download_url\":\"" + url + "\",\"digest\":\"" + digest + "\"}";
        }
    }
}
