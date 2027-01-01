using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Kiritori.Helpers
{
    // SnapWindow only. Capture overlays and live preview have separate keyboard contexts.
    internal enum WindowShortcutAction
    {
        Close, Minimize, AlwaysOnTop, DropShadow, HoverHighlight,
        Copy, Cut, Paste, Save, Load, Open, Ocr, Print, Annotation,
        ZoomIn, ZoomOut, ZoomReset, OriginalLocation, Preferences,
        MoveLeft, MoveRight, MoveUp, MoveDown,
        FastMoveLeft, FastMoveRight, FastMoveUp, FastMoveDown,
        SelectText
    }

    internal enum WindowShortcutError { None, Reserved, Duplicate, GlobalConflict }

    internal sealed class WindowShortcutDefinition
    {
        internal WindowShortcutDefinition(WindowShortcutAction action, HOTS key, string labelKey, string label)
        {
            Action = action; DefaultKey = (Keys)key; LabelKey = labelKey; Label = label;
        }
        internal WindowShortcutAction Action { get; }
        internal Keys DefaultKey { get; }
        internal string LabelKey { get; }
        internal string Label { get; }
    }

    // Immutable map, allowing preferences to maintain a draft without affecting an open SnapWindow.
    internal sealed partial class WindowShortcutMap
    {
        internal static readonly IReadOnlyList<WindowShortcutDefinition> Definitions =
            Array.AsReadOnly(new[]
            {
                D(WindowShortcutAction.Close, HOTS.CLOSE, "Text.Close", "Close"),
                D(WindowShortcutAction.Minimize, HOTS.MINIMIZE, "Text.Minimize", "Minimize"),
                D(WindowShortcutAction.AlwaysOnTop, HOTS.FLOAT, "Text.AlwaysOnTop", "Always on top"),
                D(WindowShortcutAction.DropShadow, HOTS.SHADOW, "Text.DropShadow", "Drop shadow"),
                D(WindowShortcutAction.HoverHighlight, HOTS.HOVER, "Text.HighlightOnHover", "Hover highlight"),
                D(WindowShortcutAction.Copy, HOTS.COPY, "Text.Copy", "Copy"),
                D(WindowShortcutAction.Cut, HOTS.CUT, "Menu.Cut", "Cut"),
                D(WindowShortcutAction.Paste, HOTS.PASTE, "Text.Paste", "Paste"),
                D(WindowShortcutAction.Save, HOTS.SAVE, "Text.Save", "Save"),
                D(WindowShortcutAction.Load, HOTS.LOAD, "Shortcut.LoadCurrent", "Load image in current window"),
                D(WindowShortcutAction.Open, HOTS.OPEN, "Shortcut.OpenNew", "Open image in new window"),
                D(WindowShortcutAction.Ocr, HOTS.OCR, "Text.RunOCR", "Run OCR"),
                D(WindowShortcutAction.SelectText, HOTS.SELECT_TEXT, "TextSelection.Enter", "Select text"),
                D(WindowShortcutAction.Print, HOTS.PRINT, "Text.Print", "Print"),
                D(WindowShortcutAction.Annotation, HOTS.EDIT_MSPAINT, "Menu.EditAnnotations", "Edit annotations"),
                D(WindowShortcutAction.ZoomIn, HOTS.ZOOM_IN, "Text.ZoomIn", "Zoom in"),
                D(WindowShortcutAction.ZoomOut, HOTS.ZOOM_OUT, "Text.ZoomOut", "Zoom out"),
                D(WindowShortcutAction.ZoomReset, HOTS.ZOOM_ORIGIN_MAIN, "Text.ZoomReset", "Zoom reset"),
                D(WindowShortcutAction.OriginalLocation, HOTS.LOCATE_ORIGIN_MAIN, "Menu.OriginalLocation", "Original location"),
                D(WindowShortcutAction.Preferences, HOTS.SETTING, "Menu.Preferences", "Preferences"),
                D(WindowShortcutAction.MoveLeft, HOTS.MOVE_LEFT, "Shortcut.MoveLeft", "Move left"),
                D(WindowShortcutAction.MoveRight, HOTS.MOVE_RIGHT, "Shortcut.MoveRight", "Move right"),
                D(WindowShortcutAction.MoveUp, HOTS.MOVE_UP, "Shortcut.MoveUp", "Move up"),
                D(WindowShortcutAction.MoveDown, HOTS.MOVE_DOWN, "Shortcut.MoveDown", "Move down"),
                D(WindowShortcutAction.FastMoveLeft, HOTS.SHIFT_MOVE_LEFT, "Shortcut.FastMoveLeft", "Move left (large step)"),
                D(WindowShortcutAction.FastMoveRight, HOTS.SHIFT_MOVE_RIGHT, "Shortcut.FastMoveRight", "Move right (large step)"),
                D(WindowShortcutAction.FastMoveUp, HOTS.SHIFT_MOVE_UP, "Shortcut.FastMoveUp", "Move up (large step)"),
                D(WindowShortcutAction.FastMoveDown, HOTS.SHIFT_MOVE_DOWN, "Shortcut.FastMoveDown", "Move down (large step)")
            });

        private static WindowShortcutDefinition D(WindowShortcutAction action, HOTS key, string labelKey, string label)
            => new WindowShortcutDefinition(action, key, labelKey, label);

        internal static readonly WindowShortcutMap Defaults = new WindowShortcutMap(
            Definitions.ToDictionary(d => d.Action, d => d.DefaultKey));

        private readonly Dictionary<WindowShortcutAction, Keys> _keys;
        private readonly Dictionary<Keys, WindowShortcutAction> _dispatch;

        private WindowShortcutMap(Dictionary<WindowShortcutAction, Keys> keys)
        {
            _keys = keys;
            _dispatch = keys.ToDictionary(pair => pair.Value, pair => pair.Key);
            // Esc is an emergency close in normal mode; annotation mode handles it first.
            _dispatch.Add(Keys.Escape, WindowShortcutAction.Close);
            // Preserve legacy numpad shortcuts when the corresponding main key is unchanged.
            AddLegacyAlias(WindowShortcutAction.ZoomReset, Keys.Control | Keys.D0, Keys.Control | Keys.NumPad0);
            AddLegacyAlias(WindowShortcutAction.OriginalLocation, Keys.Control | Keys.D9, Keys.Control | Keys.NumPad9);
        }

        private void AddLegacyAlias(WindowShortcutAction action, Keys primary, Keys alias)
        {
            if (_keys[action] == primary) _dispatch.Add(alias, action);
        }

        internal Keys GetKey(WindowShortcutAction action) => _keys[action];
        internal bool TryResolve(Keys keyData, out WindowShortcutAction action) => _dispatch.TryGetValue(keyData, out action);
        internal static Keys ToKeys(HotkeySpec spec)
        {
            if (spec == null || (spec.Mods & ~(ModMask.Ctrl | ModMask.Shift | ModMask.Alt)) != 0
                || (spec.Key & Keys.Modifiers) != 0) return Keys.None;
            var keyData = spec.Key;
            if ((spec.Mods & ModMask.Ctrl) != 0) keyData |= Keys.Control;
            if ((spec.Mods & ModMask.Shift) != 0) keyData |= Keys.Shift;
            if ((spec.Mods & ModMask.Alt) != 0) keyData |= Keys.Alt;
            return keyData;
        }

        internal static HotkeySpec ToSpec(Keys keyData) => new HotkeySpec
        {
            Key = keyData & Keys.KeyCode,
            Mods = ((keyData & Keys.Control) != 0 ? ModMask.Ctrl : ModMask.None) |
                   ((keyData & Keys.Shift) != 0 ? ModMask.Shift : ModMask.None) |
                   ((keyData & Keys.Alt) != 0 ? ModMask.Alt : ModMask.None)
        };

        internal static string ToDisplayText(Keys keyData) => HotkeyUtil.ToText(ToSpec(keyData));

        internal static bool IsFixedAnnotationKey(Keys keyData) =>
            keyData == Keys.M || keyData == Keys.R || keyData == Keys.A ||
            keyData == Keys.F6 || keyData == Keys.Delete ||
            keyData == (Keys.Control | Keys.Z) || keyData == (Keys.Control | Keys.Y) ||
            keyData == (Keys.Control | Keys.Shift | Keys.Z);

        internal static bool IsReserved(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            var mods = keyData & Keys.Modifiers;
            if (keyData == Keys.None || (keyData & ~(Keys.KeyCode | Keys.Modifiers)) != 0 ||
                (mods & ~(Keys.Control | Keys.Shift | Keys.Alt)) != 0) return true;
            // Only physical keyboard keys the capture UI can actually record and display.
            bool valid = (key >= Keys.A && key <= Keys.Z) ||
                (key >= Keys.D0 && key <= Keys.D9) || (key >= Keys.NumPad0 && key <= Keys.Divide) ||
                (key >= Keys.F1 && key <= Keys.F24) ||
                key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down ||
                key == Keys.Home || key == Keys.End || key == Keys.PageUp || key == Keys.PageDown ||
                key == Keys.Insert || key == Keys.Delete || key == Keys.Back ||
                key == Keys.Enter || key == Keys.Space || key == Keys.Escape ||
                (key >= Keys.Oem1 && key <= Keys.Oem3) || (key >= Keys.Oem4 && key <= Keys.Oem8) ||
                key == Keys.Oem102;
            if (!valid || IsFixedAnnotationKey(keyData)) return true;
            // Never steal modal/system navigation or secure/system menu shortcuts.
            if (key == Keys.Escape && (mods == Keys.None || (mods & (Keys.Control | Keys.Alt)) != 0)) return true;
            if ((mods & Keys.Alt) != 0 && (key == Keys.F4 || key == Keys.Space || key == Keys.Delete)) return true;
            if (mods == Keys.None && (key == Keys.Enter || key == Keys.Space)) return true;
            return false;
        }

        internal static bool IsTextSelectionFixedKey(Keys keyData) =>
            keyData == Keys.Escape || keyData == (Keys.Control | Keys.C) || keyData == (Keys.Control | Keys.A) ||
            keyData == (Keys.Control | Keys.X) ||
            keyData == (Keys.Shift | Keys.Left) || keyData == (Keys.Shift | Keys.Right);

        internal static bool IsGlobalDefault(Keys keyData) =>
            keyData == (Keys.Control | Keys.Shift | Keys.D4) ||
            keyData == (Keys.Control | Keys.Shift | Keys.D5) ||
            keyData == (Keys.Control | Keys.Shift | Keys.D6) ||
            keyData == (Keys.Control | Keys.Shift | Keys.D7);

        internal WindowShortcutError Validate(WindowShortcutAction action, Keys candidate, IEnumerable<Keys> globals,
            out WindowShortcutAction conflict)
        {
            conflict = default;
            if (IsReserved(candidate) || (action == WindowShortcutAction.SelectText && IsTextSelectionFixedKey(candidate)))
                return WindowShortcutError.Reserved;
            if (IsGlobalDefault(candidate) || (globals != null && globals.Contains(candidate)))
                return WindowShortcutError.GlobalConflict;
            if (TryResolve(candidate, out conflict) && conflict != action)
                return WindowShortcutError.Duplicate;
            // Reserving a primary again may restore an alias occupied by another operation.
            Keys alias = Keys.None;
            if (action == WindowShortcutAction.ZoomReset && candidate == (Keys.Control | Keys.D0))
                alias = Keys.Control | Keys.NumPad0;
            else if (action == WindowShortcutAction.OriginalLocation && candidate == (Keys.Control | Keys.D9))
                alias = Keys.Control | Keys.NumPad9;
            if (alias != Keys.None)
            {
                if (TryResolve(alias, out conflict) && conflict != action) return WindowShortcutError.Duplicate;
                if (globals != null && globals.Contains(alias)) return WindowShortcutError.GlobalConflict;
            }
            return WindowShortcutError.None;
        }

        internal WindowShortcutMap WithKey(WindowShortcutAction action, Keys candidate)
        {
            var keys = new Dictionary<WindowShortcutAction, Keys>(_keys) { [action] = candidate };
            return new WindowShortcutMap(keys);
        }

        internal string Serialize() => string.Join(";", Definitions
            .Where(d => _keys[d.Action] != d.DefaultKey)
            .Select(d => d.Action + "=" + ((int)_keys[d.Action]).ToString(CultureInfo.InvariantCulture)));

        // Old (missing) settings retain every existing key. Invalid/unknown data is not executed.
        internal static WindowShortcutMap Parse(string raw) => ParseWithGlobals(raw, null);

        internal static WindowShortcutMap ParseWithGlobals(string raw, IEnumerable<Keys> globals)
        {
            var keys = Definitions.ToDictionary(d => d.Action, d => d.DefaultKey);
            var seen = new HashSet<WindowShortcutAction>();
            foreach (var entry in string.IsNullOrWhiteSpace(raw) ? Array.Empty<string>() : raw.Split(';'))
            {
                var pair = entry.Split('=');
                if (pair.Length != 2 || !Enum.TryParse(pair[0], false, out WindowShortcutAction action) ||
                    !keys.ContainsKey(action) || !seen.Add(action) ||
                    !int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
                    IsReserved((Keys)value) || IsGlobalDefault((Keys)value) ||
                    (action == WindowShortcutAction.SelectText && IsTextSelectionFixedKey((Keys)value)))
                    return DefaultMapForGlobals(globals);
                keys[action] = (Keys)value;
            }
            // Adding SelectText must not silently reset pre-upgrade settings
            // if the new default was already claimed by an old local/global binding.
            if (!seen.Contains(WindowShortcutAction.SelectText))
                ResolveLegacyTextShortcut(keys, globals);
            try { return new WindowShortcutMap(keys); }
            catch (ArgumentException) { return DefaultMapForGlobals(globals); }
        }

        private static WindowShortcutMap DefaultMapForGlobals(IEnumerable<Keys> globals)
        {
            var keys = Definitions.ToDictionary(d => d.Action, d => d.DefaultKey);
            ResolveLegacyTextShortcut(keys, globals);
            return new WindowShortcutMap(keys);
        }

        private static void ResolveLegacyTextShortcut(Dictionary<WindowShortcutAction, Keys> keys, IEnumerable<Keys> globals)
        {
            var used = new HashSet<Keys>(keys.Where(pair => pair.Key != WindowShortcutAction.SelectText).Select(pair => pair.Value));
            if (globals != null) used.UnionWith(globals);
            if (!used.Contains(keys[WindowShortcutAction.SelectText])) return;
            var alternatives = Enumerable.Range((int)Keys.A, 26).Concat(Enumerable.Range((int)Keys.F1, 24))
                .Select(key => Keys.Control | Keys.Shift | (Keys)key);
            // There are only 26 other window bindings and at most four global
            // bindings. The candidate list is larger even after reserved keys.
            keys[WindowShortcutAction.SelectText] = alternatives.First(key =>
                !IsReserved(key) && !IsTextSelectionFixedKey(key) && !IsGlobalDefault(key) && !used.Contains(key));
        }
    }
}
