using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;

namespace Kiritori.Services.Extensions
{
    internal static class ExtensionsEmbedded
    {
        public static List<ExtensionManifest> LoadEmbedded()
        {
            var list = new List<ExtensionManifest>();
            var asm = Assembly.GetExecutingAssembly();

            foreach (var res in asm.GetManifestResourceNames())
            {
                if (!res.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                if (!(res.IndexOf(".ThirdPartyManifests.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    res.IndexOf(".EmbeddedManifests.", StringComparison.OrdinalIgnoreCase) >= 0))
                    continue;

                using (var stream = asm.GetManifestResourceStream(res))
                    list.Add(ParseManifest(stream, res));
            }
            return list;
        }

        // A damaged authoritative resource is an invalid catalog, not an absent
        // package: omitting it could silently select a historical lower pin.
        internal static ExtensionManifest ParseManifest(Stream stream, string resourceName)
        {
            if (stream == null) throw new InvalidDataException("Missing authoritative module manifest: " + resourceName);
            try
            {
                var manifest = (ExtensionManifest)ExtensionManifest.Serializer().ReadObject(stream);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Kind))
                    throw new InvalidDataException("Incomplete authoritative module manifest: " + resourceName);
                return manifest;
            }
            catch (SerializationException ex)
            {
                throw new InvalidDataException("Malformed authoritative module manifest: " + resourceName, ex);
            }
        }
    }
}
