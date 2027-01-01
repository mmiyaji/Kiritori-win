using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Kiritori.Services.Extensions
{
    [DataContract]
    public sealed class ExtensionState
    {
        [DataContract]
        public sealed class Item
        {
            [DataMember] public bool Enabled { get; set; }
            [DataMember] public bool Installed { get; set; }
            [DataMember] public string Version { get; set; }
            [DataMember] public string Location { get; set; }
            [DataMember(EmitDefaultValue = false)] public int PackageRevision { get; set; }
            [DataMember(EmitDefaultValue = false)] public string UpstreamBuild { get; set; }
            [DataMember(EmitDefaultValue = false)] public string PreviousLocation { get; set; }
            public Item Copy() => (Item)MemberwiseClone();
        }

        [DataMember(Name = "Items")]
        public Dictionary<string, Item> Items { get; set; } = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);
        private static ExtensionState _cached;
        private static readonly object Sync = new object();
        static DataContractJsonSerializer Serializer() => new DataContractJsonSerializer(typeof(ExtensionState));

        public ExtensionState Copy()
        {
            var copy = new ExtensionState();
            foreach (var entry in Items) if (entry.Value != null) copy.Items[entry.Key] = entry.Value.Copy();
            return copy;
        }

        public static ExtensionState GetState()
        {
            lock (Sync) return (_cached ?? (_cached = Load())).Copy();
        }

        public static void SaveState(ExtensionState s)
        {
            if (s == null) throw new ArgumentNullException(nameof(s));
            lock (Sync)
            {
                s.Save();
                _cached = s.Copy(); // Only after durable publication.
            }
        }

        public static void InvalidateCache()
        {
            lock (Sync) _cached = null;
        }

        public static ExtensionState Load()
        {
            var path = ExtensionsPaths.StateJson;
            if (!File.Exists(path)) return new ExtensionState();
            try
            {
                var text = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                using (var ms = new MemoryStream(new UTF8Encoding(false).GetBytes(text)))
                {
                    var state = (ExtensionState)Serializer().ReadObject(ms);
                    return state?.Items != null ? state.Copy() : new ExtensionState();
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Extension state unreadable: " + ex.GetType().Name, "Extensions");
                // A read error must never become an empty index that an install
                // overwrites. Preserve the original and report a recoverable error.
                throw new InvalidDataException("Extension state could not be read; existing state retained.", ex);
            }
        }

        public void Save()
        {
            ExtensionsPaths.EnsureDirs();
            var path = ExtensionsPaths.StateJson;
            foreach (var candidate in new[] { ExtensionsPaths.Root, Path.GetDirectoryName(path), path })
                if ((Directory.Exists(candidate) || File.Exists(candidate)) &&
                    (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Extension state reparse paths are not supported.");
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    Serializer().WriteObject(fs, this);
                    fs.Flush(true);
                }
                // File.Replace failure is failure. Do not delete the previous index.
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
