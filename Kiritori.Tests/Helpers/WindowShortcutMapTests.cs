using Kiritori.Helpers;
using System;
using System.Linq;
using System.Windows.Forms;
using Xunit;

namespace Kiritori.Tests.Helpers
{
    public class WindowShortcutMapTests
    {
        [Fact]
        public void MissingSettingPreservesEveryLegacyBindingAndAliases()
        {
            var map = WindowShortcutMap.Parse("");
            Assert.Equal("", map.Serialize());
            foreach (var definition in WindowShortcutMap.Definitions)
            {
                Assert.Equal(definition.DefaultKey, map.GetKey(definition.Action));
                Assert.True(map.TryResolve(definition.DefaultKey, out var action));
                Assert.Equal(definition.Action, action);
            }
            Assert.True(map.TryResolve(Keys.Escape, out var esc));
            Assert.Equal(WindowShortcutAction.Close, esc);
            Assert.True(map.TryResolve(Keys.Control | Keys.NumPad0, out var zoom));
            Assert.Equal(WindowShortcutAction.ZoomReset, zoom);
            Assert.True(map.TryResolve(Keys.Control | Keys.NumPad9, out var location));
            Assert.Equal(WindowShortcutAction.OriginalLocation, location);
        }

        [Fact]
        public void RemappingMakesOldKeyUnavailableAndDoesNotChangeDefaults()
        {
            var original = WindowShortcutMap.Defaults;
            var remapped = original.WithKey(WindowShortcutAction.ZoomReset, Keys.Control | Keys.F8);
            Assert.False(remapped.TryResolve(Keys.Control | Keys.D0, out _));
            Assert.False(remapped.TryResolve(Keys.Control | Keys.NumPad0, out _));
            Assert.True(remapped.TryResolve(Keys.Control | Keys.F8, out var action));
            Assert.Equal(WindowShortcutAction.ZoomReset, action);
            Assert.Equal(Keys.Control | Keys.D0, original.GetKey(WindowShortcutAction.ZoomReset));
            Assert.Equal(remapped.Serialize(), WindowShortcutMap.Parse(remapped.Serialize()).Serialize());
        }

        [Fact]
        public void ReassignClosePreservesEscapeEmergencyKey()
        {
            var draft = WindowShortcutMap.Defaults.WithKey(WindowShortcutAction.Close, Keys.F8);
            Assert.False(draft.TryResolve(Keys.Control | Keys.W, out _));
            Assert.True(draft.TryResolve(Keys.F8, out var close));
            Assert.Equal(WindowShortcutAction.Close, close);
            Assert.True(draft.TryResolve(Keys.Escape, out var esc));
            Assert.Equal(WindowShortcutAction.Close, esc);
        }

        [Fact]
        public void DuplicateAndGlobalConflictsAreRejected()
        {
            var map = WindowShortcutMap.Defaults;
            Assert.Equal(WindowShortcutError.Duplicate,
                map.Validate(WindowShortcutAction.Print, Keys.Control | Keys.S, null, out var conflict));
            Assert.Equal(WindowShortcutAction.Save, conflict);
            Assert.Equal(WindowShortcutError.GlobalConflict,
                map.Validate(WindowShortcutAction.Print, Keys.Control | Keys.Shift | Keys.D5, null, out _));
            Assert.Equal(WindowShortcutError.GlobalConflict,
                map.Validate(WindowShortcutAction.Print, Keys.F8, new[] { Keys.F8 }, out _));
            Assert.Equal(WindowShortcutError.None,
                map.Validate(WindowShortcutAction.Print, Keys.Control | Keys.P, null, out _));
        }

        [Theory]
        [InlineData(Keys.Escape)]
        [InlineData(Keys.Tab)]
        [InlineData(Keys.Shift | Keys.Tab)]
        [InlineData(Keys.Control | Keys.Escape)]
        [InlineData(Keys.Alt | Keys.F4)]
        [InlineData(Keys.Alt | Keys.Space)]
        [InlineData(Keys.Control | Keys.Alt | Keys.Delete)]
        [InlineData(Keys.LWin)]
        [InlineData(Keys.Control | Keys.Z)]
        [InlineData(Keys.Control | Keys.Y)]
        [InlineData(Keys.Control | Keys.Shift | Keys.Z)]
        [InlineData(Keys.F6)]
        [InlineData(Keys.Delete)]
        [InlineData(Keys.M)]
        [InlineData(Keys.R)]
        [InlineData(Keys.A)]
        public void ReservedKeysDoNotReplaceOperations(Keys key)
        {
            Assert.Equal(WindowShortcutError.Reserved,
                WindowShortcutMap.Defaults.Validate(WindowShortcutAction.Copy, key, null, out _));
        }

        [Fact]
        public void ArrowAndShiftArrowCanBeRemapped()
        {
            var map = WindowShortcutMap.Defaults;
            Assert.Equal(WindowShortcutError.None,
                map.Validate(WindowShortcutAction.MoveLeft, Keys.Control | Keys.Left, null, out _));
            Assert.Equal(WindowShortcutError.None,
                map.Validate(WindowShortcutAction.FastMoveUp, Keys.Alt | Keys.Up, null, out _));
        }

