using System;
using System.Configuration;
using System.IO;
using Kiritori.Services.Settings;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public sealed class UserConfigRecoveryTests
    {
        private sealed class Fixture : IDisposable
        {
            internal readonly string Root = Path.Combine(Path.GetTempPath(), "Kiritori-config-recovery-" + Guid.NewGuid().ToString("N"));
            internal readonly string RootUser;
            internal readonly string UserConfig;
            internal Fixture()
            {
                RootUser = Path.Combine(Root, "local");
                UserConfig = Path.Combine(RootUser, "app", "user.config");
                Directory.CreateDirectory(Path.GetDirectoryName(UserConfig));
                File.WriteAllText(UserConfig, "original malformed XML");
            }
            internal UserConfigRecovery.ConfigLocation[] Locations =>
                new[] { new UserConfigRecovery.ConfigLocation(UserConfig, RootUser) };
            internal ConfigurationErrorsException Error(string path) => new ConfigurationErrorsException("synthetic", path, 1);
            public void Dispose() { Directory.Delete(Root, true); }
        }

        [Fact]
        public void Exact_user_config_is_renamed_and_backup_retained_after_successful_reload()
        {
            using (var f = new Fixture())
            {
                string backup = UserConfigRecovery.Recover(f.Error(f.UserConfig), f.Locations, () =>
                {
                    Assert.False(File.Exists(f.UserConfig));
                    File.WriteAllText(f.UserConfig, "recovered settings");
                });
                Assert.Equal(Path.GetDirectoryName(f.UserConfig), Path.GetDirectoryName(backup));
                Assert.Equal("original malformed XML", File.ReadAllText(backup));
                Assert.Equal("recovered settings", File.ReadAllText(f.UserConfig));
            }
        }

        [Fact]
        public void Failed_reload_preserves_original_and_reports_backup()
        {
            using (var f = new Fixture())
            {
                var ex = Assert.Throws<UserConfigRecovery.RecoveryIncompleteException>(() => UserConfigRecovery.Recover(f.Error(f.UserConfig), f.Locations,
                    () => { throw new InvalidOperationException("synthetic save failure"); }));
                var backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(f.UserConfig), "*.bak"));
                Assert.Contains(backup, ex.Message);
                Assert.Equal(backup, ex.BackupPath);
                Assert.Equal("original malformed XML", File.ReadAllText(backup));
                Assert.False(File.Exists(f.UserConfig));
            }
        }

        [Theory]
        [InlineData("app.exe.config")]
        [InlineData("machine.config")]
        [InlineData("user.config")]
        public void Other_config_is_never_changed_even_with_the_same_basename(string name)
        {
            using (var f = new Fixture())
            {
                var other = Path.Combine(f.Root, name);
                File.WriteAllText(other, "other configuration");
                Assert.Throws<InvalidDataException>(() => UserConfigRecovery.Recover(f.Error(other), f.Locations,
                    () => throw new Exception("must not run")));
                Assert.Equal("other configuration", File.ReadAllText(other));
                Assert.Equal("original malformed XML", File.ReadAllText(f.UserConfig));
                Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(f.UserConfig), "*.bak"));
            }
        }

        [Fact]
        public void Exact_filename_outside_its_approved_user_root_is_rejected()
        {
            using (var f = new Fixture())
            {
                var otherRoot = Path.Combine(f.Root, "local-other");
                var config = Path.Combine(otherRoot, "user.config");
                Directory.CreateDirectory(otherRoot);
                File.WriteAllText(config, "other");
                Assert.Throws<InvalidDataException>(() => UserConfigRecovery.Recover(f.Error(config),
                    new[] { new UserConfigRecovery.ConfigLocation(config, f.RootUser) }, () => throw new Exception("must not run")));
                Assert.Equal("other", File.ReadAllText(config));
            }
        }

        [Fact]
        public void Multiple_reported_files_fail_closed()
        {
            using (var f = new Fixture())
            {
                var other = Path.Combine(f.Root, "app.exe.config");
                File.WriteAllText(other, "other");
                var error = new ConfigurationErrorsException("outer", f.Error(f.UserConfig), other, 1);
                Assert.Throws<InvalidDataException>(() => UserConfigRecovery.Recover(error, f.Locations, () => throw new Exception("must not run")));
                Assert.Equal("original malformed XML", File.ReadAllText(f.UserConfig));
                Assert.Equal("other", File.ReadAllText(other));
            }
        }

        [Theory]
        [InlineData("user.config")]
        [InlineData("C:user.config")]
        [InlineData("\\?\\C:\\user.config")]
        public void Nonabsolute_or_device_paths_fail_closed(string path)
        {
            using (var f = new Fixture())
            {
                Assert.Throws<InvalidDataException>(() => UserConfigRecovery.Recover(f.Error(path), f.Locations,
                    () => throw new Exception("must not run")));
                Assert.Equal("original malformed XML", File.ReadAllText(f.UserConfig));
            }
        }

        [Fact]
        public void Existing_backup_is_not_overwritten_by_a_second_recovery()
        {
            using (var f = new Fixture())
            {
                string first = UserConfigRecovery.Recover(f.Error(f.UserConfig), f.Locations,
                    () => File.WriteAllText(f.UserConfig, "second malformed config"));
                string second = UserConfigRecovery.Recover(f.Error(f.UserConfig), f.Locations,
                    () => File.WriteAllText(f.UserConfig, "recovered"));
                Assert.NotEqual(first, second);
                Assert.Equal("original malformed XML", File.ReadAllText(first));
                Assert.Equal("second malformed config", File.ReadAllText(second));
            }
        }
    }
}
