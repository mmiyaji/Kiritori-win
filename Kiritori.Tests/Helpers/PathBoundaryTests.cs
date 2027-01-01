using System;
using System.IO;
using System.Diagnostics;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public sealed class PathBoundaryTests
    {
        private static readonly string Root = Path.Combine(Path.GetTempPath(), "KiritoriPathBoundary", "root");

        [Fact]
        public void ResolveUnder_accepts_normal_descendant()
        {
            var actual = PathBoundary.ResolveUnder(Root, Path.Combine("bin", "ffmpeg", "8.0.3"));

            Assert.Equal(
                Path.Combine(Root, "bin", "ffmpeg", "8.0.3"),
                actual,
                ignoreCase: true);
        }

        [Theory]
        [InlineData("..\\outside")]
        [InlineData("child\\..\\..\\outside")]
        public void ResolveUnder_rejects_parent_escape(string relative)
        {
            Assert.Throws<InvalidOperationException>(() => PathBoundary.ResolveUnder(Root, relative));
        }

        [Fact]
        public void ResolveUnder_rejects_absolute_path()
        {
            Assert.Throws<InvalidOperationException>(() =>
                PathBoundary.ResolveUnder(Root, Path.Combine(Path.GetPathRoot(Root), "outside")));
        }

        [Fact]
        public void ResolveUnder_rejects_unc_path()
        {
            Assert.Throws<InvalidOperationException>(() =>
                PathBoundary.ResolveUnder(Root, @"\\server\share\extension"));
        }

        [Fact]
        public void IsStrictlyUnder_rejects_root_and_sibling_prefix()
        {
            Assert.False(PathBoundary.IsStrictlyUnder(Root, Root));
            Assert.False(PathBoundary.IsStrictlyUnder(Root, Root + "-sibling"));
            Assert.True(PathBoundary.IsStrictlyUnder(Root, Path.Combine(Root, "child")));
        }
        [Fact]
        public void ManagedPathRejectsRootAndNestedJunctionsBeforeTouchingSentinel()
        {
            string fixture = Path.Combine(Path.GetTempPath(), "KiritoriReparse-" + Guid.NewGuid().ToString("N"));
            string outside = Path.Combine(fixture, "target");
            string ordinary = Path.Combine(fixture, "ordinary");
            string rootLink = Path.Combine(fixture, "root-link");
            string nestedLink = Path.Combine(ordinary, "bin");
            Directory.CreateDirectory(outside);
            Directory.CreateDirectory(ordinary);
            string sentinel = Path.Combine(outside, "sentinel.txt");
            File.WriteAllText(sentinel, "preserve");
            try
            {
                CreateJunction(rootLink, outside);
                CreateJunction(nestedLink, outside);
                Assert.Throws<IOException>(() => PathBoundary.EnsureNoReparseUnder(rootLink, Path.Combine(rootLink, "sentinel.txt")));
                Assert.Throws<IOException>(() => PathBoundary.EnsureNoReparseUnder(ordinary, Path.Combine(nestedLink, "sentinel.txt")));
                Assert.Throws<IOException>(() => PathBoundary.EnsureNoReparseUnder(ordinary, outside));
                PathBoundary.EnsureNoReparseUnder(ordinary, Path.Combine(ordinary, "not-created", "new.bin"));
                Assert.Equal("preserve", File.ReadAllText(sentinel));
            }
            finally
            {
                // Nonrecursive link deletion; never follow a fixture junction.
                if (Directory.Exists(nestedLink)) Directory.Delete(nestedLink, false);
                if (Directory.Exists(rootLink)) Directory.Delete(rootLink, false);
                File.Delete(sentinel);
                Directory.Delete(outside, false);
                Directory.Delete(ordinary, false);
                Directory.Delete(fixture, false);
            }
        }

        private static void CreateJunction(string junction, string target)
        {
            var command = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            using (var process = Process.Start(new ProcessStartInfo(command,
                "/d /c mklink /J \"" + junction + "\" \"" + target + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true
            }))
            {
                Assert.True(process.WaitForExit(10000));
                Assert.Equal(0, process.ExitCode);
            }
        }
    }
}
