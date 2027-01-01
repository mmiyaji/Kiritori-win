using Kiritori.Services.Extensions;
using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Reflection;

namespace Kiritori.Services.ThirdParty
{
    internal enum OptionalModuleStatus
    {
        None, Offered, Managed, ManagedDisabled, Legacy, External, Unverified
    }

    [DataContract]
    internal sealed class ThirdPartyPackage
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "version")] public string Version { get; set; }
        [DataMember(Name = "licenseRes")] public string LicenseRes { get; set; }
        [DataMember(Name = "noticeRes")] public string NoticeRes { get; set; }
        [DataMember(Name = "copyright")] public string Copyright { get; set; }
    }

    [DataContract]
    internal sealed class ThirdPartyComponent
    {
        [DataMember(Name = "id")] public string Id { get; set; } = string.Empty;
        [DataMember(Name = "name")] public string Name { get; set; } = string.Empty;
        [DataMember(Name = "version")] public string Version { get; set; } = string.Empty;
        [DataMember(Name = "license")] public string License { get; set; } = string.Empty;
        [DataMember(Name = "projectUrl")] public string ProjectUrl { get; set; } = string.Empty;
        [DataMember(Name = "licenseUrl")] public string LicenseUrl { get; set; } = string.Empty;
        [DataMember(Name = "licenseFile")] public string LicenseFile { get; set; } = string.Empty;
        [DataMember(Name = "noticeFile")] public string NoticeFile { get; set; } = string.Empty;
        [DataMember(Name = "licenseRes")] public string LicenseRes { get; set; } = string.Empty;
        [DataMember(Name = "noticeRes")] public string NoticeRes { get; set; } = string.Empty;
        [DataMember(Name = "sourceUrl")] public string SourceUrl { get; set; } = string.Empty;
        [DataMember(Name = "sourceSha256")] public string SourceSha256 { get; set; } = string.Empty;
        [DataMember(Name = "sourceSize")] public long SourceSize { get; set; }
        [DataMember(Name = "packages")] public List<ThirdPartyPackage> Packages { get; set; } = new List<ThirdPartyPackage>();
        [DataMember(Name = "noticeContext")] public string NoticeContext { get; set; }
        [DataMember(Name = "licenseOrigin")] public string LicenseOrigin { get; set; }
        [DataMember(Name = "noticeOrigin")] public string NoticeOrigin { get; set; }

        internal string LicenseText { get; set; } = string.Empty;
        internal string NoticeText { get; set; } = string.Empty;
        internal OptionalModuleStatus ModuleStatus { get; set; }
        internal bool StatusOnly => ModuleStatus == OptionalModuleStatus.External ||
            ModuleStatus == OptionalModuleStatus.Legacy || ModuleStatus == OptionalModuleStatus.Unverified;
        internal bool AdditionalLicenseMissing { get; set; }
        internal bool AdditionalNoticeMissing { get; set; }
        internal bool MissingLicense => !StatusOnly && (string.IsNullOrWhiteSpace(LicenseText) || AdditionalLicenseMissing);
        internal bool MissingNotice => !StatusOnly &&
            (AdditionalNoticeMissing ||
                ((!string.IsNullOrWhiteSpace(NoticeRes) || !string.IsNullOrWhiteSpace(NoticeFile)) &&
                string.IsNullOrWhiteSpace(NoticeText)));
        internal bool CanExport => !StatusOnly && !MissingLicense && !MissingNotice;
    }

    [DataContract]
    internal sealed class ThirdPartyCatalogDto
    {
        [DataMember(Name = "components")]
        public List<ThirdPartyComponent> Components { get; set; } = new List<ThirdPartyComponent>();
    }

    internal static class ThirdPartyCatalog
    {
        public static List<ThirdPartyComponent> LoadFromEmbedded()
        {
            var list = new List<ThirdPartyComponent>();
            try
            {
                var asm = typeof(ThirdPartyCatalog).Assembly;
                var resNames = asm.GetManifestResourceNames();
                var json = ReadEmbeddedText(asm, resNames, "ThirdParty/thirdparty.json");
                var dto = Deserialize<ThirdPartyCatalogDto>(json);
                if (dto?.Components == null) return list;

                foreach (var c in dto.Components)
                {
                    if (c == null) continue;
                    // An explicit resource declaration is authoritative. Do not silently
                    // replace it with another resource if the declared asset is damaged.
                    c.LicenseText = ReadEmbeddedText(asm, resNames,
                        string.IsNullOrEmpty(c.LicenseRes) ? c.LicenseFile : c.LicenseRes);
                    c.NoticeText = ReadEmbeddedText(asm, resNames,
                        string.IsNullOrEmpty(c.NoticeRes) ? c.NoticeFile : c.NoticeRes);
                    AddPackageOverrides(c, asm, resNames);
                    if (string.Equals(c.Id, "ffmpeg", StringComparison.OrdinalIgnoreCase))
                        DescribeOptionalFfmpeg(c);
                    if (c.MissingLicense || c.MissingNotice)
                        Log.Warn("Embedded third-party text unavailable: " + c.Id, "ThirdParty");
                    list.Add(c);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Third-party catalog unavailable: " + ex.GetType().Name, "ThirdParty");
                // A partial catalog must not be represented as a complete list.
                list.Clear();
            }
            return list;
        }

        private static void AddPackageOverrides(ThirdPartyComponent c, Assembly asm, string[] resNames)
        {
            c.AdditionalLicenseMissing = string.IsNullOrWhiteSpace(c.LicenseText);
            c.AdditionalNoticeMissing = (!string.IsNullOrWhiteSpace(c.NoticeRes) || !string.IsNullOrWhiteSpace(c.NoticeFile)) &&
                string.IsNullOrWhiteSpace(c.NoticeText);
            var licenses = new HashSet<string>(StringComparer.Ordinal) { c.LicenseText };
            var notices = new HashSet<string>(StringComparer.Ordinal) { c.NoticeText };
            foreach (var package in c.Packages ?? new List<ThirdPartyPackage>())
            {
                if (package == null) continue;
                if (!string.IsNullOrEmpty(package.LicenseRes))
                {
                    var license = ReadEmbeddedText(asm, resNames, package.LicenseRes);
                    if (string.IsNullOrWhiteSpace(license)) c.AdditionalLicenseMissing = true;
                    else if (licenses.Add(license))
                        c.LicenseText += "\r\n\r\n==== " + package.Id + " " + package.Version + " ====\r\n" + license;
                }
                if (!string.IsNullOrEmpty(package.NoticeRes))
                {
                    var notice = ReadEmbeddedText(asm, resNames, package.NoticeRes);
                    if (string.IsNullOrWhiteSpace(notice)) c.AdditionalNoticeMissing = true;
                    else if (notices.Add(notice))
                        c.NoticeText += "\r\n\r\n==== " + package.Id + " " + package.Version + " ====\r\n" + notice;
                }
            }
        }

        private static void DescribeOptionalFfmpeg(ThirdPartyComponent component)
        {
            // Source attribution is bound to the available authoritative module
            // manifest, never inferred from an external executable or an old index.
            string declaredSource = component.SourceUrl;
            string declaredSha = component.SourceSha256;
            long declaredSize = component.SourceSize;
            component.SourceUrl = component.SourceSha256 = string.Empty;
            component.SourceSize = 0;
            try
            {
                if (HasUnverifiedExternalConfiguration(Properties.Settings.Default.FfmpegPath))
                {
                    DescribeUnverified(component, OptionalModuleStatus.External, string.Empty);
                    return;
                }

                var desired = ExtensionsManager.LoadRepoManifests().FirstOrDefault(m => m.Id == "ffmpeg");
                var state = ExtensionsManager.State;
                state.Items.TryGetValue("ffmpeg", out var item);
                bool registered = item != null && item.Installed;
                if (desired == null)
                {
                    DescribeUnverified(component, OptionalModuleStatus.Unverified, registered ? RegisteredVersion(item) : string.Empty);
                    return;
                }

                if (!registered)
                {
                    component.ModuleStatus = OptionalModuleStatus.Offered;
                }
                else
                {
                    if (item.Version != desired.Version || item.PackageRevision != desired.PackageRevision ||
                        item.UpstreamBuild != desired.UpstreamBuild)
                    {
                        // Do not hash/load a retired binary or show the current
                        // package's source/license as though it belonged to an old one.
                        DescribeUnverified(component, OptionalModuleStatus.Legacy, RegisteredVersion(item));
                        return;
                    }

                    // Verifies the actual selected files against the authoritative
                    // manifest without executing the executable (including disabled installs).
                    var directory = ExtensionsManager.InstalledDirectory("ffmpeg");
                    var afterState = ExtensionsManager.State;
                    afterState.Items.TryGetValue("ffmpeg", out var after);
                    if (directory == null || !SameRegistration(item, after) ||
                        !string.Equals(directory, item.Location, StringComparison.OrdinalIgnoreCase))
                    {
                        DescribeUnverified(component, OptionalModuleStatus.Unverified, RegisteredVersion(item));
                        return;
                    }
                    component.ModuleStatus = item.Enabled ? OptionalModuleStatus.Managed : OptionalModuleStatus.ManagedDisabled;
                }

                component.Version = desired.DisplayVersion;
                if (!string.Equals(component.License, desired.License, StringComparison.Ordinal) ||
                    desired.Source == null ||
                    !string.Equals(declaredSource, desired.Source.Url, StringComparison.Ordinal) ||
                    !string.Equals(declaredSha, desired.Source.Sha256, StringComparison.OrdinalIgnoreCase) ||
                    declaredSize != desired.Source.Size)
                {
                    DescribeUnverified(component, OptionalModuleStatus.Unverified, component.Version);
                    return;
                }
                component.SourceUrl = desired.Source.Url;
                component.SourceSha256 = desired.Source.Sha256;
                component.SourceSize = desired.Source.Size;
            }
            catch (Exception ex)
            {
                Log.Warn("Optional FFmpeg attribution could not be verified: " + ex.GetType().Name, "ThirdParty");
                DescribeUnverified(component, OptionalModuleStatus.Unverified, string.Empty);
            }
        }

        private static bool SameRegistration(ExtensionState.Item first, ExtensionState.Item second) =>
            second != null && second.Installed && first.Version == second.Version &&
            first.PackageRevision == second.PackageRevision && first.UpstreamBuild == second.UpstreamBuild &&
            first.Enabled == second.Enabled && first.Location == second.Location;

        private static string RegisteredVersion(ExtensionState.Item item)
        {
            if (item == null) return string.Empty;
            var version = string.IsNullOrEmpty(item.UpstreamBuild) ? item.Version : item.UpstreamBuild;
            return string.IsNullOrEmpty(version) ? string.Empty : item.PackageRevision > 0
                ? version + " (package " + item.PackageRevision + ")" : version;
        }

        private static bool HasUnverifiedExternalConfiguration(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                path = path.Replace('/', Path.DirectorySeparatorChar);
                var managed = Path.GetFullPath(ExtensionsPaths.Expand("bin/ffmpeg")).TrimEnd(Path.DirectorySeparatorChar) +
                    Path.DirectorySeparatorChar;
                // Non-absolute/otherwise invalid configured paths are unverified,
                // rather than being used to attribute the current managed package.
                bool driveAbsolute = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
                bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) &&
                    !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);
                return !(driveAbsolute || unc) || !Path.GetFullPath(path).StartsWith(managed, StringComparison.OrdinalIgnoreCase);
            }
            catch { return true; }
        }

        private static void DescribeUnverified(ThirdPartyComponent c, OptionalModuleStatus status, string version)
        {
            c.ModuleStatus = status;
            c.Version = version;
            c.License = c.LicenseUrl = c.LicenseText = c.NoticeText = c.SourceUrl = c.SourceSha256 = string.Empty;
            c.SourceSize = 0;
        }

        private static string ReadEmbeddedText(Assembly asm, string[] names, string resourcePath)
        {
            if (string.IsNullOrWhiteSpace(resourcePath)) return string.Empty;
            var suffix = resourcePath.Replace('\\', '/').TrimStart('/').Replace('/', '.');
            var matches = names.Where(n => n.EndsWith("." + suffix, StringComparison.OrdinalIgnoreCase) ||
                n.Equals(suffix, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return string.Empty;
            try
            {
                using (var stream = asm.GetManifestResourceStream(matches[0]))
                {
                    if (stream == null) return string.Empty;
                    using (var reader = new StreamReader(stream, new UTF8Encoding(false, true)))
                        return reader.ReadToEnd();
                }
            }
            catch { return string.Empty; }
        }

        private static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrEmpty(json)) return null;
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return new DataContractJsonSerializer(typeof(T)).ReadObject(stream) as T;
        }
    }
}
