using Kiritori.Helpers;
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Kiritori
{
    // The editable/native window remains the real control. The frame is just
    // layout, padding and focus chrome; never clone a binding or steal focus.
    internal sealed class SettingsFieldFrame : Panel
    {
        internal Control Input { get; private set; }
        private int _logicalPreferredWidth;
        private readonly Label _associatedLabel;
        private int _preferredHeight;
        private int _nativeHeight;
        private Panel _comboClip;
        private Control _spinnerButtons;
        private Color Fill => !Input.Enabled
            ? SettingsPalette.Disabled
            : Input is TextBox text && text.ReadOnly && !(text is HotkeyPicker) && !(text.FindForm() is HotkeyCaptureDialog)
                ? SettingsPalette.ReadOnly
                : SettingsPalette.Card;

        internal SettingsFieldFrame(Control input, Label associatedLabel)
        {
            Input = input ?? throw new ArgumentNullException(nameof(input));
            _associatedLabel = associatedLabel;
            _logicalPreferredWidth = Math.Max(24, (int)Math.Round(Math.Max(input.Width, input.MinimumSize.Width) * 96f / Math.Max(96, input.DeviceDpi)));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            AccessibleRole = AccessibleRole.Pane;
            AutoSize = false;
            // These properties are assigned before reparenting so the table or
            // flow sees the same sizing and keyboard order as the original.
            Dock = input.Dock;
            if (Dock == DockStyle.None) Anchor = input.Anchor;
            Margin = input.Margin;
            MaximumSize = new Size(input.MaximumSize.Width, 0);
            MinimumSize = new Size(input.MinimumSize.Width, 0);
            TabIndex = input.TabIndex;
            Size = new Size(input.Width, Math.Max(input.Height, 32));
            BackColor = SettingsPalette.Card;
        }

        internal void AttachInput()
        {
            Input.Dock = DockStyle.None;
            Input.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            Input.Margin = new Padding(0);
            Input.MaximumSize = Size.Empty;
            Input.MinimumSize = Size.Empty;
            if (Input is TextBox text)
            {
                text.BorderStyle = BorderStyle.None;
                // HotkeyPicker is ReadOnly to intercept keys, but is editable
                // through its native KeyDown path; do not dim it.
                text.ReadOnlyChanged += InputStateChanged;
            }
            else if (Input is ComboBox combo)
            {
                combo.FlatStyle = FlatStyle.Flat;
                // Keep the native combo, dropdown and keyboard behavior.
                // Owner draw affects only list/text rendering and item height.
                if (combo.DropDownStyle == ComboBoxStyle.DropDownList && combo.DrawMode == DrawMode.Normal)
                {
                    combo.DrawMode = DrawMode.OwnerDrawFixed;
                    combo.DrawItem += DrawComboItem;
                }
            }
            else if (Input is NumericUpDown number)
            {
                number.BorderStyle = BorderStyle.None;
                // Keep the existing WinForms UpDownButtons control (including
                // its capture, repeat, keyboard and accessibility behavior).
                _spinnerButtons = number.Controls.Cast<Control>().FirstOrDefault(c => !(c is TextBoxBase));
                if (_spinnerButtons != null)
                {
                    _spinnerButtons.Paint += PaintSpinnerButtons;
                    _spinnerButtons.MouseMove += SpinnerMouseChanged;
                    _spinnerButtons.MouseDown += SpinnerMouseChanged;
                    _spinnerButtons.MouseUp += SpinnerMouseChanged;
                    _spinnerButtons.MouseLeave += SpinnerStateChanged;
                    _spinnerButtons.EnabledChanged += SpinnerStateChanged;
                }
            }

            Input.Enter += InputStateChanged;
            Input.Leave += InputStateChanged;
            Input.EnabledChanged += InputStateChanged;
            Input.FontChanged += InputFontChanged;
            if (Input is HotkeyPicker) Input.TextChanged += ShortcutCaptionChanged;
            if (_associatedLabel != null && string.IsNullOrEmpty(Input.AccessibleName))
            {
                _associatedLabel.TextChanged += AssociatedLabelChanged;
                AssociatedLabelChanged(null, EventArgs.Empty);
            }
            if (Input is ComboBox)
            {
                // Clip the native square border inside a small viewport. Unlike
                // an owner-painted faux combo, the native dropdown remains in
                // charge of all selection, popup, wheel and keyboard behavior.
                _comboClip = new Panel { TabStop = false, Margin = new Padding(0), BackColor = Fill };
                Controls.Add(_comboClip);
                _comboClip.Controls.Add(Input);
            }
            else Controls.Add(Input);
            RecalculateHeight();
            RefreshTheme();
        }

        private int Scale(int v) => Math.Max(1, (int)Math.Round(v * DeviceDpi / 96f));

        private void RecalculateHeight()
        {
            if (Input == null || Input.IsDisposed) return;
            MeasureShortcutCaption();
            if (Input is ComboBox combo && combo.DrawMode == DrawMode.OwnerDrawFixed)
                combo.ItemHeight = Math.Max(Input.Font.Height + Scale(6), Scale(23));
            _nativeHeight = Input.PreferredSize.Height;
            _preferredHeight = Math.Max(Scale(34), _nativeHeight + Scale(Input is ComboBox ? 4 : 10));
            var minimum = new Size(MinimumSize.Width, _preferredHeight);
            if (MinimumSize != minimum) MinimumSize = minimum;
            if (Height != _preferredHeight) Height = _preferredHeight;
            LayoutInput();
            Invalidate();
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            return new Size(Math.Max(MinimumSize.Width, Scale(_logicalPreferredWidth)),
                Math.Max(_preferredHeight, Scale(34)));
        }

        // Flow-layout controls can size to localized content in physical pixels.
        // Store the equivalent logical preference once, avoiding a second DPI scale.
        internal void SetContentWidth(int physicalWidth)
        {
            int width = Math.Max(Math.Max(1, MinimumSize.Width), physicalWidth);
            _logicalPreferredWidth = Math.Max(1, (int)Math.Round(width * 96f / Math.Max(96, DeviceDpi)));
            if (Width != width) Width = width;
        }

        private int _shortcutCaptionWidth;
        private void MeasureShortcutCaption()
        {
            if (Input is HotkeyPicker)
                _shortcutCaptionWidth = TextRenderer.MeasureText(Input.Text ?? string.Empty, Input.Font,
                    new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
        }
        // Prioritize the actual key sequence at every width/DPI. When room
        // is limited remove the quiet hint first, then the decorative icon.
        private bool ShowShortcutIcon => Input is HotkeyPicker && Width >= _shortcutCaptionWidth + Scale(44);
        private bool ShowShortcutHint => Input is HotkeyPicker && Width >= _shortcutCaptionWidth + Scale(91);

        private void LayoutInput()
        {
            if (Input == null || Input.Parent == null || IsDisposed) return;
            Cursor = Input.Cursor;
            int height = Math.Max(1, _nativeHeight);
            if (_comboClip != null)
            {
                int inset = SystemInformation.HighContrast ? 0 : Scale(2);
                int padding = Scale(3);
                var viewport = new Rectangle(padding, Math.Max(1, (Height - height + inset * 2) / 2),
                    Math.Max(1, Width - padding * 2), Math.Max(1, height - inset * 2));
                if (_comboClip.Bounds != viewport) _comboClip.Bounds = viewport;
                var comboBounds = new Rectangle(-inset, -inset, viewport.Width + inset * 2, height);
                if (Input.Bounds != comboBounds) Input.Bounds = comboBounds;
            }
            else
            {
                int padding = Scale(8);
                int left = ShowShortcutIcon ? Scale(29) : padding;
                int right = ShowShortcutHint ? Scale(55) : padding;
                var bounds = new Rectangle(left, Math.Max(1, (Height - height) / 2),
                    Math.Max(1, Width - left - right), height);
                if (Input.Bounds != bounds) Input.Bounds = bounds;
            }
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); LayoutInput(); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RecalculateHeight(); RefreshTheme(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); RecalculateHeight(); }

        private void AssociatedLabelChanged(object sender, EventArgs e)
        {
            if (!Input.IsDisposed) Input.AccessibleName = _associatedLabel.Text;
        }
        private void InputFontChanged(object sender, EventArgs e) => RecalculateHeight();
        private void ShortcutCaptionChanged(object sender, EventArgs e) { MeasureShortcutCaption(); LayoutInput(); Invalidate(); }
        private void InputStateChanged(object sender, EventArgs e) => UpdateInputState();
        internal void RefreshTheme()
        {
            if (Input is ComboBox combo && combo.FlatStyle != FlatStyle.Standard)
                combo.FlatStyle = FlatStyle.Standard;
            ThemeColors.ApplyNativeTheme(Input);
            foreach (Control child in Input.Controls) ThemeColors.ApplyNativeTheme(child);
            UpdateInputState();
            LayoutInput(); // High Contrast changes the combo clip inset.
            _spinnerButtons?.Invalidate();
        }
        private void UpdateInputState()
        {
            if (Input == null || Input.IsDisposed) return;
            var fill = Fill;
            var fore = Input.Enabled ? SettingsPalette.Text : SettingsPalette.Muted;
            if (Input.ForeColor != fore) Input.ForeColor = fore;
            if (Input.BackColor != fill) Input.BackColor = fill;
            if (_comboClip != null && _comboClip.BackColor != fill) _comboClip.BackColor = fill;
            Invalidate();
        }

        private void SpinnerMouseChanged(object sender, MouseEventArgs e) => SpinnerStateChanged(sender, e);
        private void SpinnerStateChanged(object sender, EventArgs e)
        {
            if (ThemeColors.IsDark) _spinnerButtons?.Invalidate();
        }

        private void PaintSpinnerButtons(object sender, PaintEventArgs e)
        {
            if (!ThemeColors.IsDark || _spinnerButtons == null) return;
            var button = _spinnerButtons;
            var bounds = button.ClientRectangle;
            if (bounds.Width < 4 || bounds.Height < 4) return;
            var g = e.Graphics;
            var cursor = button.PointToClient(Cursor.Position);
            int half = bounds.Height / 2;
            using (var brush = new SolidBrush(Fill)) g.FillRectangle(brush, bounds);
            for (int i = 0; i < 2; i++)
            {
                var part = new Rectangle(0, i == 0 ? 0 : half, bounds.Width, i == 0 ? half : bounds.Height - half);
                if (button.Enabled && part.Contains(cursor))
                {
                    using (var brush = new SolidBrush((Control.MouseButtons & MouseButtons.Left) != 0
                        ? SettingsPalette.Selection : SettingsPalette.Hover)) g.FillRectangle(brush, part);
                }
                float x = part.Left + part.Width / 2f, y = part.Top + part.Height / 2f;
                float dx = Math.Max(2f, Math.Min(part.Width / 4f, Scale(3))), dy = Math.Max(1f, Math.Min(part.Height / 4f, Scale(2)));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(button.Enabled ? SettingsPalette.Text : SettingsPalette.Muted, Math.Max(1f, Scale(1))))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    float direction = i == 0 ? 1f : -1f;
                    g.DrawLines(pen, new[] { new PointF(x-dx,y+dy*direction), new PointF(x,y-dy*direction), new PointF(x+dx,y+dy*direction) });
                }
            }
            using (var pen = new Pen(SettingsPalette.Border))
            {
                g.DrawLine(pen, 0, 0, 0, bounds.Height);
                g.DrawLine(pen, 0, half, bounds.Width - 1, half);
            }
        }

        private void DrawComboItem(object sender, DrawItemEventArgs e)
        {
            var combo = (ComboBox)sender;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool selected = !edit && (e.State & DrawItemState.Selected) != 0;
            var back = selected ? SettingsPalette.Selection : combo.Enabled ? SettingsPalette.Card : SettingsPalette.Disabled;
            var fore = selected && SystemInformation.HighContrast ? SystemColors.HighlightText : combo.Enabled ? SettingsPalette.Text : SettingsPalette.Muted;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            string text = e.Index >= 0 && e.Index < combo.Items.Count ? combo.GetItemText(combo.Items[e.Index]) : combo.Text;
            var rect = Rectangle.Inflate(e.Bounds, -Scale(4), 0);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            flags |= combo.RightToLeft == RightToLeft.Yes
                ? TextFormatFlags.RightToLeft | TextFormatFlags.Right : TextFormatFlags.Left;
            TextRenderer.DrawText(e.Graphics, text, combo.Font, rect, fore, flags);
            if (!edit && (e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Input.Enabled) return;
            Input.Focus();
            if (Input is HotkeyPicker picker) { picker.OpenPicker(); return; }
            if (Input is ComboBox combo && combo.DropDownStyle == ComboBoxStyle.DropDownList && !combo.DroppedDown)
                combo.DroppedDown = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? SettingsPalette.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
            using (var path = SettingsPalette.Rounded(bounds, Scale(5)))
            using (var brush = new SolidBrush(Fill))
            using (var pen = new Pen(Input.ContainsFocus ? SettingsPalette.Accent : SettingsPalette.Border, Input.ContainsFocus ? Scale(2) : 1))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            if (ShowShortcutIcon)
            {
                int size = Scale(14);
                var glyph = new Rectangle(Scale(8), Math.Max(0, (Height - size) / 2), size, size);
                UiIcon.Draw(g, glyph, UiIconKind.Keyboard, SettingsPalette.Muted, size);
            }
            if (ShowShortcutHint)
            {
                using (var hint = UiFont.Create(Math.Max(8f, Input.Font.SizeInPoints - 1f)))
                {
                    var rect = new Rectangle(Math.Max(0, Width - Scale(53)), 0, Scale(45), Height);
                    TextRenderer.DrawText(g, SR.T("Shortcut.EditHint", "Change"), hint, rect,
                        SettingsPalette.Muted, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && Input != null)
            {
                Input.Enter -= InputStateChanged;
                Input.Leave -= InputStateChanged;
                Input.EnabledChanged -= InputStateChanged;
                Input.FontChanged -= InputFontChanged;
                if (Input is HotkeyPicker) Input.TextChanged -= ShortcutCaptionChanged;
                if (Input is TextBox text) text.ReadOnlyChanged -= InputStateChanged;
                if (Input is ComboBox combo) combo.DrawItem -= DrawComboItem;
                if (_associatedLabel != null) _associatedLabel.TextChanged -= AssociatedLabelChanged;
                if (_spinnerButtons != null)
                {
                    _spinnerButtons.Paint -= PaintSpinnerButtons;
                    _spinnerButtons.MouseMove -= SpinnerMouseChanged;
                    _spinnerButtons.MouseDown -= SpinnerMouseChanged;
                    _spinnerButtons.MouseUp -= SpinnerMouseChanged;
                    _spinnerButtons.MouseLeave -= SpinnerStateChanged;
                    _spinnerButtons.EnabledChanged -= SpinnerStateChanged;
                }
            }
            base.Dispose(disposing);
        }

        internal static bool TryWrap(Control field)
        {
            if (field == null || field.IsDisposed || field.Parent is SettingsFieldFrame || field.Parent?.Parent is SettingsFieldFrame ||
                !(field is TextBox || field is ComboBox || field is NumericUpDown)) return false;
            var parent = field.Parent;
            if (!(parent is TableLayoutPanel) && !(parent is FlowLayoutPanel)) return false;
            // Multiline/rich-text controls are document surfaces, not fields.
            if (field is TextBox t && t.Multiline) return false;
            var table = parent as TableLayoutPanel;
            var position = table?.GetCellPosition(field) ?? new TableLayoutPanelCellPosition(-1, -1);
            int rowSpan = table?.GetRowSpan(field) ?? 1;
            int colSpan = table?.GetColumnSpan(field) ?? 1;
            var label = FindLabel(field, parent);
            int childIndex = parent.Controls.GetChildIndex(field);
            var flow = parent as FlowLayoutPanel;
            bool flowBreak = flow?.GetFlowBreak(field) ?? false;
            BindingContext binding = field.BindingContext;
            var frame = new SettingsFieldFrame(field, label);
            if (table != null)
            {
                frame.Margin = new Padding(0, 3, 0, 3);
                if (field.Dock == DockStyle.None) frame.Anchor = field.Anchor == AnchorStyles.Right ? AnchorStyles.Right : AnchorStyles.Left;
            }
            parent.SuspendLayout();
            try
            {
                parent.Controls.Remove(field);
                if (table != null)
                {
                    table.Controls.Add(frame, position.Column, position.Row);
                    table.SetRowSpan(frame, rowSpan);
                    table.SetColumnSpan(frame, colSpan);
                }
                else parent.Controls.Add(frame);
                parent.Controls.SetChildIndex(frame, Math.Min(childIndex, parent.Controls.Count - 1));
                if (flow != null) flow.SetFlowBreak(frame, flowBreak);
                if (binding != null) frame.BindingContext = binding;
                frame.AttachInput();
            }
            finally { parent.ResumeLayout(false); }
            return true;
        }

        private static Label FindLabel(Control field, Control parent)
        {
            Control child = field;
            while (parent != null)
            {
                if (parent is TableLayoutPanel table)
                {
                    var position = table.GetCellPosition(child);
                    for (int col = position.Column - 1; col >= 0; col--)
                        if (table.GetControlFromPosition(col, position.Row) is Label label)
                            return label;
                }
                else if (!(parent is FlowLayoutPanel)) break;
                child = parent;
                parent = parent.Parent;
            }
            return null;
        }
    }

    public partial class PrefForm
    {
        private void StyleSettingsFields(Control root)
        {
            if (root == null || root.IsDisposed) return;
            foreach (Control control in root.Controls.Cast<Control>().ToArray())
            {
                if (control is SettingsFieldFrame || control is DataGridView || control is RichTextBox) continue;
                if (SettingsFieldFrame.TryWrap(control)) continue;
                if (control.Parent is FlowLayoutPanel && (control is Label || control is CheckBox))
                    control.Anchor = AnchorStyles.Left;
                if (control is Button button && !(button is SettingsExternalLinkButton))
                {
                    button.FlatStyle = FlatStyle.Flat;
                    button.FlatAppearance.BorderColor = SettingsPalette.Border;
                    if (button.Parent is FlowLayoutPanel) button.Anchor = AnchorStyles.Left;
                    button.MinimumSize = new Size(button.MinimumSize.Width,
                        Math.Max(button.MinimumSize.Height, (int)Math.Round(34 * button.DeviceDpi / 96f)));
                }
                if (control.HasChildren) StyleSettingsFields(control);
            }
        }

        private void StyleSettingsCard(Control card)
        {
            var batch = new System.Collections.Generic.List<Control>();
            SuspendTabLayout(card, batch);
            try
            {
                StyleSettingsFields(card);
                Localizer.Apply(card);
                ThemeColors.ApplyTree(card);
            }
            finally { ResumeTabLayout(batch); }
        }

        private void StyleSettingsPage(TabPage page)
        {
            // Styling can reparent native input windows and activate bindings.
            // Do this once before interaction; do not fire language/setting
            // handlers if a native selection is refreshed during the transfer.
            bool previous = _loadingUi;
            _loadingUi = true;
            var batch = new System.Collections.Generic.List<Control>();
            SuspendTabLayout(page, batch);
            try { StyleSettingsFields(page); ThemeColors.ApplyTree(page); }
            finally { _loadingUi = previous; ResumeTabLayout(batch); }
        }
    }
}
