using System;
using System.IO;
using System.Net;
using System.Globalization;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Kiritori.Services.Updates
{
    internal sealed class PortableRelease
    {
        private const string LatestReleaseUrl = "https://api.github.com/repos/mmiyaji/Kiritori-win/releases/latest";
        private const string ReleasesUrl = "https://api.github.com/repos/mmiyaji/Kiritori-win/releases?per_page=30&page=";
        private const string AssetUrlPrefix = "https://github.com/mmiyaji/Kiritori-win/releases/download/";
        private const string AssetName = "Kiritori.exe";
        private const int BufferSize = 81920;
        private const int MaxMetadataBytes = 2 * 1024 * 1024;
        private const int MaxTotalMetadataBytes = 8 * 1024 * 1024;
        private const int PageSize = 30;
        private const int MaxPages = 10;
        private const long MaxAssetBytes = 1024L * 1024 * 1024;

        private readonly Uri _assetUrl;
        private readonly long _assetSize;
        private readonly bool _requireExactProductVersion;
        private readonly bool _requireStartupConfirmation;

        private PortableRelease(PortableReleaseVersion version, PortableReleaseVersion current, Uri assetUrl, long assetSize, string sha256)
        {
            ReleaseVersion = version;
            _assetUrl = assetUrl;
            _assetSize = assetSize;
            Sha256 = sha256;
            _requireExactProductVersion = version.RequiresExactProductVersion(current);
            _requireStartupConfirmation = version.RequiresStartupConfirmation(current);
        }

        internal PortableReleaseVersion ReleaseVersion { get; }
        internal Version Version => ReleaseVersion.BaseVersion;
        internal bool IsPrerelease => ReleaseVersion.IsPrerelease;
        internal string Sha256 { get; }

        internal static async Task<PortableRelease> CheckAsync(PortableReleaseVersion current, bool includePrereleases = false,
            Func<Uri, CancellationToken, Task<byte[]>> fetchMetadata = null)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            var fetch = fetchMetadata ?? FetchMetadataAsync;
            // One deadline across all pages, not a fresh timeout per page.
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                if (!includePrereleases)
                {
                    var bytes = await fetch(new Uri(LatestReleaseUrl), timeout.Token).ConfigureAwait(false);
                    using (var metadata = OpenMetadata(bytes))
                        return ReadMetadata(metadata, current, false);
                }

                var selection = new ReleaseSelection();
                long totalBytes = 0;
                // Always request fixed repository URLs; never follow response links.
                // A full bounded scan is required rather than trusting GitHub's
                // created-at ordering or returning an incomplete "latest" result.
                for (var page = 1; page <= MaxPages; page++)
                {
                    timeout.Token.ThrowIfCancellationRequested();
                    var uri = new Uri(ReleasesUrl + page.ToString(CultureInfo.InvariantCulture));
                    var bytes = await fetch(uri, timeout.Token).ConfigureAwait(false);
                    using (var metadata = OpenMetadata(bytes))
                    {
                        totalBytes += bytes.LongLength;
                        if (totalBytes > MaxTotalMetadataBytes)
                            throw new InvalidDataException("The release list exceeds the update metadata limit.");
                        var candidates = ReadReleasePage(metadata, current, true, out var count);
                        selection.Merge(candidates);
                        if (count > PageSize) throw new InvalidDataException("GitHub returned too many releases.");
                        if (count < PageSize) return selection.GetUnambiguous();
                    }
                }
                throw new InvalidDataException("The release list exceeds the update page limit.");
            }
        }

        private static MemoryStream OpenMetadata(byte[] bytes)
        {
            if (bytes == null || bytes.LongLength > MaxMetadataBytes)
                throw new InvalidDataException("The release metadata exceeds the update limit.");
            return new MemoryStream(bytes, false);
        }

        private static async Task<byte[]> FetchMetadataAsync(Uri url, CancellationToken token)
        {
            var request = CreateRequest(url, "application/vnd.github+json");
            request.Headers["X-GitHub-Api-Version"] = "2022-11-28";
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
            using (var body = RequireOk(response))
            using (var metadata = new MemoryStream())
            {
                if (response.ContentLength > MaxMetadataBytes)
                    throw new InvalidDataException("The release metadata exceeds the update limit.");
                await CopyBoundedAsync(body, metadata, MaxMetadataBytes, token).ConfigureAwait(false);
                return metadata.ToArray();
            }
        }

        internal async Task DownloadAsync(string newFilePath)
        {
            var created = false;
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2)))
                {
                    var request = CreateRequest(_assetUrl, "application/octet-stream");
                    using (timeout.Token.Register(request.Abort))
                    using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    {
                        if (response.StatusCode == HttpStatusCode.Found)
                        {
                            var redirect = CreateRequest(ReadAssetRedirect(response.Headers[HttpResponseHeader.Location]), "application/octet-stream");
                            using (timeout.Token.Register(redirect.Abort))
                            using (var asset = (HttpWebResponse)await redirect.GetResponseAsync().ConfigureAwait(false))
                            {
                                await SaveAsync(asset).ConfigureAwait(false);
                            }
                        }
                        else
                        {
                            await SaveAsync(response).ConfigureAwait(false);
                        }
                    }

                    async Task SaveAsync(HttpWebResponse asset)
                    {
                        using (var body = RequireOk(asset))
                        {
                            if (asset.ContentLength >= 0 && asset.ContentLength != _assetSize)
                                throw new InvalidDataException("The download size does not match the release metadata.");

                            using (var file = new FileStream(newFilePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, BufferSize, true))
                            {
                                created = true;
                                await CopyBoundedAsync(body, file, _assetSize, timeout.Token).ConfigureAwait(false);
                                VerifyContents(file);
                            }
                        }
                    }
                }

                var supportsConfirmation = ReleaseVersion.VerifyFile(newFilePath, _requireExactProductVersion);
                if (_requireStartupConfirmation && !supportsConfirmation)
                    throw new InvalidDataException("The release does not support startup confirmation.");
            }
            catch
            {
                if (created)
                    File.Delete(newFilePath);
                throw;
            }
        }

        internal static PortableRelease ReadMetadata(Stream metadata, Version current)
        {
            return ReadMetadata(metadata, PortableReleaseVersion.LegacyStable(current), false);
        }

        internal static PortableRelease ReadMetadata(Stream metadata, PortableReleaseVersion current, bool includePrereleases)
        {
            var release = (ReleaseInfo)new DataContractJsonSerializer(typeof(ReleaseInfo)).ReadObject(metadata);
            if (release == null) throw new InvalidDataException("GitHub did not return release metadata.");
            return ReadCandidate(release, current, includePrereleases);
        }

        internal static PortableRelease ReadReleaseList(Stream metadata, PortableReleaseVersion current, bool includePrereleases, out int count)
        {
            return ReadReleasePage(metadata, current, includePrereleases, out count).GetUnambiguous();
        }

        private static ReleaseSelection ReadReleasePage(Stream metadata, PortableReleaseVersion current, bool includePrereleases, out int count)
        {
            var releases = (ReleaseInfo[])new DataContractJsonSerializer(typeof(ReleaseInfo[])).ReadObject(metadata);
            if (releases == null) throw new InvalidDataException("GitHub did not return a release list.");
            count = releases.Length;
            var selection = new ReleaseSelection();
            foreach (var release in releases)
            {
                if (release == null) continue;
                // An individual malformed/incomplete release is not eligible.
                // Continue scanning other independently valid releases.
                PortableRelease candidate;
                try { candidate = ReadCandidate(release, current, includePrereleases); }
                catch (InvalidDataException) { continue; }
                selection.Consider(candidate);
            }
            return selection;
        }

        private sealed class ReleaseSelection
        {
            private PortableRelease _best;
            private bool _conflict;

            internal void Consider(PortableRelease candidate, bool conflict = false)
            {
                if (candidate == null) return;
                var comparison = _best == null ? 1 : candidate.ReleaseVersion.CompareTo(_best.ReleaseVersion);
                if (comparison > 0)
                {
                    _best = candidate;
                    _conflict = conflict;
                }
                else if (comparison == 0)
                {
                    // Leading zero date segments are retained, but parallel
                    // aliases or replaced assets for one semantic version
                    // cannot silently select different bytes. Repeated
                    // identical entries from paginated GitHub data are OK.
                    _conflict |= conflict || candidate.ReleaseVersion.Value != _best.ReleaseVersion.Value ||
                        candidate._assetUrl != _best._assetUrl || candidate._assetSize != _best._assetSize ||
                        !string.Equals(candidate.Sha256, _best.Sha256, StringComparison.OrdinalIgnoreCase);
                }
            }

            internal void Merge(ReleaseSelection page) => Consider(page._best, page._conflict);

            internal PortableRelease GetUnambiguous()
            {
                if (_conflict) throw new InvalidDataException("The newest release has conflicting version aliases or assets.");
                return _best;
            }
        }

        private static PortableRelease ReadCandidate(ReleaseInfo release, PortableReleaseVersion current, bool includePrereleases)
        {
            if (!release.Draft.HasValue || !release.Prerelease.HasValue)
                throw new InvalidDataException("GitHub release flags are missing.");
            if (release.Draft.Value || (release.Prerelease.Value && !includePrereleases)) return null;
            if (string.IsNullOrEmpty(release.PublishedAt) || !DateTimeOffset.TryParseExact(release.PublishedAt,
                new[] { "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" },
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
                throw new InvalidDataException("The release is not published.");

            var tag = release.Tag;
            if (tag == null || !tag.StartsWith("v", StringComparison.Ordinal) ||
                !PortableReleaseVersion.TryParse(tag.Substring(1), out var version) ||
                version.IsPrerelease != release.Prerelease.Value)
                throw new InvalidDataException("The release tag or prerelease flag is not a supported version.");
            if (version.CompareTo(current) <= 0) return null;

            var expectedUrl = AssetUrlPrefix + tag + "/" + AssetName;
            ReleaseAsset executable = null;
            foreach (var asset in release.Assets ?? Array.Empty<ReleaseAsset>())
            {
                if (asset?.Name != AssetName) continue;
                if (executable != null)
                    throw new InvalidDataException("The release contains multiple portable executables.");
                executable = asset;
            }

            if (executable == null || executable.State != "uploaded" || executable.Size <= 0 ||
                executable.Size > MaxAssetBytes || executable.Url != expectedUrl || executable.Digest == null ||
                !Regex.IsMatch(executable.Digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("The release does not have valid portable executable metadata.");

            return new PortableRelease(version, current, new Uri(expectedUrl), executable.Size, executable.Digest.Substring(7));
        }

        internal static Uri ReadAssetRedirect(string location)
        {
            if (!Uri.TryCreate(location, UriKind.Absolute, out var url)
                || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0
                || url.Host != "release-assets.githubusercontent.com" || url.Fragment.Length != 0
                || !url.AbsolutePath.StartsWith("/github-production-release-asset/", StringComparison.Ordinal))
                throw new InvalidDataException("GitHub returned an unexpected release asset location.");

            return url;
        }

        internal void VerifyContents(Stream file)
        {
            if (file.Length != _assetSize)
                throw new InvalidDataException("The download size does not match the release metadata.");

            file.Position = 0;
            using (var sha256 = SHA256.Create())
            {
                var hash = BitConverter.ToString(sha256.ComputeHash(file)).Replace("-", string.Empty);
                if (!string.Equals(hash, Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download SHA-256 does not match the release metadata.");
            }
        }

        internal static void VerifyAssembly(string path, Version version)
        {
            PortableReleaseVersion.LegacyStable(version).VerifyFile(path, false);
        }

        private static HttpWebRequest CreateRequest(Uri url, string accept)
        {
            var request = WebRequest.CreateHttp(url);
            request.AllowAutoRedirect = false;
            request.UserAgent = "Kiritori-win";
            request.Accept = accept;
            return request;
        }

        private static Stream RequireOk(HttpWebResponse response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException("GitHub returned HTTP " + (int)response.StatusCode + ".");
            return response.GetResponseStream();
        }

        private static async Task CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken token)
        {
            var buffer = new byte[BufferSize];
            int read;
            while ((read = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
            {
                if (read > limit)
                    throw new InvalidDataException("The response exceeded the expected size.");
                limit -= read;
                await destination.WriteAsync(buffer, 0, read, token).ConfigureAwait(false);
            }
        }

        [DataContract]
        private sealed class ReleaseInfo
        {
            [DataMember(Name = "tag_name")] public string Tag { get; set; }
            [DataMember(Name = "draft")] public bool? Draft { get; set; }
            [DataMember(Name = "prerelease")] public bool? Prerelease { get; set; }
            [DataMember(Name = "published_at")] public string PublishedAt { get; set; }
            [DataMember(Name = "assets")] public ReleaseAsset[] Assets { get; set; }
        }

        [DataContract]
        private sealed class ReleaseAsset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "browser_download_url")] public string Url { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
        }
    }
}
