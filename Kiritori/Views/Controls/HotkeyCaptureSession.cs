using System;
using System.Windows.Forms;
using Kiritori.Helpers;

namespace Kiritori
{
    // No settings, native registrations, or other side effects until a caller
    // explicitly commits the result.
    internal sealed class HotkeyCaptureSession
    {
        private readonly Func<HotkeySpec, string> _validate;
        internal HotkeySpec Candidate { get; private set; }
        internal string CandidateText => Candidate == null ? "" : HotkeyUtil.ToText(Candidate);
        internal string Error { get; private set; }
        internal bool CanConfirm => Candidate != null && string.IsNullOrEmpty(Error);

        internal HotkeyCaptureSession(string current, Func<HotkeySpec, string> validate)
        {
            _validate = validate;
            if (HotkeyUtil.TryParse(current, out var value))
            {
                Candidate = value;
                Revalidate();
            }
        }

        internal bool Offer(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            var modifiers = keyData & Keys.Modifiers;
            if (IsNavigation(keyData) || !HotkeyUtil.IsValidKeyboardKey(key) ||
                !Enum.IsDefined(typeof(Keys), key) ||
                key == Keys.LControlKey || key == Keys.RControlKey ||
                key == Keys.LShiftKey || key == Keys.RShiftKey ||
                key == Keys.LMenu || key == Keys.RMenu ||
                key == Keys.LWin || key == Keys.RWin)
                return false;

            var mods = ModMask.None;
            if ((modifiers & Keys.Control) != 0) mods |= ModMask.Ctrl;
            if ((modifiers & Keys.Shift) != 0) mods |= ModMask.Shift;
            if ((modifiers & Keys.Alt) != 0) mods |= ModMask.Alt;
            Candidate = new HotkeySpec { Mods = mods, Key = key };
            Revalidate();
            return true;
        }

        internal static bool IsNavigation(Keys keyData)
            => keyData == Keys.Escape || keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab);

        internal bool Revalidate()
        {
            // A validator receives a copy, not the session-owned candidate.
            Error = Candidate == null ? null : _validate?.Invoke(
                new HotkeySpec { Mods = Candidate.Mods, Key = Candidate.Key });
            return CanConfirm;
        }

        // Win32 WM_HOTKEY includes low-word modifier flags and high-word VK.
        // Only decode supported flags, excluding MOD_NOREPEAT (0x4000).
        internal static Keys DecodeRegisteredHotkey(IntPtr lParam)
        {
            long raw = lParam.ToInt64();
            int mods = (int)(raw & 0xffff);
            if ((mods & ~(0x4000 | 1 | 2 | 4)) != 0) return Keys.None;
            Keys result = (Keys)((raw >> 16) & 0xffff);
            if ((mods & 1) != 0) result |= Keys.Alt;
            if ((mods & 2) != 0) result |= Keys.Control;
            if ((mods & 4) != 0) result |= Keys.Shift;
            return result;
        }
    }
}
