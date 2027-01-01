using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Kiritori.Helpers;
using Xunit;

namespace Kiritori.Tests
{
    public class GlobalHotkeyTransactionTests
    {
        private static HotkeySpec Spec(string text) => HotkeyUtil.ParseOrDefault(text, null);

        [Theory]
        [InlineData("Ctrl+Shift+5", true)]
        [InlineData("Alt+F9", true)]
        [InlineData("F11", true)]
        [InlineData("A", false)]
        [InlineData("Shift+A", false)]
        [InlineData("Shift+F10", true)]
        [InlineData("Ctrl+F12", false)]
        [InlineData("F12", false)]
        [InlineData("Alt+F4", false)]
        [InlineData("Alt+Tab", false)]
        [InlineData("Ctrl+Escape", false)]
        [InlineData("Ctrl+Shift+Escape", false)]
        [InlineData("Ctrl+Alt+Delete", false)]
        [InlineData("Alt+Space", false)]
        public void GlobalPolicyRejectsUnsafeOrReservedKeys(string text, bool expected)
            => Assert.Equal(expected, GlobalHotkeyPolicy.CanAssign(Spec(text)));

        private sealed class Native
        {
            internal readonly Dictionary<int, HotkeySpec> Registered = new Dictionary<int, HotkeySpec>();
            internal Func<HotkeySpec, bool> AllowRegister = _ => true;
            internal Func<HotkeySpec, bool> AllowProbe = _ => true;
            internal int UnregisterCount;
            internal Native(HotkeySpec[] entries)
            {
                for (int i = 0; i < entries.Length; i++)
                    if (entries[i] != null) Registered[i] = entries[i];
            }
            internal bool Register(int index, HotkeySpec spec)
            {
                if (!AllowRegister(spec) || Registered.ContainsKey(index) ||
                    Registered.Values.Any(value => GlobalHotkeyPolicy.Same(value, spec))) return false;
                Registered[index] = spec;
                return true;
            }
            internal bool Unregister(int index)
            {
                UnregisterCount++;
                return Registered.Remove(index);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void FourCaptureRowsReportTheConflictingSlotAndKeepEveryOldBinding(int blockedSlot)
        {
            var defaults = new[] { "Ctrl+Shift+5", "Ctrl+Shift+4", "Ctrl+Shift+6", "Ctrl+Shift+7" };
            var proposed = new[] { "Ctrl+Alt+F5", "Ctrl+Alt+F6", "Ctrl+Alt+F7", "Ctrl+Alt+F8" }
                .Select(Spec).ToArray();
            var changed = new[] { true, true, true, true };
            var active = defaults.Select(Spec).ToArray();
            var native = new Native(active)
            {
                AllowProbe = spec => !GlobalHotkeyPolicy.Same(spec, proposed[blockedSlot])
            };

            // Capture, OCR, Live, and Fixed are distinct registration slots.
            // A preflight conflict must identify the correct row, and no
            // single one of the user's previous bindings may be unregistered.
            Assert.False(GlobalHotkeyTransaction.TryApply(active, proposed, changed,
                native.Register, native.Unregister, native.AllowProbe, out int failed, out bool rollbackFailed));
            Assert.Equal(blockedSlot, failed);
            Assert.False(rollbackFailed);
            Assert.Equal(0, native.UnregisterCount);
            Assert.Equal(defaults, active.Select(HotkeyUtil.ToText));
            Assert.Equal(defaults, Enumerable.Range(0, 4).Select(i => HotkeyUtil.ToText(native.Registered[i])));

            // If another app wins the reservation after successful preflight,
            // roll back all four original registrations, even for a later row.
            native.AllowProbe = _ => true;
            native.AllowRegister = spec => !GlobalHotkeyPolicy.Same(spec, proposed[blockedSlot]);
            Assert.False(GlobalHotkeyTransaction.TryApply(active, proposed, changed,
                native.Register, native.Unregister, native.AllowProbe, out failed, out rollbackFailed));
            Assert.Equal(blockedSlot, failed);
            Assert.False(rollbackFailed);
            Assert.Equal(defaults, active.Select(HotkeyUtil.ToText));
            Assert.Equal(defaults, Enumerable.Range(0, 4).Select(i => HotkeyUtil.ToText(native.Registered[i])));
        }
        [Fact]
        public void ProbeFailureNeverReleasesPreviousBindings()
        {
            var active = new[] { Spec("Ctrl+1"), Spec("Ctrl+2"), Spec("Ctrl+3") };
            var native = new Native(active) { AllowProbe = _ => false };
            Assert.False(GlobalHotkeyTransaction.TryApply(active,
                new[] { Spec("Ctrl+5"), active[1], active[2] }, new[] { true, false, false },
                native.Register, native.Unregister, native.AllowProbe, out int failed, out bool rollbackFailed));
            Assert.Equal(0, failed);
            Assert.False(rollbackFailed);
            Assert.Equal(0, native.UnregisterCount);
            Assert.Equal("Ctrl+1", HotkeyUtil.ToText(active[0]));
        }

        [Fact]
        public void FailureAfterProbeRestoresAllOldBindings()
        {
            var active = new[] { Spec("Ctrl+1"), Spec("Ctrl+2"), Spec("Ctrl+3") };
            var native = new Native(active) { AllowRegister = spec => spec.Key != Keys.D5 };
            Assert.False(GlobalHotkeyTransaction.TryApply(active,
                new[] { Spec("Ctrl+4"), Spec("Ctrl+5"), active[2] }, new[] { true, true, false },
                native.Register, native.Unregister, native.AllowProbe, out int failed, out bool rollbackFailed));
            Assert.Equal(1, failed);
            Assert.False(rollbackFailed);
            Assert.Equal(new[] { "Ctrl+1", "Ctrl+2", "Ctrl+3" }, active.Select(HotkeyUtil.ToText));
            Assert.Equal(new[] { "Ctrl+1", "Ctrl+2", "Ctrl+3" }, Enumerable.Range(0, 3).Select(i => HotkeyUtil.ToText(native.Registered[i])));
        }

        [Fact]
        public void SwappingRegisteredKeysDoesNotProbeOwnedBindings()
        {
            var active = new[] { Spec("Ctrl+1"), Spec("Ctrl+2"), Spec("Ctrl+3") };
            var native = new Native(active) { AllowProbe = _ => false };
            Assert.True(GlobalHotkeyTransaction.TryApply(active,
                new[] { active[1], active[0], active[2] }, new[] { true, true, false },
                native.Register, native.Unregister, native.AllowProbe, out _, out _));
            Assert.Equal("Ctrl+2", HotkeyUtil.ToText(active[0]));
            Assert.Equal("Ctrl+1", HotkeyUtil.ToText(active[1]));
            Assert.Equal(2, native.UnregisterCount);
        }

        [Fact]
        public void PreviouslyUnregisteredLegacySlotIsNotRetriedWhenUnchanged()
        {
            var active = new[] { Spec("Ctrl+1"), null };
            var native = new Native(active);
            Assert.True(GlobalHotkeyTransaction.TryApply(active,
                new[] { Spec("Ctrl+4"), Spec("Ctrl+5") }, new[] { true, false },
                native.Register, native.Unregister, native.AllowProbe, out _, out _));
            Assert.Null(active[1]);
            Assert.False(native.Registered.ContainsKey(1));
        }

        [Fact]
        public void PersistenceRollbackCanRemoveNewlyRegisteredSlot()
        {
            var active = new[] { Spec("Ctrl+1"), null };
            var native = new Native(active);
            var previous = (HotkeySpec[])active.Clone();
            var mask = new[] { false, true };
            Assert.True(GlobalHotkeyTransaction.TryApply(active,
                new[] { active[0], Spec("Ctrl+5") }, mask,
                native.Register, native.Unregister, native.AllowProbe, out _, out _));
            Assert.True(GlobalHotkeyTransaction.TryApply(active, previous, mask,
                native.Register, native.Unregister, native.AllowProbe, out _, out _));
            Assert.Null(active[1]);
            Assert.False(native.Registered.ContainsKey(1));
        }

        [Fact]
        public void RollbackFailureIsExplicitAndActiveStateRemainsAccurate()
        {
            var active = new[] { Spec("Ctrl+1"), Spec("Ctrl+2") };
            var native = new Native(active) { AllowRegister = spec => spec.Key != Keys.D5 && spec.Key != Keys.D2 };
            Assert.False(GlobalHotkeyTransaction.TryApply(active,
                new[] { Spec("Ctrl+4"), Spec("Ctrl+5") }, new[] { true, true },
                native.Register, native.Unregister, native.AllowProbe, out _, out bool rollbackFailed));
            Assert.True(rollbackFailed);
            Assert.Equal("Ctrl+1", HotkeyUtil.ToText(active[0]));
            Assert.Null(active[1]);
        }
    }
}
