using System;
using System.IO;
using System.Text;

namespace Kiritori.Services.Updates
{
    // Separate from the versioned WinForms settings: changing update
    // channels cannot commit the user's unrelated pending form edits.
    internal sealed class PortableUpdatePreferences
    {
        private const string Beta = "beta";
        private const string Stable = "stable";
        private readonly string _path;

        internal PortableUpdatePreferences(string path)
        {
            _path = Path.GetFullPath(path);
        }

        internal static PortableUpdatePreferences ForCurrentUser()
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) throw new InvalidOperationException("Local application data is unavailable.");
            return new PortableUpdatePreferences(Path.Combine(local, "Kiritori", "portable-update-channel.txt"));
        }

        internal bool LoadIncludePrereleases()
        {
            try
            {
                using (var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    // Missing/corrupt/unknown values cannot opt into Beta.
                    var expected = Encoding.ASCII.GetBytes(Beta);
                    if (file.Length != expected.Length) return false;
                    foreach (var b in expected)
                        if (file.ReadByte() != b) return false;
                    return file.ReadByte() == -1;
                }
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        internal void SaveIncludePrereleases(bool include)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = Encoding.ASCII.GetBytes(include ? Beta : Stable);
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(_path)) File.Replace(temporary, _path, null);
                else File.Move(temporary, _path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    // One session is retained by the app process, not by an individual
    // Preferences form. Failed opt-out must not resurrect persisted Beta
    // merely because that form is closed and reopened.
    internal sealed class PortableUpdateChannelSession
    {
        private readonly Func<bool> _load;
        private readonly Action<bool> _save;
        internal bool IsBlocked { get; private set; }

        internal PortableUpdateChannelSession(PortableUpdatePreferences preferences)
            : this(preferences.LoadIncludePrereleases, preferences.SaveIncludePrereleases) { }

        internal PortableUpdateChannelSession(Func<bool> load, Action<bool> save)
        {
            _load = load;
            _save = save;
        }

        internal bool LoadIncludePrereleases()
        {
            if (IsBlocked) return false;
            try { return _load(); }
            catch { IsBlocked = true; throw; }
        }

        internal void SaveIncludePrereleases(bool include)
        {
            try
            {
                _save(include);
                IsBlocked = false;
            }
            catch { IsBlocked = true; throw; }
        }
    }
}
