using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Linq;
using System.Text.RegularExpressions;

namespace Kiritori.Services.Updates
{
    // Beta.N and stable may share an AssemblyVersion. The informational
    // version is the release order and the assembly version is the base
    // executable identity. Keep the exact release spelling for verification.
    internal sealed class PortableReleaseVersion : IComparable<PortableReleaseVersion>
    {
        private static readonly Regex Pattern = new Regex(
            @"\A(?<base>[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)(?:-beta\.(?<beta>[1-9][0-9]*))?\z",
            RegexOptions.CultureInvariant);

        internal Version BaseVersion { get; }
        internal string Value { get; }
        internal int? BetaNumber { get; }
        internal bool IsPrerelease => BetaNumber.HasValue;
        internal Version AssemblyVersion => Normalize(BaseVersion);

        private PortableReleaseVersion(Version version, string value, int? beta)
        {
            BaseVersion = version;
            Value = value;
            BetaNumber = beta;
        }

        internal static Version Normalize(Version version)
        {
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));
        }

        internal static bool TryParse(string value, out PortableReleaseVersion result)
        {
            result = null;
            if (string.IsNullOrEmpty(value) || value.Length > 48) return false;
            var match = Pattern.Match(value);
            if (!match.Success || !Version.TryParse(match.Groups["base"].Value, out var version)) return false;
            var normalized = Normalize(version);
            // C# assembly metadata components are UInt16 values; 65535 is reserved.
            if (normalized.Major > 65534 || normalized.Minor > 65534 ||
                normalized.Build > 65534 || normalized.Revision > 65534) return false;
            int? beta = null;
            if (match.Groups["beta"].Success)
            {
                // New Beta tags have exactly three numeric base components.
                if (version.Revision >= 0 || !int.TryParse(match.Groups["beta"].Value,
                    NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return false;
                beta = number;
            }
            result = new PortableReleaseVersion(version, value, beta);
            return true;
        }

        internal static PortableReleaseVersion LegacyStable(Version version)
        {
            var normalized = Normalize(version);
            if (!TryParse(version.Build >= 0 ? version.ToString() : normalized.ToString(3), out var result))
                throw new InvalidDataException("Unsupported current assembly version.");
            return result;
        }

        internal static PortableReleaseVersion FromAssembly(Assembly assembly)
        {
            var numeric = Normalize(assembly.GetName().Version);
            var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (info == null || string.IsNullOrEmpty(info.InformationalVersion)) return LegacyStable(numeric);
            if (!TryParse(info.InformationalVersion, out var result) || result.AssemblyVersion != numeric)
                throw new InvalidDataException("The installed application's informational version does not match its assembly.");
            return result;
        }

        public int CompareTo(PortableReleaseVersion other)
        {
            if (other == null) return 1;
            var comparison = AssemblyVersion.CompareTo(other.AssemblyVersion);
            if (comparison != 0) return comparison;
            if (IsPrerelease != other.IsPrerelease) return IsPrerelease ? -1 : 1;
            return IsPrerelease ? BetaNumber.Value.CompareTo(other.BetaNumber.Value) : 0;
        }

        // New compact/padded YY.MMDD.MICRO releases always carry the
        // readiness protocol and exact product identity. Legacy 1.x versions
        // remain compatible when they predate those metadata attributes.
        private bool IsCalendarRelease
        {
            get
            {
                if (Value.IndexOf('.') != 2 || BaseVersion.Major > 99 ||
                    BaseVersion.Minor < 101 || BaseVersion.Minor > 1231 || BaseVersion.Build < 1) return false;
                int month = BaseVersion.Minor / 100, day = BaseVersion.Minor % 100;
                return month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(2000 + BaseVersion.Major, month);
            }
        }

        internal bool RequiresExactProductVersion(PortableReleaseVersion current)
        {
            // Equal-base upgrades (beta.N to beta.N+1 or final) must
            // never use the numeric assembly version as a substitute.
            return IsCalendarRelease || IsPrerelease || (current != null && AssemblyVersion == current.AssemblyVersion);
        }

        internal bool RequiresStartupConfirmation(PortableReleaseVersion current)
        {
            return IsCalendarRelease || IsPrerelease || (current != null && current.IsPrerelease);
        }

        // Read both managed and native identity without loading the EXE.
        // On a staged/new download, hold a read handle that denies writes
        // and deletion while FileVersionInfo resolves the same path.
        internal bool VerifyFile(string path, bool requireExactProductVersion)
        {
            using (var locked = File.OpenRead(path))
                return VerifyLockedFile(path, locked, requireExactProductVersion);
        }

        private bool RequiresExactMetadata(PortableExecutableMetadata metadata, bool requireExactProductVersion)
        {
            // Modern three-part releases built with the readiness protocol
            // carry both exact informational identities. Old stable numeric
            // aliases/no-marker packages retain their legacy compatibility.
            return IsCalendarRelease || IsPrerelease || requireExactProductVersion ||
                (metadata.SupportsStartupConfirmation && BaseVersion.Revision < 0);
        }

        internal bool VerifyLockedFile(string path, FileStream locked, bool requireExactProductVersion)
        {
            if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(locked.Name), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The locked executable path does not match.");
            var metadata = VerifyManagedIdentity(locked, requireExactProductVersion);
            var exact = RequiresExactMetadata(metadata, requireExactProductVersion);
            var file = FileVersionInfo.GetVersionInfo(path);
            var productVersion = file.ProductVersion;
            if (exact || !string.IsNullOrEmpty(file.FileVersion))
            {
                if (string.IsNullOrEmpty(file.FileVersion) || new Version(file.FileMajorPart, file.FileMinorPart,
                    file.FileBuildPart, file.FilePrivatePart) != AssemblyVersion)
                    throw new InvalidDataException("The executable file version does not match the release.");
            }
            if (exact)
            {
                if (!string.Equals(productVersion, Value, StringComparison.Ordinal))
                    throw new InvalidDataException("The executable product version does not match the release.");
            }
            else VerifyLegacyStableText(productVersion);
            return metadata.SupportsStartupConfirmation;
        }

        internal PortableExecutableMetadata VerifyManagedIdentity(Stream locked, bool requireExactProductVersion)
        {
            var metadata = PortableExecutableMetadata.Read(locked);
            if (metadata.AssemblyName != "Kiritori" || Normalize(metadata.AssemblyVersion) != AssemblyVersion)
                throw new InvalidDataException("The executable identity or assembly version does not match the release.");
            if (RequiresExactMetadata(metadata, requireExactProductVersion))
            {
                if (!string.Equals(metadata.InformationalVersion, Value, StringComparison.Ordinal))
                    throw new InvalidDataException("The executable informational version does not match the release.");
            }
            else VerifyLegacyStableText(metadata.InformationalVersion);
            return metadata;
        }

        private void VerifyLegacyStableText(string text)
        {
            // Older stable EXEs may have no resource/managed attribute or a
            // four-part numeric value. A beta can never take this fallback.
            if (string.IsNullOrEmpty(text)) return;
            if (!TryParse(text, out var actual) || actual.IsPrerelease || actual.CompareTo(this) != 0)
                throw new InvalidDataException("The executable product or informational version does not match the release.");
        }

        public override string ToString() => Value;
    }

    internal sealed class PortableExecutableMetadata
    {
        internal string AssemblyName { get; private set; }
        internal Version AssemblyVersion { get; private set; }
        internal string InformationalVersion { get; private set; }
        internal bool SupportsStartupConfirmation { get; private set; }

        internal static PortableExecutableMetadata Read(string path)
        {
            using (var stream = File.OpenRead(path)) return Read(stream);
        }

        internal static PortableExecutableMetadata Read(Stream stream)
        {
            var result = new PortableExecutableMetadata();
            var informationalSeen = false;
            var readySeen = false;
            stream.Position = 0;
            using (var pe = new PEReader(stream, PEStreamOptions.PrefetchMetadata | PEStreamOptions.LeaveOpen))
            {
                if (!pe.HasMetadata) throw new InvalidDataException("The executable has no managed metadata.");
                var reader = pe.GetMetadataReader();
                if (!reader.IsAssembly) throw new InvalidDataException("The executable has no assembly manifest.");
                var definition = reader.GetAssemblyDefinition();
                result.AssemblyName = reader.GetString(definition.Name);
                result.AssemblyVersion = definition.Version;
                foreach (var handle in definition.GetCustomAttributes())
                {
                    var attribute = reader.GetCustomAttribute(handle);
                    if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                    var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                    if (constructor.Parent.Kind != HandleKind.TypeReference ||
                        reader.GetString(constructor.Name) != ".ctor") continue;
                    var type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
                    if (reader.GetString(type.Namespace) != "System.Reflection" || !IsFrameworkType(reader, type)) continue;

                    var name = reader.GetString(type.Name);
                    if (name == "AssemblyInformationalVersionAttribute")
                    {
                        if (informationalSeen) throw new InvalidDataException("Duplicate informational version attribute.");
                        informationalSeen = true;
                        var values = ReadStrings(reader, constructor, attribute, 1);
                        if (string.IsNullOrEmpty(values[0])) throw new InvalidDataException("Empty informational version attribute.");
                        result.InformationalVersion = values[0];
                    }
                    else if (name == "AssemblyMetadataAttribute")
                    {
                        var values = ReadStrings(reader, constructor, attribute, 2);
                        if (values[0] != "Kiritori.UpdateReady") continue;
                        if (readySeen) throw new InvalidDataException("Duplicate update readiness marker.");
                        readySeen = true;
                        result.SupportsStartupConfirmation = values[1] == "1";
                    }
                }
            }
            return result;
        }

        private static bool IsFrameworkType(MetadataReader reader, TypeReference type)
        {
            // The real attributes are in the .NET Framework core assembly
            // (or the framework's strongly named System.Runtime facade).
            // A same-named attribute defined in the downloaded EXE is not
            // evidence of the informational version or readiness protocol.
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference) return false;
            var reference = reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
            var name = reader.GetString(reference.Name);
            var token = BitConverter.ToString(reader.GetBlobBytes(reference.PublicKeyOrToken)).Replace("-", "");
            return (name == "mscorlib" && token == "B77A5C561934E089") ||
                   (name == "System.Runtime" && token == "B03F5F7F11D50A3A");
        }

        private static string[] ReadStrings(MetadataReader reader, MemberReference constructor, CustomAttribute attribute, int count)
        {
            // ECMA-335 instance .ctor, count string args, void return.
            var signature = count == 1 ? new byte[] { 0x20, 0x01, 0x01, 0x0e }
                                       : new byte[] { 0x20, 0x02, 0x01, 0x0e, 0x0e };
            if (!reader.GetBlobBytes(constructor.Signature).SequenceEqual(signature))
                throw new InvalidDataException("Invalid version attribute constructor.");
            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.ReadUInt16() != 1) throw new InvalidDataException("Invalid version attribute blob.");
            var values = new string[count];
            for (var i = 0; i < count; i++) values[i] = blob.ReadSerializedString();
            if (blob.ReadUInt16() != 0 || blob.RemainingBytes != 0)
                throw new InvalidDataException("Unexpected version attribute data.");
            return values;
        }
    }
}
