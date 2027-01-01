using System.Collections.Generic;
using System.Windows.Forms;

namespace Kiritori.Helpers
{
    internal sealed partial class WindowShortcutMap
    {
        private static class Initial
        {
            internal static readonly WindowShortcutMap Value = ParseWithGlobals(Properties.Settings.Default.WindowOperationShortcuts, GlobalKeys());
        }
        private static volatile WindowShortcutMap _current;
        internal static WindowShortcutMap Current => _current ?? Initial.Value;
        internal static event System.Action CommittedChanged;

        internal static void CommitSettings() => CommitSettingsCore(false);

        // Global-only changes can alter which annotation aliases are available,
        // even if the local map itself has not changed.
        internal static void CommitSettingsWithGlobalChange() => CommitSettingsCore(true);

        private static void CommitSettingsCore(bool globalChanged)
        {
            var next = ParseWithGlobals(Properties.Settings.Default.WindowOperationShortcuts, GlobalKeys());
            if (!globalChanged && Current.Serialize() == next.Serialize()) return;
            _current = next;
            var subscribers = CommittedChanged;
            if (subscribers != null)
                foreach (System.Action handler in subscribers.GetInvocationList())
                    try { handler(); } catch (System.Exception ex)
                    { Kiritori.Services.Logging.Log.Warn("Shortcut menu refresh failed: " + ex.Message, "Settings"); }
        }

        internal static IEnumerable<Keys> GlobalKeys()
        {
            var s = Properties.Settings.Default;
            var raw = new[] { s.HotkeyCapture, s.HotkeyOcr, s.HotkeyLive, s.HotkeyCaptureFixed };
            foreach (var value in raw)
                if (HotkeyUtil.TryParse(value, out var spec)) yield return ToKeys(spec);
        }

        // Global hotkey registration wins over local keyboard input.
        // Check both the active map and the preferences draft (if open).
        internal static bool IsAssigned(HotkeySpec candidate)
        {
            var keyData = ToKeys(candidate);
            return keyData == Keys.Escape || IsFixedAnnotationKey(keyData) ||
                Current.TryResolve(keyData, out _) ||
                (PrefForm.InstanceIfOpen?.IsWindowShortcutDraftAssigned(keyData) ?? false);
        }
    }
}
