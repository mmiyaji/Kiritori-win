using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace Kiritori.Services.Extensions
{
    // Numeric upstream base and an independent package revision. The exact
    // upstream build token is separately pinned (a snapshot isn't a release).
    internal struct ModuleVersion : IComparable<ModuleVersion>
    {
        public Version Upstream { get; }
        public int Revision { get; }
        private ModuleVersion(Version upstream, int revision) { Upstream = upstream; Revision = revision; }
        public static bool TryParse(string value, int revision, out ModuleVersion result)
        {
            result = default(ModuleVersion);
            Version v;
            if (revision < 1 || !Version.TryParse(value, out v) || v.Revision >= 0) return false;
            result = new ModuleVersion(new Version(v.Major, v.Minor, Math.Max(0, v.Build)), revision);
            return true;
        }
        public int CompareTo(ModuleVersion other)
        {
            var cmp = Upstream.CompareTo(other.Upstream);
            return cmp != 0 ? cmp : Revision.CompareTo(other.Revision);
        }
        public override string ToString() => Upstream.ToString(3) + " +package." + Revision;
    }

    [DataContract]
    internal sealed class ExtensionManifest
    {
        [DataMember(Name = "id")] public string Id { get; set; }
        [DataMember(Name = "displayName")] public string DisplayName { get; set; }
        [DataMember(Name = "version")] public string Version { get; set; }
        [DataMember(Name = "upstreamBuild")] public string UpstreamBuild { get; set; }
        [DataMember(Name = "packageRevision")] public int PackageRevision { get; set; }
        [DataMember(Name = "legacyVersion")] public string LegacyVersion { get; set; }
        // Retired pins are retained only to recognize and remove/migrate old state.
        [DataMember(Name = "retired", EmitDefaultValue = false)] public bool Retired { get; set; }
        [DataMember(Name = "kind")] public string Kind { get; set; }
        [DataMember(Name = "license")] public string License { get; set; }
        [DataMember(Name = "download")] public DownloadInfo Download { get; set; }
        [DataMember(Name = "source")] public DownloadInfo Source { get; set; }
        [DataMember(Name = "verification")] public VerificationInfo Verification { get; set; }
        [DataMember(Name = "install")] public InstallInfo Install { get; set; }
        [DataMember(Name = "requires")] public RequiresInfo Requires { get; set; }
        [DataMember(Name = "description")] public string Description { get; set; }
        public static DataContractJsonSerializer Serializer() => new DataContractJsonSerializer(
            typeof(ExtensionManifest), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });
        public ModuleVersion TypedVersion
        {
            get
            {
                if (!ModuleVersion.TryParse(Version, PackageRevision, out var value))
                    throw new InvalidOperationException("Invalid module version.");
                return value;
            }
        }
        public string DisplayVersion => UpstreamBuild + " (package " + PackageRevision + ")";

        [DataContract]
        internal sealed class DownloadInfo
        {
            [DataMember(Name = "url")] public string Url { get; set; }
            [DataMember(Name = "sha256")] public string Sha256 { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
        }
        [DataContract]
        internal sealed class VerificationInfo
        {
            [DataMember(Name = "download")] public DownloadInfo Download { get; set; }
            [DataMember(Name = "fileSha256")] public Dictionary<string, string> FileSha256 { get; set; }
            [DataMember(Name = "fileSizes")] public Dictionary<string, long> FileSizes { get; set; }
        }
        [DataContract]
        internal sealed class InstallInfo
        {
            [DataMember(Name = "targetDir")] public string TargetDir { get; set; }
            [DataMember(Name = "files")] public string[] Files { get; set; }
            [DataMember(Name = "fileSha256")] public Dictionary<string, string> FileSha256 { get; set; }
            [DataMember(Name = "fileSizes")] public Dictionary<string, long> FileSizes { get; set; }
        }
        [DataContract]
        internal sealed class RequiresInfo
        {
            [DataMember(Name = "osMin")] public string OsMin { get; set; }
            [DataMember(Name = "appMin")] public string AppMin { get; set; }
            [DataMember(Name = "architecture")] public string Architecture { get; set; }
            [DataMember(Name = "encoders")] public string[] Encoders { get; set; }
            [DataMember(Name = "networkDisabled", EmitDefaultValue = false)] public bool NetworkDisabled { get; set; }
            [DataMember(Name = "protocols")] public string[] Protocols { get; set; }
            [DataMember(Name = "demuxers")] public string[] Demuxers { get; set; }
            [DataMember(Name = "decoders")] public string[] Decoders { get; set; }
        }
    }
}