        [Fact]
        public void RestoringDefaultAliasCannotStealAnotherOperationsKey()
        {
            var draft = WindowShortcutMap.Defaults.WithKey(WindowShortcutAction.ZoomReset, Keys.F8)
                .WithKey(WindowShortcutAction.Save, Keys.Control | Keys.NumPad0);
            Assert.Equal(WindowShortcutError.Duplicate,
                draft.Validate(WindowShortcutAction.ZoomReset, Keys.Control | Keys.D0, null, out var conflict));
            Assert.Equal(WindowShortcutAction.Save, conflict);
        }

        [Theory]
        [InlineData("unknown=1")]
        [InlineData("Copy=-10")]
        [InlineData("Copy=999999999")]
        [InlineData("Copy=27")]
        [InlineData("Copy=131155")] // Ctrl+S already assigned to Save.
        [InlineData("Copy=119;Copy=120")]
        [InlineData("Copy=")]
        public void CorruptedOrDuplicateSettingFallsBackToDefaults(string raw)
        {
            Assert.Equal("", WindowShortcutMap.Parse(raw).Serialize());
        }

        [Fact]
        public void SelectTextDefaultDoesNotReplaceWholeImageOcr()
        {
            var map = WindowShortcutMap.Defaults;
            Assert.Equal(Keys.Control | Keys.Shift | Keys.T, map.GetKey(WindowShortcutAction.SelectText));
            Assert.Equal(Keys.Control | Keys.T, map.GetKey(WindowShortcutAction.Ocr));
            Assert.True(map.TryResolve(Keys.Control | Keys.Shift | Keys.T, out var action));
            Assert.Equal(WindowShortcutAction.SelectText, action);
        }

        [Fact]
        public void LegacyLocalCollisionPreservesAllOldBindings()
        {
            var legacyKey = Keys.Control | Keys.Shift | Keys.T;
            var raw = "Copy=" + (int)legacyKey + ";Save=" + (int)(Keys.Control | Keys.F8);
            var map = WindowShortcutMap.Parse(raw);
            Assert.Equal(legacyKey, map.GetKey(WindowShortcutAction.Copy));
            Assert.Equal(Keys.Control | Keys.F8, map.GetKey(WindowShortcutAction.Save));
            Assert.NotEqual(legacyKey, map.GetKey(WindowShortcutAction.SelectText));
            foreach (var d in WindowShortcutMap.Definitions.Where(d => d.Action != WindowShortcutAction.SelectText &&
                d.Action != WindowShortcutAction.Copy && d.Action != WindowShortcutAction.Save))
                Assert.Equal(d.DefaultKey, map.GetKey(d.Action));
            Assert.Equal(map.Serialize(), WindowShortcutMap.Parse(map.Serialize()).Serialize());
        }

        [Fact]
        public void LegacyGlobalCollisionUsesFreeShortcutWithoutChangingOtherBindings()
        {
            var global = Keys.Control | Keys.Shift | Keys.T;
            var map = WindowShortcutMap.ParseWithGlobals("", new[] { global });
            Assert.NotEqual(global, map.GetKey(WindowShortcutAction.SelectText));
            Assert.False(map.TryResolve(global, out _));
            Assert.Equal(Keys.Control | Keys.T, map.GetKey(WindowShortcutAction.Ocr));
            foreach (var d in WindowShortcutMap.Definitions.Where(d => d.Action != WindowShortcutAction.SelectText))
                Assert.Equal(d.DefaultKey, map.GetKey(d.Action));
            Assert.Equal(map.Serialize(), WindowShortcutMap.ParseWithGlobals(map.Serialize(), new[] { global }).Serialize());
        }

        [Theory]
        [InlineData(Keys.Control | Keys.A)]
        [InlineData(Keys.Control | Keys.C)]
        [InlineData(Keys.Control | Keys.X)]
        [InlineData(Keys.Shift | Keys.Left)]
        [InlineData(Keys.Shift | Keys.Right)]
        public void SelectTextToggleCannotShadowFixedSelectionCommands(Keys key)
        {
            Assert.Equal(WindowShortcutError.Reserved,
                WindowShortcutMap.Defaults.Validate(WindowShortcutAction.SelectText, key, null, out _));
        }

        [Fact]
        public void CustomSelectTextToggleRoundTrips()
        {
            var custom = Keys.Control | Keys.Shift | Keys.J;
            var map = WindowShortcutMap.Defaults.WithKey(WindowShortcutAction.SelectText, custom);
            var loaded = WindowShortcutMap.Parse(map.Serialize());
            Assert.Equal(custom, loaded.GetKey(WindowShortcutAction.SelectText));
            Assert.False(loaded.TryResolve(Keys.Control | Keys.Shift | Keys.T, out _));
            Assert.Equal(Keys.Control | Keys.T, loaded.GetKey(WindowShortcutAction.Ocr));
        }

        [Fact]
        public void AllDefaultKeyNamesRoundTripThroughPickerParser()
        {
            foreach (var definition in WindowShortcutMap.Definitions)
            {
                Assert.True(HotkeyUtil.TryParse(WindowShortcutMap.ToDisplayText(definition.DefaultKey), out var parsed));
                Assert.Equal(definition.DefaultKey, WindowShortcutMap.ToKeys(parsed));
            }
        }
    }
}
