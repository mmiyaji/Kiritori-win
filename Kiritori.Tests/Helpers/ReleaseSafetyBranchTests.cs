using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    // Publicly reachable invalid settings, interrupted native operations and
    // filesystem publication failures; no actual global hotkeys are registered.
    public sealed class ReleaseSafetyBranchTests
    {
        [Fact]
        public void EmptyOrMalformedModulePathsFailClosed()
        {
            var root = Path.Combine(Path.GetTempPath(), "KiritoriBoundary");
            Assert.Throws<ArgumentNullException>(() => PathBoundary.ResolveUnder(null, "child"));
            Assert.Throws<ArgumentNullException>(() => PathBoundary.ResolveUnder(root, " "));
            Assert.False(PathBoundary.IsStrictlyUnder(null, "child"));
            Assert.False(PathBoundary.IsStrictlyUnder(root, " "));
            Assert.False(PathBoundary.IsStrictlyUnder(root, "bad\0name"));
            Assert.Throws<IOException>(() => PathBoundary.EnsureNoReparseUnder(root, root + "-elsewhere"));
        }

        [Fact]
        public void NullInventoryAndQueryDoNotLoseSettingsDrafts()
        {
            Func<string, IEnumerable<string>> fields = item => new[] { item };
            Func<string, bool> yes = _ => true;
            Assert.Empty(AdvancedSettingsFilter.Project<string>(null, "draft", AdvancedSettingsFilterMode.Unsaved, fields, yes, yes));
            var inventory = new[] { "first", "draft" };
            Assert.Equal(inventory, AdvancedSettingsFilter.Project(inventory, null, AdvancedSettingsFilterMode.All, fields, yes, yes));
        }

        [Fact]
        public void HistorySearchGracefullyHandlesEmptyDescriptionsAndPunctuationOnlyQuotes()
        {
            var index = new HistorySearchIndex();
            Assert.Equal("", index.Corpus("missing", null, () => null));
            Assert.Equal("", index.Corpus("missing", null, () => throw new InvalidOperationException()));
            Assert.Equal(1, index.Count);
            Assert.Equal(0, index.CachedCharacters);
            Assert.Equal("", HistorySearchIndex.NormalizeHistorySearchText(" \t\r\n"));
            Assert.Equal(new[] { "abc", "def" }, HistorySearchIndex.TokenizeHistorySearchQuery("\"!!!\" abc def"));
        }

        [Theory]
        [InlineData(Keys.NumPad0)]
        [InlineData(Keys.Divide)]
        [InlineData(Keys.Left)]
        [InlineData(Keys.Right)]
        [InlineData(Keys.Up)]
        [InlineData(Keys.Down)]
        [InlineData(Keys.Home)]
        [InlineData(Keys.End)]
        [InlineData(Keys.PageUp)]
        [InlineData(Keys.PageDown)]
        [InlineData(Keys.Insert)]
        [InlineData(Keys.Delete)]
        [InlineData(Keys.Back)]
        [InlineData(Keys.Enter)]
        [InlineData(Keys.Space)]
        [InlineData(Keys.Oem1)]
        [InlineData(Keys.Oem3)]
        [InlineData(Keys.Oem4)]
        [InlineData(Keys.Oem8)]
        [InlineData(Keys.Oem102)]
        public void PhysicalNavigationAndOemKeysCanBeAssignedWithCtrl(Keys key)
            => Assert.True(GlobalHotkeyPolicy.CanAssign(new HotkeySpec { Key = key, Mods = ModMask.Ctrl }));

        [Fact]
        public void InvalidNativeHotkeySpecificationsAreNeverAllowed()
        {
            Assert.False(GlobalHotkeyPolicy.CanAssign(null));
            Assert.False(GlobalHotkeyPolicy.CanAssign(new HotkeySpec { Key = Keys.A, Mods = (ModMask)8 }));
            Assert.False(GlobalHotkeyPolicy.CanAssign(new HotkeySpec { Key = Keys.None, Mods = ModMask.Ctrl }));
            Assert.False(GlobalHotkeyPolicy.CanAssign(new HotkeySpec { Key = Keys.LWin, Mods = ModMask.Ctrl }));
            Assert.Equal(Keys.None, WindowShortcutMap.ToKeys(null));
            Assert.Equal(Keys.None, WindowShortcutMap.ToKeys(new HotkeySpec { Key = Keys.A, Mods = (ModMask)8 }));
            Assert.Equal(Keys.None, WindowShortcutMap.ToKeys(new HotkeySpec { Key = Keys.Control | Keys.A }));
            var alt = new HotkeySpec { Key = Keys.Back, Mods = ModMask.Alt };
            Assert.Equal(Keys.Alt | Keys.Back, WindowShortcutMap.ToKeys(alt));
            Assert.Equal(alt.Mods, WindowShortcutMap.ToSpec(Keys.Alt | Keys.Back).Mods);
            Assert.True(WindowShortcutMap.IsReserved(Keys.Space));
            Assert.True(WindowShortcutMap.IsReserved(Keys.Enter));
            Assert.False(WindowShortcutMap.IsReserved(Keys.Control | Keys.Space));
        }

        [Fact]
        public void InitialUnregisterFailureRestoresAlreadyReleasedBindings()
        {
            var a = new HotkeySpec { Key = Keys.D1, Mods = ModMask.Ctrl };
            var b = new HotkeySpec { Key = Keys.D2, Mods = ModMask.Ctrl };
            var newA = new HotkeySpec { Key = Keys.D3, Mods = ModMask.Ctrl };
            var newB = new HotkeySpec { Key = Keys.D4, Mods = ModMask.Ctrl };
            var active = new[] { a, b };
            var native = new Dictionary<int, HotkeySpec> { { 0, a }, { 1, b } };
            Assert.False(GlobalHotkeyTransaction.TryApply(active, new[] { newA, newB }, new[] { true, true },
                (i, k) => { native.Add(i, k); return true; },
                i => i != 1 && native.Remove(i), _ => true, out int failed, out bool rollbackFailed));
            Assert.Equal(1, failed);
            Assert.False(rollbackFailed);
            Assert.Same(a, active[0]); Assert.Same(b, active[1]);
            Assert.Same(a, native[0]); Assert.Same(b, native[1]);
        }

        [Fact]
        public void RollbackUnregisterFailureKeepsActualNativeBindingAndReportsFailure()
        {
            var a = new HotkeySpec { Key = Keys.D1, Mods = ModMask.Ctrl };
            var b = new HotkeySpec { Key = Keys.D2, Mods = ModMask.Ctrl };
            var newA = new HotkeySpec { Key = Keys.D3, Mods = ModMask.Ctrl };
            var newB = new HotkeySpec { Key = Keys.D4, Mods = ModMask.Ctrl };
            var active = new[] { a, b };
            var native = new Dictionary<int, HotkeySpec> { { 0, a }, { 1, b } };
            Assert.False(GlobalHotkeyTransaction.TryApply(active,new[] { newA, newB },new[] { true, true },
                (i,k) => { if (ReferenceEquals(k,newB)) return false; native.Add(i,k); return true; },
                i => !ReferenceEquals(native[i],newA) && native.Remove(i),_=>true,out int failed,out bool rollbackFailed));
            Assert.Equal(1,failed);
            Assert.True(rollbackFailed);
            Assert.Same(newA,active[0]); Assert.Same(b,active[1]);
            Assert.Same(newA,native[0]); Assert.Same(b,native[1]);
        }

        [Fact]
        public void BrokenImageEncoderInputsCannotTouchDestination()
        {
            Assert.False(AtomicImageOutput.TryGetFormatFromExtension("invalid\0.png",out _));
            Assert.Throws<ArgumentNullException>(()=>AtomicImageOutput.Save(null,"unused.png",ImageOutputFormat.Png,true));
            Assert.Throws<ArgumentNullException>(()=>AtomicImageOutput.Write("unused.png",true,null));
        }

        // A race may change the destination or consume the staging file.
        // An inhibited retry must not overwrite or resurrect a competing file.
        [Theory]
        [InlineData("length")]
        [InlineData("written")]
        [InlineData("created")]
        [InlineData("stage")]
        [InlineData("destination")]
        public void TransientImageReplaceNeverRetriesAfterCompetingFilesystemMutation(string mutation)
        {
            string dir = Path.Combine(Path.GetTempPath(),"KiritoriReplaceRace-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string dest=Path.Combine(dir,"existing.png"), stage=Path.Combine(dir,"stage.tmp");
            try
            {
                File.WriteAllText(dest,"original"); File.WriteAllText(stage,"new file");
                int calls=0;
                var error=new IOException("sharing violation",unchecked((int)0x80070020));
                Assert.Same(error,Assert.Throws<IOException>(()=>AtomicImageOutput.ReplaceWithTransientRetry(stage,dest,(from,to)=>
                {
                    calls++;
                    switch(mutation)
                    {
                        case "length": File.AppendAllText(dest," changed"); break;
                        case "written": File.SetLastWriteTimeUtc(dest,File.GetLastWriteTimeUtc(dest).AddHours(-1)); break;
                        case "created": File.SetCreationTimeUtc(dest,File.GetCreationTimeUtc(dest).AddHours(-1)); break;
                        case "stage": File.Delete(stage); break;
                        case "destination": File.Delete(dest); break;
                    }
                    throw error;
                })));
                Assert.Equal(1,calls);
                if(mutation=="destination") Assert.False(File.Exists(dest));
                else Assert.StartsWith("original",File.ReadAllText(dest));
                if(mutation=="stage") Assert.False(File.Exists(stage));
                else Assert.Equal("new file",File.ReadAllText(stage));
            }
            finally
            {
                if(File.Exists(dest)) File.Delete(dest);
                if(File.Exists(stage)) File.Delete(stage);
                Directory.Delete(dir,false);
            }
        }
    }
}
