using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace Kiritori.Helpers
{
    internal static class GlobalHotkeyPolicy
    {
        internal static bool CanAssign(HotkeySpec spec)
        {
            if (spec == null || (spec.Mods & ~(ModMask.Ctrl | ModMask.Shift | ModMask.Alt)) != 0)
                return false;
            var key = spec.Key;
            var mods = spec.Mods;
            bool valid = (key >= Keys.A && key <= Keys.Z) ||
                (key >= Keys.D0 && key <= Keys.D9) ||
                (key >= Keys.NumPad0 && key <= Keys.Divide) ||
                (key >= Keys.F1 && key <= Keys.F24) ||
                key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down ||
                key == Keys.Home || key == Keys.End || key == Keys.PageUp || key == Keys.PageDown ||
                key == Keys.Insert || key == Keys.Delete || key == Keys.Back ||
                key == Keys.Enter || key == Keys.Space || key == Keys.Escape || key == Keys.Tab ||
                (key >= Keys.Oem1 && key <= Keys.Oem3) ||
                (key >= Keys.Oem4 && key <= Keys.Oem8) || key == Keys.Oem102;
            if (!valid || key == Keys.F12) return false; // Reserved for the debugger.
            // No ordinary unmodified key should be taken away from every app.
            if ((mods & (ModMask.Ctrl | ModMask.Alt)) == 0) return key >= Keys.F1 && key <= Keys.F24;
            if (key == Keys.Escape || key == Keys.Tab) return false;
            if ((mods & ModMask.Alt) != 0 &&
                (key == Keys.F4 || key == Keys.Space || key == Keys.Delete)) return false;
            return true;
        }

        internal static bool Same(HotkeySpec a, HotkeySpec b) =>
            a == null ? b == null : b != null && a.Mods == b.Mods && a.Key == b.Key;
    }

    // Native operations are injected; no registration or persistence occurs on
    // a rejected candidate. Only changed slots participate in a transaction.
    internal static class GlobalHotkeyTransaction
    {
        internal static bool TryApply(HotkeySpec[] active, HotkeySpec[] next, bool[] changed,
            Func<int, HotkeySpec, bool> register, Func<int, bool> unregister,
            Func<HotkeySpec, bool> probe, out int failedIndex, out bool rollbackFailed)
        {
            failedIndex = -1;
            rollbackFailed = false;
            // Acquire/release temporary reservations before disturbing any old
            // bindings. A previously registered key can be moved without a probe.
            for (int i = 0; i < changed.Length; i++)
            {
                if (!changed[i] || next[i] == null || active.Any(x => GlobalHotkeyPolicy.Same(x, next[i]))) continue;
                if (!probe(next[i])) { failedIndex = i; return false; }
            }

            var old = (HotkeySpec[])active.Clone();
            var touched = new List<int>();
            for (int i = 0; i < changed.Length; i++)
            {
                if (!changed[i] || GlobalHotkeyPolicy.Same(active[i], next[i])) continue;
                if (active[i] != null && !unregister(i))
                {
                    failedIndex = i;
                    break;
                }
                active[i] = null;
                touched.Add(i);
            }
            if (failedIndex < 0)
            {
                foreach (int i in touched)
                {
                    if (next[i] == null) continue;
                    if (!register(i, next[i])) { failedIndex = i; break; }
                    active[i] = next[i];
                }
            }
            if (failedIndex < 0) return true;

            foreach (int i in touched)
            {
                if (active[i] != null)
                {
                    if (!unregister(i)) { rollbackFailed = true; continue; }
                    active[i] = null;
                }
            }
            foreach (int i in touched)
            {
                if (old[i] == null || active[i] != null) continue;
                if (register(i, old[i])) active[i] = old[i];
                else rollbackFailed = true;
            }
            return false;
        }
    }
}
