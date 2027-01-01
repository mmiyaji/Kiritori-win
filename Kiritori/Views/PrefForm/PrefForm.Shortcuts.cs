using Kiritori.Helpers;
using Kiritori.Views.Controls;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class PrefForm
    {
        private GroupBox grpShortcutsWindowOps;
        private GroupBox grpShortcutsCaptureOps;
        private WindowShortcutMap _windowShortcutDraft;
        private readonly Dictionary<WindowShortcutAction, HotkeyPicker> _windowShortcutPickers =
            new Dictionary<WindowShortcutAction, HotkeyPicker>();

        internal bool IsWindowShortcutDraftAssigned(Keys keyData) =>
            _windowShortcutDraft != null && _windowShortcutDraft.TryResolve(keyData, out _);

        private bool HasWindowShortcutDraftChanges() =>
            _windowShortcutDraft != null && _windowShortcutDraft.Serialize() != WindowShortcutMap.Current.Serialize();

        private sealed class ShortcutSaveException : InvalidOperationException
        {
            internal ShortcutSaveException(string message) : base(message) { }
        }

        private void SaveSettingsWithShortcutDrafts()
        {
            var settings = Properties.Settings.Default;
            bool localChanged = HasWindowShortcutDraftChanges();
            var persisted = ReadPersistedPreferenceHotkeys();
            var globalDraft = ReadPreferenceHotkeys();
            var changed = globalDraft.Select((text, i) => !HotkeyEq(text, persisted[i])).ToArray();
            bool globalChanged = changed.Any(x => x);
            if (!localChanged && !globalChanged)
            {
                settings.Save();
                return;
            }

            var keys = PreferenceHotkeyKeys();
            var globalSpecs = globalDraft.Select((text, i) =>
                HotkeyUtil.ParseOrDefault(text, PreferenceHotkeyDefaults()[i])).ToArray();

            // Validate the final pair of drafts, not a partially persisted map.
            if (localChanged)
                foreach (var definition in WindowShortcutMap.Definitions)
                    if (_windowShortcutDraft.GetKey(definition.Action) != WindowShortcutMap.Current.GetKey(definition.Action))
                    {
                        var message = ValidateWindowShortcut(definition.Action,
                            WindowShortcutMap.ToSpec(_windowShortcutDraft.GetKey(definition.Action)));
                        if (!string.IsNullOrEmpty(message)) throw new ShortcutSaveException(message);
                    }

            for (int i = 0; i < changed.Length; i++)
                if (changed[i])
                {
                    var message = ValidatePreferenceHotkeyCandidate(i, globalSpecs[i]);
                    if (!string.IsNullOrEmpty(message)) throw new ShortcutSaveException(message);
                }

            var host = globalChanged ? ResolveMain() : null;
            HotkeySpec[] previousNative = null;
            if (globalChanged)
            {
                if (host == null || host.IsDisposed)
                    throw new ShortcutSaveException(SR.T("Hotkey.Capture.RegisterFailed", "The global shortcut could not be registered. Your previous shortcuts are unchanged."));
                previousNative = host.RegisteredPreferenceHotkeys();
                if (!host.TryApplyPreferenceHotkeys(globalSpecs, changed, out int failed, out bool rollbackFailed))
                {
                    var key = failed >= 0 ? globalDraft[failed] : "?";
                    var message = SR.F("Hotkey.Capture.Unavailable", "The shortcut {0} could not be registered. It may be used by another app.", key);
                    if (rollbackFailed)
                        message += " " + SR.T("Hotkey.Capture.RollbackFailed", "A previous shortcut could not be restored; restart Kiritori to retry.");
                    throw new ShortcutSaveException(message);
                }
            }

            string previousLocal = settings.WindowOperationShortcuts;
            var previousGlobal = keys.Select(key => settings[key] as string).ToArray();
            try
            {
                if (localChanged) settings.WindowOperationShortcuts = _windowShortcutDraft.Serialize();
                for (int i = 0; i < changed.Length; i++)
                    if (changed[i]) settings[keys[i]] = globalDraft[i];
                settings.Save();
            }
            catch
            {
                settings.WindowOperationShortcuts = previousLocal;
                for (int i = 0; i < changed.Length; i++)
                    if (changed[i]) settings[keys[i]] = previousGlobal[i];
                if (globalChanged && !host.TryApplyPreferenceHotkeys(previousNative, changed, out _, out _))
                    throw new ShortcutSaveException(SR.T("Hotkey.Capture.RollbackFailed", "A previous shortcut could not be restored; restart Kiritori to retry."));
                throw;
            }
            if (globalChanged) WindowShortcutMap.CommitSettingsWithGlobalChange();
            else if (localChanged) WindowShortcutMap.CommitSettings();
            // Both drafts now reflect the actual persisted and registered state.
            _globalHotkeyDraft = ReadPersistedPreferenceHotkeys();
        }

        private static string WindowShortcutLabel(WindowShortcutDefinition definition) =>
            SR.T(definition.LabelKey, definition.Label);

        private string ValidateWindowShortcut(WindowShortcutAction action, HotkeySpec candidate)
        {
            var error = _windowShortcutDraft.Validate(action, WindowShortcutMap.ToKeys(candidate),
                PreferenceGlobalDraftKeys(), out var conflict);
            return WindowShortcutErrorMessage(error, conflict);
        }

        private static string WindowShortcutErrorMessage(WindowShortcutError error, WindowShortcutAction conflict)
        {
            switch (error)
            {
                case WindowShortcutError.Reserved:
                    return SR.T("Shortcut.WindowReserved", "This key is reserved for Windows, keyboard navigation, annotation editing, or text selection.");
                case WindowShortcutError.GlobalConflict:
                    return SR.T("Shortcut.WindowGlobalConflict", "This key is already used or reserved by a global capture shortcut.");
                case WindowShortcutError.Duplicate:
                    var definition = WindowShortcutMap.Definitions.First(d => d.Action == conflict);
                    return string.Format(SR.T("Shortcut.WindowDuplicate", "This key is already assigned to {0}."),
                        WindowShortcutLabel(definition));
                default:
                    return null;
            }
        }

        private void ApplyWindowShortcut(WindowShortcutDefinition definition, HotkeySpec candidate)
        {
            string message = ValidateWindowShortcut(definition.Action, candidate);
            if (!string.IsNullOrEmpty(message))
            {
                RefreshWindowShortcutPicker(definition);
                MessageBox.Show(this, message, SR.T("Text.WindowOperation", "Window operations"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var key = WindowShortcutMap.ToKeys(candidate);
            if (_windowShortcutDraft.GetKey(definition.Action) == key) return;
            _windowShortcutDraft = _windowShortcutDraft.WithKey(definition.Action, key);
            RefreshWindowShortcutPicker(definition);
            RefreshDirtyState();
        }

        private void RefreshWindowShortcutPicker(WindowShortcutDefinition definition)
        {
            if (_windowShortcutPickers.TryGetValue(definition.Action, out var picker))
                picker.SetFromText(WindowShortcutMap.ToDisplayText(_windowShortcutDraft.GetKey(definition.Action)),
                    WindowShortcutMap.ToSpec(definition.DefaultKey));
        }

        private void ResetWindowShortcuts()
        {
            var defaults = WindowShortcutMap.Defaults;
            var globals = PreferenceGlobalDraftKeys().ToArray();
            // Never overwrite another operation or the user's global shortcuts silently.
            foreach (var definition in WindowShortcutMap.Definitions)
            {
                if (_windowShortcutDraft.GetKey(definition.Action) == definition.DefaultKey) continue;
                var error = defaults.Validate(definition.Action, definition.DefaultKey, globals, out var conflict);
                if (error == WindowShortcutError.None) continue;
                MessageBox.Show(this, WindowShortcutErrorMessage(error, conflict),
                    SR.T("Text.WindowOperation", "Window operations"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _windowShortcutDraft = defaults;
            foreach (var definition in WindowShortcutMap.Definitions) RefreshWindowShortcutPicker(definition);
            RefreshDirtyState();
        }

        // The three editable and reference scopes share the same column
        // geometry. At narrow widths the action caption wraps; the key and
        // its real keyboard-operable actions keep their own usable columns.
        private static void LimitShortcutSectionWidth(GroupBox section)
        {
            void Update()
            {
                int width = (int)Math.Round(820 * section.DeviceDpi / 96f);
                var maximum = new Size(width, 0);
                if (section.MaximumSize != maximum) section.MaximumSize = maximum;
            }
            section.HandleCreated += (_, __) => Update();
            section.DpiChangedAfterParent += (_, __) => Update();
            Update();
        }

        private static TableLayoutPanel NewShortcutGrid(int rows)
        {
            var grid = new TableLayoutPanel
            {
                AutoSize = false, Height = 1,
                ColumnCount = 4, RowCount = rows, Dock = DockStyle.Top,
                GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                Padding = Padding.Empty, Margin = Padding.Empty,
                BackColor = SettingsPalette.Card, TabStop = false
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 294));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            for (int i = 0; i < rows; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 1));

            bool adjusting = false;
            void UpdateColumns()
            {
                if (adjusting || grid.IsDisposed || grid.ClientSize.Width <= 0) return;
                adjusting = true;
                try
                {
                    int Scale(int logical) => Math.Max(1, (int)Math.Round(logical * grid.DeviceDpi / 96f));
                    int logicalWidth = (int)Math.Round(grid.ClientSize.Width * 96f / grid.DeviceDpi);
                    int action = Math.Max(138, Math.Min(294, (int)Math.Round(logicalWidth * .36)));
                    int button = Math.Max(76, Math.Min(110, (int)Math.Round(logicalWidth * .135)));
                    int roomForKey = logicalWidth - action - button * 2;
                    if (roomForKey < 150) action = Math.Max(112, action - (150 - roomForKey));
                    var actionWidth = Scale(action);
                    var buttonWidth = Scale(button);
                    if (grid.ColumnStyles[0].Width != actionWidth) grid.ColumnStyles[0].Width = actionWidth;
                    if (grid.ColumnStyles[2].Width != buttonWidth) grid.ColumnStyles[2].Width = buttonWidth;
                    if (grid.ColumnStyles[3].Width != buttonWidth) grid.ColumnStyles[3].Width = buttonWidth;
                    // Width-constrained labels grow vertically for English or
                    // high DPI instead of stretching another column offscreen.
                    foreach (Control control in grid.Controls)
                    {
                        if (!(control is Label label)) continue;
                        int col = grid.GetColumn(control);
                        if (col != 0 || grid.GetColumnSpan(control) != 1) continue;
                        var max = new Size(Math.Max(1, actionWidth - label.Margin.Horizontal - 1), 0);
                        if (label.MaximumSize != max) label.MaximumSize = max;
                    }
                    // An autosized docked TableLayoutPanel can retain its measured
                    // height from a previous viewport and give the entire excess to
                    // the last row. Give it one exact, freshly measured row height
                    // per row instead; wrapped localized labels still grow naturally.
                    var heights = new int[grid.RowCount];
                    int keyWidth = Math.Max(1, grid.ClientSize.Width - actionWidth - buttonWidth * 2);
                    int[] widths = { actionWidth, keyWidth, buttonWidth, buttonWidth };
                    foreach (Control control in grid.Controls)
                    {
                        int row = grid.GetRow(control), col = grid.GetColumn(control);
                        if (row < 0 || row >= heights.Length || col < 0) continue;
                        int available = 0;
                        for (int i = col; i < Math.Min(widths.Length, col + grid.GetColumnSpan(control)); i++)
                            available += widths[i];
                        int availableInner = Math.Max(1, available - control.Margin.Horizontal);
                        int h = Math.Max(control.MinimumSize.Height,
                            control.GetPreferredSize(new Size(availableInner, 0)).Height);
                        heights[row] = Math.Max(heights[row], h + control.Margin.Vertical);
                    }
                    int totalHeight = 0;
                    for (int i = 0; i < heights.Length; i++)
                    {
                        int h = Math.Max(1, heights[i]);
                        while (grid.RowStyles.Count <= i) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
                        var style = grid.RowStyles[i];
                        if (style.SizeType != SizeType.Absolute) style.SizeType = SizeType.Absolute;
                        if (style.Height != h) style.Height = h;
                        totalHeight += h;
                    }
                    if (grid.Height != totalHeight) grid.Height = totalHeight;
                }
                finally { adjusting = false; }
            }
            grid.HandleCreated += (_, __) => UpdateColumns();
            grid.SizeChanged += (_, __) => UpdateColumns();
            grid.DpiChangedAfterParent += (_, __) => UpdateColumns();
            grid.ControlAdded += (_, __) => UpdateColumns();
            grid.ControlRemoved += (_, __) => UpdateColumns();
            grid.Layout += (_, __) => UpdateColumns();
            grid.CellPaint += (_, e) =>
            {
                // Each cell contributes to one quiet horizontal row rule.
                // No vertical grid or surrounding card is drawn.
                if (e.CellBounds.Height < 2 || e.Row == grid.RowCount - 1) return;
                using (var pen = new Pen(SettingsPalette.RowSeparator))
                    e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1,
                        e.CellBounds.Right, e.CellBounds.Bottom - 1);
            };
            return grid;
        }

        private static void AddShortcutTableHeader(TableLayoutPanel grid)
        {
            var action = NewSettingLabel(SR.T("Shortcut.ColumnAction", "Action"));
            action.Tag = "loc:Shortcut.ColumnAction";
            action.ForeColor = SettingsPalette.Muted;
            action.Margin = new Padding(0, 5, 8, 5);
            var assigned = NewSettingLabel(SR.T("Shortcut.ColumnKey", "Key assignment"));
            assigned.Tag = "loc:Shortcut.ColumnKey";
            assigned.ForeColor = SettingsPalette.Muted;
            assigned.Margin = new Padding(0, 5, 0, 5);
            grid.Controls.Add(action, 0, 0);
            grid.Controls.Add(assigned, 1, 0);
        }

        private static void ConfigureShortcutRow(TableLayoutPanel grid, int row, Label label,
            HotkeyPicker picker, Button reset, Button execute = null)
        {
            label.Anchor = AnchorStyles.Left;
            label.Margin = new Padding(0, 4, 10, 4);
            label.UseMnemonic = false;
            label.TabStop = false;
            picker.Dock = DockStyle.Fill;
            picker.TabIndex = (row - 1) * 3;
            picker.Margin = new Padding(0, 3, 7, 3);
            // The table owns the slot width; measure the button by its caption instead
            // of feeding back its current Dock.Fill height on every resize.
            reset.AutoSize = true;
            reset.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            reset.Dock = DockStyle.Fill;
            reset.Margin = new Padding(7, 3, 7, 3);
            reset.TabIndex = (row - 1) * 3 + 1;

            if (execute != null)
            {
                if (execute is SettingsActionButton action) action.OutlineAction = true;
                execute.AutoSize = true;
                execute.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                execute.Dock = DockStyle.Fill;
                execute.Margin = new Padding(7, 3, 7, 3);
                execute.TabIndex = (row - 1) * 3 + 2;
            }

            void SetAccessibleNames()
            {
                picker.AccessibleName = label.Text;
                reset.AccessibleName = string.Format(SR.T("Shortcut.ResetAction", "Reset {0}"), label.Text);
                if (execute != null)
                    execute.AccessibleName = string.Format(SR.T("Shortcut.ExecuteAction", "Run {0}"), label.Text);
            }
            label.TextChanged += (_, __) => SetAccessibleNames();
            SetAccessibleNames();
            grid.Controls.Add(label, 0, row);
            grid.Controls.Add(picker, 1, row);
            grid.Controls.Add(reset, 2, row);
            if (execute != null) grid.Controls.Add(execute, 3, row);
        }

        private static void AddGlobalShortcutRow(TableLayoutPanel grid, int row, Label label,
            HotkeyPicker picker, Button reset, Button execute)
        {
            ConfigureShortcutRow(grid, row, label, picker, reset, execute);
            // StyleSettingsPage wraps the original textbox before interaction.
            // No second input or alternate shortcut is introduced here.
        }

        private void AddEditableWindowShortcut(TableLayoutPanel grid, int row, WindowShortcutDefinition definition)
        {
            var label = NewSettingLabel(definition.Label);
            label.Tag = "loc:" + definition.LabelKey;
            var picker = new HotkeyPicker { ReadOnly = true, Dock = DockStyle.Fill };
            picker.Name = "windowShortcut" + definition.Action;
            picker.SetFromText(WindowShortcutMap.ToDisplayText(_windowShortcutDraft.GetKey(definition.Action)),
                WindowShortcutMap.ToSpec(definition.DefaultKey));
            picker.ValidateCandidate = candidate => ValidateWindowShortcut(definition.Action, candidate);
            picker.HotkeyPicked += (_, __) => ApplyWindowShortcut(definition, picker.Value);

            var reset = new SettingsActionButton { Text = "Reset", Tag = "loc:Text.ResetDefault" };
            reset.Click += (_, __) => ApplyWindowShortcut(definition, WindowShortcutMap.ToSpec(definition.DefaultKey));
            _windowShortcutPickers.Add(definition.Action, picker);
            ConfigureShortcutRow(grid, row, label, picker, reset);
            SettingsFieldFrame.TryWrap(picker);
        }

        private static void AddFixedShortcut(TableLayoutPanel grid, int row, string resource, string fallback, string key)
        {
            var action = NewSettingLabel(SR.T(resource, fallback));
            action.Tag = "loc:" + resource;
            action.Margin = new Padding(0, 7, 10, 7);
            action.TabStop = false;
            action.UseMnemonic = false;
            var reference = NewSettingLabel(key);
            reference.Margin = new Padding(0, 7, 0, 7);
            reference.TabStop = false;
            reference.UseMnemonic = false;
            reference.AccessibleRole = AccessibleRole.StaticText;
            reference.AccessibleName = action.Text + ": " + key;
            action.TextChanged += (_, __) => reference.AccessibleName = action.Text + ": " + key;
            grid.Controls.Add(action, 0, row);
            grid.Controls.Add(reference, 1, row);
            grid.SetColumnSpan(reference, 3);
        }

        private static void AddWindowShortcutNote(TableLayoutPanel grid, int row, string resource, string fallback)
        {
            var note = new Label
            {
                Text = SR.T(resource, fallback), Tag = "loc:" + resource,
                AutoSize = true, Dock = DockStyle.Top, TabStop = false,
                Margin = new Padding(0, 6, 0, 6), ForeColor = SettingsPalette.Muted
            };
            grid.Controls.Add(note, 0, row);
            grid.SetColumnSpan(note, grid.ColumnCount);
            void SetWidth()
            {
                var maximum = new Size(Math.Max(160, grid.ClientSize.Width - 4), 0);
                if (note.MaximumSize != maximum) note.MaximumSize = maximum;
            }
            grid.SizeChanged += (_, __) => SetWidth();
            SetWidth();
        }

        // Rows are built off-tree in small batches, so WinForms can process
        // navigation and input between batches without partially showing a scope.
        private IEnumerable<int> PrepareWindowShortcutRows(TableLayoutPanel grid,
            WindowShortcutDefinition[] definitions, bool includeResetAll)
        {
            grid.SuspendLayout();
            try
            {
                AddShortcutTableHeader(grid);
                for (int i = 0; i < definitions.Length; i++)
                {
                    AddEditableWindowShortcut(grid, i + 1, definitions[i]);
                    if ((i + 1) % 4 == 0) yield return i;
                }
                if (includeResetAll)
                {
                    AddWindowShortcutNote(grid, definitions.Length + 1, "Shortcut.WindowReservedNote",
                        "Esc closes a capture window, or exits annotation or text selection mode. The default Ctrl+0 and Ctrl+9 also work on the numeric keypad. Changes apply when you save settings.");
                    var resetAll = new SettingsActionButton
                    {
                        Text = SR.T("Shortcut.ResetWindowAll", "Reset all window shortcuts"),
                        Tag = "loc:Shortcut.ResetWindowAll", AutoSize = true, Anchor = AnchorStyles.Right,
                        TabIndex = definitions.Length * 3
                    };
                    resetAll.Click += (_, __) => ResetWindowShortcuts();
                    grid.Controls.Add(resetAll, 1, definitions.Length + 2);
                    grid.SetColumnSpan(resetAll, 3);
                }
                yield return definitions.Length;
            }
            finally { grid.ResumeLayout(false); }
        }
        private IEnumerable<int> PrepareShortcutsTab()
        {
            var stack = _shortcutStack;
            _windowShortcutDraft = WindowShortcutMap.Current;
            var cards = new List<GroupBox>();
            bool attached = false;
            bool oldEnabled = stack.Enabled;
            stack.Enabled = false;
            try
            {
                grpShortcutsWindowOps = NewGroup("Window operations");
                cards.Add(grpShortcutsWindowOps);
                SetQuietSection(grpShortcutsWindowOps);
                LimitShortcutSectionWidth(grpShortcutsWindowOps);
                grpShortcutsWindowOps.SuspendLayout();
                grpShortcutsWindowOps.Tag = "loc:Text.WindowOperation";
                var windowDefinitions = WindowShortcutMap.Definitions.Where(d => d.Action < WindowShortcutAction.MoveLeft || d.Action == WindowShortcutAction.SelectText).ToArray();
                var windowRows = NewShortcutGrid(windowDefinitions.Length + 3);
                grpShortcutsWindowOps.Controls.Add(windowRows);
                foreach (int step in PrepareWindowShortcutRows(windowRows, windowDefinitions, true))
                    yield return step;
                Localizer.Apply(grpShortcutsWindowOps);
                grpShortcutsWindowOps.ResumeLayout(false);
                yield return 0;

                var movement = NewGroup("Window movement");
                cards.Add(movement);
                SetQuietSection(movement);
                LimitShortcutSectionWidth(movement);
                movement.SuspendLayout();
                movement.Tag = "loc:Shortcut.WindowMovement";
                var moveDefinitions = WindowShortcutMap.Definitions.Where(d => d.Action >= WindowShortcutAction.MoveLeft && d.Action <= WindowShortcutAction.FastMoveDown).ToArray();
                var moveRows = NewShortcutGrid(moveDefinitions.Length + 1);
                movement.Controls.Add(moveRows);
                foreach (int step in PrepareWindowShortcutRows(moveRows, moveDefinitions, false))
                    yield return step;
                Localizer.Apply(movement);
                movement.ResumeLayout(false);
                yield return 0;

                grpShortcutsCaptureOps = NewGroup("Capture operations");
                cards.Add(grpShortcutsCaptureOps);
                SetQuietSection(grpShortcutsCaptureOps);
                LimitShortcutSectionWidth(grpShortcutsCaptureOps);
                grpShortcutsCaptureOps.SuspendLayout();
                grpShortcutsCaptureOps.Tag = "loc:Text.CaptureOptionSetting";
                var captureRows = NewShortcutGrid(4);
                captureRows.SuspendLayout();
                AddShortcutTableHeader(captureRows);
                AddFixedShortcut(captureRows, 1, "Text.ToggleGuide", "Toggle guide lines", "Alt");
                AddFixedShortcut(captureRows, 2, "Text.SquareCrop", "Square crop", "Shift");
                AddFixedShortcut(captureRows, 3, "Text.Snap", "Snap", "Ctrl");
                grpShortcutsCaptureOps.Controls.Add(captureRows);
                Localizer.Apply(grpShortcutsCaptureOps);
                captureRows.ResumeLayout(false);
                grpShortcutsCaptureOps.ResumeLayout(false);
                yield return 0;

                var textSelection = NewGroup("Text selection mode");
                cards.Add(textSelection);
                SetQuietSection(textSelection);
                LimitShortcutSectionWidth(textSelection);
                textSelection.SuspendLayout();
                textSelection.Tag = "loc:Shortcut.TextSelectionScope";
                var textRows = NewShortcutGrid(5);
                textRows.SuspendLayout();
                AddWindowShortcutNote(textRows, 0, "Shortcut.TextSelectionScopeNote",
                    "These fixed keys apply only while selecting text, not to normal capture window operations.");
                AddFixedShortcut(textRows, 1, "TextSelection.Copy", "Copy selected text", "Ctrl + C");
                AddFixedShortcut(textRows, 2, "TextSelection.SelectAll", "Select all", "Ctrl + A");
                AddFixedShortcut(textRows, 3, "Shortcut.TextSelectionExtend", "Extend selection", "Shift + Left / Right");
                AddFixedShortcut(textRows, 4, "TextSelection.Exit", "Exit text selection", "Esc");
                textSelection.Controls.Add(textRows);
                Localizer.Apply(textSelection);
                textRows.ResumeLayout(false);
                textSelection.ResumeLayout(false);
                yield return 0;
                // Attach in bounded slices behind the loading overlay; the
                // entire stack stays disabled until all rows are ready.
                // Re-localize if the language changed during preparation.
                stack.SuspendLayout();
                try
                {
                    foreach (var card in cards)
                    {
                        card.SuspendLayout();
                        StyleSettingsCard(card);
                        card.ResumeLayout(false);
                        stack.Controls.Add(card, 0, stack.GetRow(grpHotkey) + cards.IndexOf(card) + 1);
                        yield return 0;
                    }
                    attached = true;
                }
                finally { stack.ResumeLayout(false); }
            }
            finally
            {
                if (!attached)
                {
                    foreach (var card in cards)
                        if (!card.IsDisposed) { card.Parent?.Controls.Remove(card); card.Dispose(); }
                    _windowShortcutPickers.Clear();
                    _windowShortcutDraft = null;
                }
                if (!stack.IsDisposed) stack.Enabled = oldEnabled;
            }
        }
    }
}
