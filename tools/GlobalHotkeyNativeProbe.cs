using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Kiritori.Helpers;

internal static class GlobalHotkeyNativeProbe
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private sealed class ProbeWindow : NativeWindow, IDisposable
    {
        private readonly HashSet<int> _ids = new HashSet<int>();
        internal ProbeWindow()
        {
            // Message-only HWND: never displays or steals focus.
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        }
        internal bool Register(int id, HotkeySpec spec)
        {
            var binding = HotkeyUtil.ToModAndKey(spec);
            if (!RegisterHotKey(Handle, id, (uint)binding.Item1, (uint)binding.Item2)) return false;
            _ids.Add(id);
            return true;
        }
        internal bool Unregister(int id)
        {
            if (!UnregisterHotKey(Handle, id)) return false;
            _ids.Remove(id);
            return true;
        }
        internal bool Probe(HotkeySpec spec)
        {
            const int id = 9100;
            return Register(id, spec) && Unregister(id);
        }
        public void Dispose()
        {
            foreach (int id in _ids.ToArray()) Unregister(id);
            DestroyHandle();
        }
    }

    private static HotkeySpec Key(Keys key) => new HotkeySpec
    {
        Key = key,
        Mods = ModMask.Ctrl | ModMask.Shift | ModMask.Alt
    };

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [STAThread]
    public static int Main()
    {
        try
        {
            var first = Key(Keys.F21);
            var second = Key(Keys.F22);
            var proposed = Key(Keys.F23);
            var proposed2 = Key(Keys.F24);
            var changed = new[] { true, true };
            using (var owner = new ProbeWindow())
            using (var blocker = new ProbeWindow())
            {
                // Only rare chords, never unregister anyone else's binding.
                // If the desktop already uses one, stop without touching it.
                foreach (var key in new[] { first, second, proposed, proposed2 })
                    if (!owner.Probe(key))
                    {
                        Console.WriteLine("SKIP: probe chord already occupied: " + HotkeyUtil.ToText(key));
                        return 2;
                    }

                Assert(owner.Register(9001, first) && owner.Register(9002, second), "initial registration failed");
                Assert(blocker.Register(1, proposed), "blocker registration failed");
                var active = new[] { first, second };
                Func<int, HotkeySpec, bool> register = (slot, spec) => owner.Register(9001 + slot, spec);
                Func<int, bool> unregister = slot => owner.Unregister(9001 + slot);

                // Ordinary external conflict: preflight fails and old keys remain
                // owned by exactly the original HWND.
                Assert(!GlobalHotkeyTransaction.TryApply(active, new[] { proposed, proposed2 }, changed,
                    register, unregister, owner.Probe, out int failed, out bool rollback),
                    "conflicting transaction unexpectedly succeeded");
                Assert(failed == 0 && !rollback, "conflict result incorrect");
                Assert(!blocker.Probe(first) && !blocker.Probe(second), "old keys were released");
                Assert(blocker.Unregister(1), "blocker release failed");
                Console.WriteLine("PASS: occupied candidate preserves both old native registrations");

                // Simulate the small race between preflight and commit. The
                // second HWND obtains the second candidate after probing it.
                bool RaceProbe(HotkeySpec spec)
                {
                    if (!owner.Probe(spec)) return false;
                    if (GlobalHotkeyPolicy.Same(spec, proposed2)) return blocker.Register(2, proposed2);
                    return true;
                }
                Assert(!GlobalHotkeyTransaction.TryApply(active, new[] { proposed, proposed2 }, changed,
                    register, unregister, RaceProbe, out failed, out rollback),
                    "racing external candidate unexpectedly succeeded");
                Assert(failed == 1 && !rollback, "rollback result incorrect");
                Assert(!blocker.Probe(first) && !blocker.Probe(second) && blocker.Probe(proposed),
                    "rollback did not restore old keys and release new key");
                Assert(blocker.Unregister(2), "race blocker release failed");
                Console.WriteLine("PASS: late external registration conflict rolls back partial native changes");

                // Moving already-owned bindings swaps IDs without preflight
                // conflicts and preserves actual OS reservations.
                Assert(GlobalHotkeyTransaction.TryApply(active, new[] { second, first }, changed,
                    register, unregister, owner.Probe, out _, out _), "swap transaction failed");
                Assert(GlobalHotkeyPolicy.Same(active[0], second) && GlobalHotkeyPolicy.Same(active[1], first),
                    "swap cache mismatch");
                Assert(!blocker.Probe(first) && !blocker.Probe(second), "swap lost registration");
                Console.WriteLine("PASS: owned native registrations can be swapped");

                Assert(GlobalHotkeyTransaction.TryApply(active, new[] { proposed, proposed2 }, changed,
                    register, unregister, owner.Probe, out _, out _), "non-conflicting transaction failed");
                Assert(blocker.Probe(first) && blocker.Probe(second) && !blocker.Probe(proposed) && !blocker.Probe(proposed2),
                    "successful registration state mismatch");
                Console.WriteLine("PASS: successful transaction releases old registrations and acquires new ones");
            }

            // Prove cleanup after all dedicated HWNDs are destroyed.
            using (var check = new ProbeWindow())
                foreach (var key in new[] { first, second, proposed, proposed2 })
                    Assert(check.Probe(key), "probe registration cleanup failed");
            Console.WriteLine("PASS: all probe keys released; no settings or application changed");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
