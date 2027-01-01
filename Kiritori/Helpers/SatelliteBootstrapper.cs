using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Resources;

namespace Kiritori.Helpers
{
    // EN and JA are part of the application, not optional extensions. Read
    // the JA resource set from this exact EXE's embedded satellite: never
    // consult an old cache, sidecar DLL, or extension installation.
    internal static class SatelliteBootstrapper
    {
        private const string JapaneseSatellite = "Kiritori.i18n.ja.Kiritori.resources.dll";
        private const string JapaneseStrings = "Kiritori.Properties.Strings.ja.resources";
        private static readonly Lazy<Dictionary<string, string>> Japanese =
            new Lazy<Dictionary<string, string>>(LoadJapanese);

        internal static void Init()
        {
            // Validate before exposing the built-in JA option. Resource
            // failures must not prevent startup with English.
            Properties.Resources.Culture = CultureInfo.InvariantCulture;
            var ignored = Japanese.Value;
        }

        internal static bool JapaneseAvailable => Japanese.Value != null;

        internal static CultureInfo EffectiveCulture(string culture)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(culture) &&
                    CultureInfo.GetCultureInfo(culture).TwoLetterISOLanguageName == "ja" &&
                    JapaneseAvailable)
                    return CultureInfo.GetCultureInfo("ja");
            }
            catch (CultureNotFoundException) { }
            return CultureInfo.GetCultureInfo("en");
        }

        internal static string GetString(string key, CultureInfo culture)
        {
            if (culture.TwoLetterISOLanguageName == "ja")
            {
                var strings = Japanese.Value;
                if (strings != null && strings.TryGetValue(key, out var localized))
                    return localized;
            }
            // Invariant is intentional: do not let ResourceManager probe
            // external satellites (including on a Japanese Windows install).
            return Properties.Strings.ResourceManager.GetString(key, CultureInfo.InvariantCulture);
        }

        private static Dictionary<string, string> LoadJapanese()
        {
            try
            {
                var main = typeof(SatelliteBootstrapper).Assembly;
                using (var embedded = main.GetManifestResourceStream(JapaneseSatellite))
                {
                    if (embedded == null) throw new InvalidDataException("Embedded Japanese satellite is missing.");
                    return ReadJapanese(embedded, main.GetName().Version);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Embedded Japanese resources are unavailable; using English. " + ex.Message, "Localization");
                return null;
            }
        }

        internal static Dictionary<string, string> ReadJapanese(Stream satellite, Version expectedVersion)
        {
            // Parse trusted, embedded PE resource data without loading the
            // satellite as executable code or allowing CLR identity binding
            // to substitute a file with the same name/version.
            using (var pe = new PEReader(satellite, PEStreamOptions.LeaveOpen))
            {
                if (!pe.HasMetadata) throw new InvalidDataException("Japanese satellite has no metadata.");
                var metadata = pe.GetMetadataReader();
                if (!metadata.IsAssembly || metadata.MethodDefinitions.Count != 0)
                    throw new InvalidDataException("Japanese satellite is not a resource-only assembly.");
                var identity = metadata.GetAssemblyDefinition();
                if (metadata.GetString(identity.Name) != "Kiritori.resources" ||
                    identity.Version != expectedVersion || metadata.GetString(identity.Culture) != "ja")
                    throw new InvalidDataException("Japanese satellite identity does not match the application.");

                var directory = pe.PEHeaders.CorHeader.ResourcesDirectory;
                if (directory.Size <= 0) throw new InvalidDataException("Japanese resource data is missing.");
                var section = pe.GetSectionData(directory.RelativeVirtualAddress);
                foreach (var handle in metadata.ManifestResources)
                {
                    var resource = metadata.GetManifestResource(handle);
                    if (metadata.GetString(resource.Name) != JapaneseStrings) continue;
                    if (!resource.Implementation.IsNil)
                        throw new InvalidDataException("Japanese resources must be embedded.");
                    var offset = checked((int)resource.Offset);
                    if (offset < 0 || offset > directory.Size - sizeof(int))
                        throw new InvalidDataException("Japanese resource offset is invalid.");
                    var bytes = section.GetReader(offset, directory.Size - offset);
                    var length = bytes.ReadInt32();
                    if (length <= 0 || length > bytes.RemainingBytes)
                        throw new InvalidDataException("Japanese resource length is invalid.");
                    using (var data = new MemoryStream(bytes.ReadBytes(length), false))
                    using (var reader = new ResourceReader(data))
                    {
                        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (System.Collections.DictionaryEntry entry in reader)
                        {
                            if (!(entry.Key is string key) || !(entry.Value is string value))
                                throw new InvalidDataException("Japanese UI resources must contain strings only.");
                            strings.Add(key, value);
                        }
                        if (strings.Count == 0)
                            throw new InvalidDataException("Japanese UI resources are empty.");
                        return strings;
                    }
                }
                throw new InvalidDataException("Japanese UI string resource is missing.");
            }
        }
    }
}
