using System;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace Kiritori.Services.Settings
{
    internal static class UserConfigRecovery
    {
        internal sealed class ConfigLocation
        {
            internal ConfigLocation(string path, string userRoot) { Path = path; UserRoot = userRoot; }
            internal string Path { get; }
            internal string UserRoot { get; }
        }

        internal sealed class RecoveryIncompleteException : IOException
        {
            internal RecoveryIncompleteException(string backupPath, Exception inner)
                : base("Settings recovery could not finish. The original configuration is retained at: " + backupPath, inner)
            { BackupPath = backupPath; }
            internal string BackupPath { get; }
        }

        internal static IReadOnlyList<ConfigLocation> GetProviderLocations(ApplicationSettingsBase settings)
        {
            if (settings == null || settings.Providers.Count != 1 ||
                !(settings.Providers["LocalFileSettingsProvider"]?.GetType() == typeof(LocalFileSettingsProvider)))
                throw new InvalidOperationException("Only the standard local-file settings provider can be recovered automatically.");

            // On .NET Framework, opening the public Configuration object to
            // obtain FilePath also parses the malformed XML and can fail.
            // Read the very paths used by that provider without opening any
            // config file. Never substitute a guessed path if unavailable.
            var flags = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var pathsType = typeof(ConfigurationManager).Assembly.GetType("System.Configuration.ClientConfigPaths");
            var paths = pathsType?.GetProperty("Current", flags)?.GetValue(null, null);
            if (paths == null)
                throw new InvalidOperationException("The user settings provider paths could not be determined.");
            var locations = new List<ConfigLocation>();
            AddLocation("LocalConfigFilename", Environment.SpecialFolder.LocalApplicationData);
            AddLocation("RoamingConfigFilename", Environment.SpecialFolder.ApplicationData);
            if (locations.Count == 0)
                throw new InvalidOperationException("The user settings provider has no known recovery path.");
            return locations;

            void AddLocation(string property, Environment.SpecialFolder folder)
            {
                var path = pathsType.GetProperty(property, flags)?.GetValue(paths, null) as string;
                string root = Environment.GetFolderPath(folder);
                if (!string.IsNullOrWhiteSpace(path) && !string.IsNullOrWhiteSpace(root))
                    locations.Add(new ConfigLocation(path, root));
            }
        }

        internal static string Recover(ConfigurationErrorsException error,
            IEnumerable<ConfigLocation> allowedLocations, Action reloadAndSave)
        {
            if (error == null) throw new ArgumentNullException(nameof(error));
            if (reloadAndSave == null) throw new ArgumentNullException(nameof(reloadAndSave));

            string path = ResolveRecoveryPath(error, allowedLocations);
            VerifyOrdinaryFileAndAncestors(path);
            string backup = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path),
                "user.config.corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture) +
                "-" + Guid.NewGuid().ToString("N") + ".bak");

            // Rename within the same directory, never overwrite a previous
            // backup or delete the only copy. Recheck immediately before move.
            VerifyOrdinaryFileAndAncestors(path);
            File.Move(path, backup);
            try
            {
                reloadAndSave();
                return backup; // Keep even after successful recovery for manual restoration.
            }
            catch (Exception ex)
            {
                // The framework may cache its failed configuration-system
                // initialization for the lifetime of this process. A clean
                // restart can recover, but never continue this failed startup.
                throw new RecoveryIncompleteException(backup, ex);
            }
        }

        private static string ResolveRecoveryPath(ConfigurationErrorsException error,
            IEnumerable<ConfigLocation> allowedLocations)
        {
            // A generic wrapper may omit a filename. If multiple distinct
            // files are implicated, recovery is ambiguous and must not mutate any.
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (Exception e = error; e != null; e = e.InnerException)
            {
                if (!(e is ConfigurationErrorsException config)) continue;
                AddReported(config.Filename);
                foreach (object item in config.Errors)
                    if (item is ConfigurationErrorsException nested) AddReported(nested.Filename);
            }
            if (reported.Count != 1)
                throw new InvalidDataException("The configuration error does not identify exactly one recoverable user settings file.", error);

            string selected = null;
            foreach (var path in reported) selected = path;
            if (!string.Equals(System.IO.Path.GetFileName(selected), "user.config", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The configuration error is not in user.config; no configuration was changed.", error);

            foreach (var location in allowedLocations ?? Array.Empty<ConfigLocation>())
            {
                if (location == null) continue;
                string exact = CanonicalAbsolute(location.Path);
                string root = CanonicalAbsolute(location.UserRoot).TrimEnd(System.IO.Path.DirectorySeparatorChar,
                    System.IO.Path.AltDirectorySeparatorChar);
                if (string.Equals(selected, exact, StringComparison.OrdinalIgnoreCase) &&
                    selected.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return selected;
            }
            throw new InvalidDataException("The configuration path does not match this application's user settings provider; no configuration was changed.", error);

            void AddReported(string value)
            {
                if (!string.IsNullOrWhiteSpace(value)) reported.Add(CanonicalAbsolute(value));
            }
        }

        private static string CanonicalAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException("The configuration path is unavailable.");
            path = path.Replace(System.IO.Path.AltDirectorySeparatorChar, System.IO.Path.DirectorySeparatorChar);
            bool driveAbsolute = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) &&
                !path.StartsWith(@"\\?", StringComparison.Ordinal) && !path.StartsWith(@"\\.", StringComparison.Ordinal);
            if (!driveAbsolute && !unc)
                throw new InvalidDataException("A fully qualified configuration path is required.");
            return System.IO.Path.GetFullPath(path);
        }

        private static void VerifyOrdinaryFileAndAncestors(string path)
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("The user configuration is not an ordinary file; no configuration was changed.");
            for (var directory = System.IO.Path.GetDirectoryName(path); !string.IsNullOrEmpty(directory);)
            {
                attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                    throw new IOException("The user configuration path contains a reparse point or non-directory; no configuration was changed.");
                string parent = System.IO.Path.GetDirectoryName(directory);
                if (string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase)) break;
                directory = parent;
            }
        }
    }
}
