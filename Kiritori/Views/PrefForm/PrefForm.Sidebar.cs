using Kiritori.Helpers;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Kiritori
{
    // Keep the existing native selection lifecycle and lazy pages, but render
    // navigation outside the page viewport so headers cannot scroll or wrap.
    internal sealed class SidebarPageHost : TabControl
    {
        private const int TcmAdjustRect = 0x1328;
        public SidebarPageHost()
        {
            Appearance = TabAppearance.FlatButtons;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(1, 1);
            Padding = new Point(0, 0);
            TabStop = false;
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == TcmAdjustRect && !DesignMode)
            {
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
    }

    internal static class SettingsPalette
    {
        internal static Color Canvas => ThemeColors.Choose(SystemColors.Window, Color.FromArgb(248, 249, 251), Color.FromArgb(32, 33, 36));
        internal static Color Sidebar => ThemeColors.Choose(SystemColors.Control, Color.FromArgb(239, 242, 246), Color.FromArgb(39, 41, 45));
        internal static Color Card => ThemeColors.Choose(SystemColors.Window, SystemColors.Window, Color.FromArgb(47, 49, 54));
        internal static Color Border => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(218, 222, 228), Color.FromArgb(79, 82, 90));
        internal static Color RowSeparator => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(237, 240, 242), Color.FromArgb(69, 72, 79));
        internal static Color Accent => ThemeColors.Choose(SystemColors.Highlight, Color.FromArgb(0, 103, 192), Color.FromArgb(81, 153, 230));
        internal static Color Selection => ThemeColors.Choose(SystemColors.Highlight, Color.FromArgb(217, 234, 250), Color.FromArgb(47, 70, 98));
        internal static Color Hover => ThemeColors.Choose(SystemColors.ControlLight, Color.FromArgb(229, 234, 241), Color.FromArgb(60, 63, 70));
        internal static Color Text => ThemeColors.Choose(SystemColors.WindowText, SystemColors.ControlText, Color.FromArgb(235, 237, 240));
        internal static Color Muted => ThemeColors.Choose(SystemColors.GrayText, SystemColors.GrayText, Color.FromArgb(177, 184, 194));
        internal static Color ReadOnly => ThemeColors.Choose(SystemColors.Window, Color.FromArgb(247, 249, 251), Color.FromArgb(41, 43, 48));
        internal static Color Disabled => ThemeColors.Choose(SystemColors.Control, SystemColors.Control, Color.FromArgb(57, 59, 64));
        internal static Color OnAccent => ThemeColors.Choose(SystemColors.HighlightText, Color.White, Color.FromArgb(15, 29, 47));
        internal static Color Link => ThemeColors.Choose(SystemColors.HotTrack, Color.FromArgb(0, 103, 192), Color.FromArgb(132, 190, 255));
        internal static Color Warning => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(157, 63, 0), Color.FromArgb(255, 190, 118));
        internal static GraphicsPath Rounded(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            if (rect.Width <= 0 || rect.Height <= 0) return path;
            int d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            if (d < 2) { path.AddRectangle(rect); return path; }
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    internal enum SettingsActionIcon { None, OpenImage, Copy, Folder, Delete, ScanText }

    // Retain Button's native click, dialog, mnemonic, focus and accessibility
    // behavior. Only its face is painted, consistently across settings pages.
    internal sealed class SettingsActionButton : Button
    {
        private bool _hover, _mouseDown, _keyDown, _selected, _primary, _outline, _isDefault;
        private SettingsActionIcon _actionIcon;
        private bool _stackIcon;

        internal SettingsActionIcon ActionIcon
        {
            get => _actionIcon;
            set { if (_actionIcon == value) return; _actionIcon = value; Parent?.PerformLayout(this, "PreferredSize"); Invalidate(); }
        }
        internal bool StackIcon
        {
            get => _stackIcon;
            set { if (_stackIcon == value) return; _stackIcon = value; Parent?.PerformLayout(this, "PreferredSize"); Invalidate(); }
        }
        internal bool PrimaryAction
        {
            get => _primary;
            set { _primary = value; RefreshAppearance(); }
        }
        internal bool SelectedAction
        {
            get => _selected;
            set { _selected = value; RefreshAppearance(); }
        }

        internal bool OutlineAction
        {
            get => _outline;
            set { _outline = value; RefreshAppearance(); }
        }

        public SettingsActionButton()        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 1;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            RefreshAppearance();
        }

        private int Scale(int logical) => Math.Max(1, (int)Math.Round(logical * DeviceDpi / 96f));
        private bool Highlighted => PrimaryAction || SelectedAction || OutlineAction;
        private static Color NeutralFill => ThemeColors.Choose(SystemColors.Control,
            Color.FromArgb(242, 244, 247), Color.FromArgb(61, 64, 70));
        private static Color NeutralBorder => ThemeColors.Choose(SystemColors.ControlText,
            Color.FromArgb(188, 195, 206), Color.FromArgb(91, 96, 106));
        private static Color NeutralHot => ThemeColors.Choose(SystemColors.ControlLight,
            Color.FromArgb(230, 234, 241), Color.FromArgb(73, 77, 85));
        private static Color NeutralPressed => ThemeColors.Choose(SystemColors.ControlDark,
            Color.FromArgb(214, 221, 232), Color.FromArgb(52, 55, 61));

        internal void RefreshAppearance()
        {
            UseVisualStyleBackColor = false;
            BackColor = !Enabled ? SettingsPalette.Disabled : PrimaryAction ? SettingsPalette.Accent :
                SelectedAction ? SettingsPalette.Selection : OutlineAction ? SettingsPalette.Card : NeutralFill;
            if (SystemInformation.HighContrast)
            {
                // Pair each system surface with its corresponding text color;
                // custom contrast themes can set ControlText and WindowText independently.
                ForeColor = !Enabled ? SystemColors.GrayText : PrimaryAction || SelectedAction ? SystemColors.HighlightText :
                    OutlineAction ? SystemColors.WindowText : SystemColors.ControlText;
                FlatAppearance.BorderColor = ForeColor;
            }
            else
            {
                ForeColor = !Enabled ? SettingsPalette.Muted : PrimaryAction ? SettingsPalette.OnAccent :
                    OutlineAction ? SettingsPalette.Link : SettingsPalette.Text;
                FlatAppearance.BorderColor = Enabled && Highlighted ? SettingsPalette.Accent : NeutralBorder;
            }
            FlatAppearance.MouseOverBackColor = NeutralHot;
            FlatAppearance.MouseDownBackColor = NeutralPressed;
            Invalidate();
        }

        private Size MeasureCaption()
        {
            return TextRenderer.MeasureText(Text ?? string.Empty, Font,
                new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
                (!UseMnemonic ? TextFormatFlags.NoPrefix : TextFormatFlags.Default));
        }

        // The native Button preferred size adds themed chrome and default padding,
        // but our face paints its own. Measure the full localized text directly
        // for icon actions so history rows use their available space efficiently.
        internal Size GetIconPreferredSize(bool stacked)
        {
            var text = MeasureCaption();
            int width = text.Width + Scale(20) + Padding.Horizontal;
            int height = Math.Max(Scale(32), text.Height + Scale(10)) + Padding.Vertical;
            if (stacked)
            {
                width = Math.Max(width, Scale(68));
                height = Math.Max(Scale(50), text.Height + Scale(32)) + Padding.Vertical;
            }
            else width += Scale(16) + Scale(5);
            return new Size(Math.Max(MinimumSize.Width, width), Math.Max(MinimumSize.Height, height));
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            if (ActionIcon != SettingsActionIcon.None)
                return GetIconPreferredSize(StackIcon);

            var preferred = base.GetPreferredSize(proposedSize);
            var text = MeasureCaption();
            return new Size(Math.Max(preferred.Width, text.Width + Scale(22) + Padding.Horizontal),
                Math.Max(preferred.Height, Math.Max(Scale(32), text.Height + Scale(10)) + Padding.Vertical));
        }

        protected override void OnMouseEnter(EventArgs e)
        { _hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e)
        { _hover = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        { if (e.Button == MouseButtons.Left) _mouseDown = true; base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        { if (e.Button == MouseButtons.Left) _mouseDown = false; base.OnMouseUp(e); Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e)
        { if (!Capture) _mouseDown = false; base.OnMouseCaptureChanged(e); Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e)
        { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) _keyDown = true; base.OnKeyDown(e); Invalidate(); }
        protected override void OnKeyUp(KeyEventArgs e)
        { if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) _keyDown = false; base.OnKeyUp(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e)
        { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e)
        { _keyDown = false; base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e)
        { if (!Enabled) _hover = _mouseDown = _keyDown = false; base.OnEnabledChanged(e); RefreshAppearance(); }
        public override void NotifyDefault(bool value)
        { base.NotifyDefault(value); _isDefault = value; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? SettingsPalette.Canvas);
            if (Width < 3 || Height < 3) return;
            bool pressed = Enabled && (_keyDown || _mouseDown && _hover);
            Color fill = BackColor, fore = ForeColor, border = FlatAppearance.BorderColor;
            if (Enabled && !SystemInformation.HighContrast)
            {
                if (OutlineAction && !PrimaryAction && !SelectedAction)
                {
                    if (pressed || _hover) fill = pressed ? SettingsPalette.Hover : SettingsPalette.Selection;
                }
                else if (Highlighted)
                {
                    if (pressed || _hover)
                    {
                        int amount = pressed ? -15 : 12;
                        if (PrimaryAction && ThemeColors.IsDark && pressed) amount = -7;
                        fill = Color.FromArgb(Math.Max(0, Math.Min(255, fill.R + amount)),
                            Math.Max(0, Math.Min(255, fill.G + amount)),
                            Math.Max(0, Math.Min(255, fill.B + amount)));
                    }
                }
                else if (pressed || _hover) fill = pressed ? NeutralPressed : NeutralHot;
            }
            if (Enabled && SystemInformation.HighContrast && (pressed || _hover))
            {
                fill = SystemColors.Highlight;
                fore = SystemColors.HighlightText;
                border = SystemColors.HighlightText;
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var face = new Rectangle(1, 1, Width - 3, Height - 3);
            using (var shape = SettingsPalette.Rounded(face, SystemInformation.HighContrast ? 1 : Scale(6)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, _isDefault && Enabled ? Scale(2) : 1))
            {
                g.FillPath(brush, shape);
                g.DrawPath(pen, shape);
            }

            var caption = Rectangle.Inflate(ClientRectangle, -Scale(9), -Scale(3));
            caption = Rectangle.FromLTRB(caption.Left + Padding.Left, caption.Top + Padding.Top,
                caption.Right - Padding.Right, caption.Bottom - Padding.Bottom);
            if (caption.Width < 1 || caption.Height < 1) return;
            int iconSize = Scale(StackIcon ? 18 : 16), gap = Scale(StackIcon ? 3 : 5);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter;
            if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            else if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;
            if (RightToLeft == RightToLeft.Yes) flags |= TextFormatFlags.RightToLeft;
            if (ActionIcon != SettingsActionIcon.None)
            {
                Rectangle icon;
                if (StackIcon && caption.Height >= iconSize + gap + Font.Height)
                {
                    int top = caption.Top + (caption.Height - iconSize - gap - Font.Height) / 2;
                    icon = new Rectangle(caption.Left + (caption.Width - iconSize) / 2, top, iconSize, iconSize);
                    caption = new Rectangle(caption.Left, icon.Bottom + gap, caption.Width, Font.Height);
                    DrawIcon(g, icon, fore);
                }
                else if (caption.Width >= iconSize + gap + Scale(20))
                {
                    int desired = TextRenderer.MeasureText(g, Text, Font, caption.Size, TextFormatFlags.SingleLine |
                        TextFormatFlags.NoPadding | (!UseMnemonic ? TextFormatFlags.NoPrefix : TextFormatFlags.Default)).Width;
                    int groupWidth = Math.Min(caption.Width, desired + iconSize + gap);
                    int left = caption.Left + (caption.Width - groupWidth) / 2;
                    int textWidth = groupWidth - iconSize - gap;
                    bool rtl = RightToLeft == RightToLeft.Yes;
                    icon = new Rectangle(rtl ? left + textWidth + gap : left,
                        caption.Top + (caption.Height - iconSize) / 2, iconSize, iconSize);
                    caption = new Rectangle(rtl ? left : icon.Right + gap, caption.Top, textWidth, caption.Height);
                    DrawIcon(g, icon, fore);
                }
            }
            if (caption.Width > 0 && caption.Height > 0)
                TextRenderer.DrawText(g, Text, Font, caption, fore, flags);
            if (Focused && ShowFocusCues && Enabled)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -Scale(4), -Scale(4)), fore, fill);
        }

        private void DrawIcon(Graphics g, Rectangle bounds, Color color)
        {
            UiIconKind kind;
            switch (ActionIcon)
            {
                case SettingsActionIcon.OpenImage: kind = UiIconKind.OpenImage; break;
                case SettingsActionIcon.Folder: kind = UiIconKind.Folder; break;
                case SettingsActionIcon.Copy: kind = UiIconKind.Copy; break;
                case SettingsActionIcon.Delete: kind = UiIconKind.Delete; break;
                case SettingsActionIcon.ScanText: kind = UiIconKind.ScanText; break;
                default: return;
            }
            UiIcon.Draw(g, bounds, kind, color, Math.Min(bounds.Width, bounds.Height));
        }
    }

    // Navigation and non-selecting sidebar commands use the same face,
    // DPI geometry and typography. Native control semantics remain separate.
    internal static class SettingsSidebarItemFace
    {
        internal static void Draw(Graphics g, Control item, UiIconKind icon, bool compact,
            bool selected, bool hover, bool showFocus)
        {
            int Scale(int v) => Math.Max(1, (int)Math.Round(v * item.DeviceDpi / 96f));
            int width = item.Width, height = item.Height;
            g.Clear(SettingsPalette.Sidebar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var fill = selected ? SettingsPalette.Selection :
                hover && item.Enabled ? SettingsPalette.Hover : SettingsPalette.Sidebar;
            var surface = new Rectangle(0, 1, Math.Max(1, width - 1), Math.Max(1, height - 2));
            using (var shape = SettingsPalette.Rounded(surface, Scale(6)))
            using (var brush = new SolidBrush(fill))
                g.FillPath(brush, shape);
            if (selected)
            {
                var marker = new Rectangle(0, Scale(8), Scale(3), Math.Max(1, height - Scale(16)));
                using (var shape = SettingsPalette.Rounded(marker, Scale(2)))
                using (var brush = new SolidBrush(SettingsPalette.Accent))
                    g.FillPath(brush, shape);
            }
            var foreground = !item.Enabled ? SettingsPalette.Muted :
                selected && SystemInformation.HighContrast ? SystemColors.HighlightText : SettingsPalette.Text;
            var iconBounds = compact ? item.ClientRectangle : new Rectangle(Scale(9), 0, Scale(30), height);
            UiIcon.Draw(g, iconBounds, icon, foreground, Scale(20));
            if (!compact)
                TextRenderer.DrawText(g, item.Text, item.Font, new Rectangle(Scale(43), 0, Math.Max(1, width - Scale(49)), height),
                    foreground, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (item.Focused && showFocus)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(item.ClientRectangle, -Scale(3), -Scale(3)), foreground, fill);
        }
    }

    internal sealed class SettingsNavButton : RadioButton
    {
        internal UiIconKind Icon { get; set; }
        public bool Compact { get; set; }
        private bool _hover;
        public SettingsNavButton()
        {
            Appearance = Appearance.Button;
            AutoCheck = false;
            AutoSize = false;
            UseMnemonic = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.RadioButton;
        }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
            => SettingsSidebarItemFace.Draw(e.Graphics, this, Icon, Compact, Checked, _hover, ShowFocusCues);
    }

    // Exit is an action, not a tab or radio selection. Button keeps native
    // keyboard activation, focus, UIA Invoke and PushButton accessibility.
    internal sealed class SettingsSidebarActionButton : Button
    {
        internal UiIconKind Icon { get; set; }
        private bool _compact, _hover;
        internal bool Compact
        {
            get => _compact;
            set { if (_compact == value) return; _compact = value; Invalidate(); }
        }
        public SettingsSidebarActionButton()
        {
            AutoSize = false;
            UseMnemonic = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.PushButton;
        }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e)
        { if (!Enabled) _hover = false; base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
            => SettingsSidebarItemFace.Draw(e.Graphics, this, Icon, Compact, false, _hover, ShowFocusCues);
    }

    // Link-styled native button: the text and vector icon are one activation target.
    internal sealed class SettingsExternalLinkButton : Button
    {
        private const TextFormatFlags CaptionFlags = TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        public SettingsExternalLinkButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            UseMnemonic = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Cursor = Cursors.Hand;
            Anchor = AnchorStyles.Left;
            AccessibleRole = AccessibleRole.Link;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        private int Scale(int logical) => Math.Max(1, (int)Math.Round(logical * DeviceDpi / 96f));

        private const int IconSize = 14, IconGap = 2;
        private static readonly Size Unbounded = new Size(int.MaxValue, int.MaxValue);

        // The no-context MeasureText overload ignores NoPadding; use the same
        // device context, font and flags as drawing to keep the icon beside the text.
        public override Size GetPreferredSize(Size proposedSize)
        {
            Size text;
            using (var underlined = new Font(Font, Font.Style | FontStyle.Underline))
            {
                if (IsHandleCreated)
                {
                    using (var graphics = CreateGraphics())
                        text = TextRenderer.MeasureText(graphics, Text, underlined, Unbounded, CaptionFlags);
                }
                else text = TextRenderer.MeasureText(Text, underlined, Unbounded, CaptionFlags);
            }
            return new Size(text.Width + Scale(1) + Scale(IconGap) + Scale(IconSize) + Scale(2),
                Math.Max(text.Height + Scale(2), Scale(16)));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Parent?.PerformLayout(this, "PreferredSize");
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Parent?.PerformLayout(this, "PreferredSize");
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var background = Parent?.BackColor ?? SettingsPalette.Card;
            var foreground = Enabled ? SettingsPalette.Link : SettingsPalette.Muted;
            g.Clear(background);
            int side = Scale(IconSize), gap = Scale(IconGap);
            int available = Math.Max(0, ClientSize.Width - side - gap - Scale(2));
            int textWidth;
            using (var underlined = new Font(Font, Font.Style | FontStyle.Underline))
            {
                var measured = TextRenderer.MeasureText(g, Text, underlined, Unbounded, CaptionFlags);
                textWidth = Math.Min(available, measured.Width + Scale(1));
                TextRenderer.DrawText(g, Text, underlined, new Rectangle(0, 0, textWidth, Height),
                    foreground, CaptionFlags | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            UiIcon.Draw(g, new Rectangle(textWidth + gap, 0, side, Height),
                UiIconKind.ExternalLink, foreground, side);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1), foreground, background);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    internal sealed class SettingsCard : GroupBox
    {
        internal bool QuietSection { get; set; }
        internal bool IdentitySection { get; set; }
        public SettingsCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = SettingsPalette.Card;
            Padding = new Padding(12);
            Margin = new Padding(0, 0, 0, 8);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? SettingsPalette.Canvas);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (QuietSection)
            {
                g.Clear(SettingsPalette.Card);
                int Scale(int n) => Math.Max(1, (int)Math.Round(n * DeviceDpi / 96f));
                using (var line = new Pen(SettingsPalette.Border))
                {
                    if (IdentitySection)
                    {
                        g.DrawLine(line, 0, Math.Max(0, Height - 1), Math.Max(0, Width - 1), Math.Max(0, Height - 1));
                    }
                    else if (!string.IsNullOrEmpty(Text))
                    {
                        using (var heading = UiFont.Create(Font.SizeInPoints, FontStyle.Bold))
                        {
                            var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
                                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
                            var bounds = new Rectangle(0, Scale(3), Math.Max(1, Width), Math.Max(Font.Height + 2, Scale(18)));
                            TextRenderer.DrawText(g, Text, heading, bounds, SettingsPalette.Text, flags);
                            int textWidth = TextRenderer.MeasureText(g, Text, heading,
                                new Size(int.MaxValue, int.MaxValue), flags).Width;
                            int left = Math.Min(Width, textWidth + Scale(12));
                            int lineY = bounds.Top + bounds.Height / 2;
                            if (left < Width) g.DrawLine(line, left, lineY, Width - 1, lineY);
                        }
                    }
                }
                return;
            }
            var caption = !string.IsNullOrEmpty(Text);
            int y = 1;
            var rect = new Rectangle(1, y, Math.Max(1, Width - 3), Math.Max(1, Height - y - 2));
            using (var path = SettingsPalette.Rounded(rect, Math.Max(3, DeviceDpi / 16)))
            using (var b = new SolidBrush(SettingsPalette.Card))
            using (var pen = new Pen(SettingsPalette.Border))
            {
                g.FillPath(b, path); g.DrawPath(pen, path);
            }
            if (caption)
            {
                using (var heading = UiFont.Create(Font.SizeInPoints, FontStyle.Bold))
                {
                    var bounds = new Rectangle(Padding.Left, Math.Max(7, (int)Math.Round(7 * DeviceDpi / 96f)), Math.Max(1, Width - Padding.Horizontal), Font.Height + 2);
                    TextRenderer.DrawText(g, Text, heading, bounds, SettingsPalette.Text,
                        TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
            }
        }
    }

    // Subclass the standard accessible CheckBox, preserving CheckedChanged,
    // data binding, native keyboard activation and disabled semantics.
    internal sealed class SettingsToggle : CheckBox
    {
        public SettingsToggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = true;
            UseMnemonic = false;
            Dock = DockStyle.Fill;
        }
        private int Scale(int x) => Math.Max(1, (int)Math.Round(x * DeviceDpi / 96f));
        public override Size GetPreferredSize(Size proposedSize)
        {
            var text = TextRenderer.MeasureText(Text ?? "", Font);
            return new Size(text.Width + Scale(70), Math.Max(text.Height + Scale(12), Scale(32)));
        }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? SettingsPalette.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int trackW = Scale(42), trackH = Scale(22);
            var track = new Rectangle(Math.Max(0, Width - trackW), Math.Max(0, (Height - trackH) / 2), trackW, trackH);
            var foreground = Enabled ? SettingsPalette.Text : SettingsPalette.Muted;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Math.Max(1, track.Left - Scale(9)), Height),
                foreground, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            Color trackColor = Checked && Enabled ? SettingsPalette.Accent : SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(170, 176, 183);
            using (var brush = new SolidBrush(trackColor))
            using (var path = SettingsPalette.Rounded(track, trackH / 2))
            using (var pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : trackColor))
            {
                g.FillPath(brush, path); g.DrawPath(pen, path);
            }
            int knob = Math.Max(1, trackH - Scale(6));
            using (var b = new SolidBrush(SystemInformation.HighContrast ? SystemColors.WindowText : Color.White))
                g.FillEllipse(b, Checked ? track.Right - knob - Scale(3) : track.Left + Scale(3), track.Top + Scale(3), knob, knob);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -1, -1));
        }
    }

    public partial class PrefForm
    {
        private TableLayoutPanel _captureStack;
        private TableLayoutPanel _shortcutStack;
        private TableLayoutPanel _sidebarShell;
        private TableLayoutPanel _sidebarMain;
        private FlowLayoutPanel _navigationFlow;
        private Label _pageTitle;
        private bool _sidebarCompact;
        private readonly Dictionary<TabPage, SettingsNavButton> _navButtons = new Dictionary<TabPage, SettingsNavButton>();
        private static TabPage NewPreferencePage(string title, string key) => new TabPage(title)
        {
            AutoScroll = true, Tag = "loc:" + key, BackColor = SettingsPalette.Canvas,
            UseVisualStyleBackColor = false, Padding = new Padding(0)
        };

        private static TableLayoutPanel AddPageStack(TabPage page)
        {
            var stack = NewStack();
            stack.Dock = DockStyle.Top;
            stack.BackColor = SettingsPalette.Canvas;
            stack.Padding = new Padding(16, 6, 16, 12);
            page.Controls.Add(stack);
            return stack;
        }

        // Same logical label/input boundary throughout form-based categories.
        // Absolute logical width avoids moving the input column as labels change language.
        private static void ConfigureSettingsColumns(TableLayoutPanel rows)
        {
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            void UpdateWidth()
            {
                int width = (int)Math.Round(200 * rows.DeviceDpi / 96f);
                if (rows.ColumnStyles[0].SizeType == SizeType.Absolute && rows.ColumnStyles[0].Width != width) rows.ColumnStyles[0].Width = width;
            }
            rows.HandleCreated += (_, __) => UpdateWidth();
            rows.DpiChangedAfterParent += (_, __) => UpdateWidth();
        }

        private static TableLayoutPanel NewSettingsRows(int columns)
        {
            var rows = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, ColumnCount = columns, GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                Padding = new Padding(0), Margin = new Padding(0), BackColor = SettingsPalette.Card
            };
            if (columns == 1) rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            else ConfigureSettingsColumns(rows);
            return rows;
        }

        // The redesigned pages use a quiet hierarchy, while the remaining
        // settings tabs retain their existing card appearance.
        private static void SetQuietSection(GroupBox group, bool identity = false)
        {
            if (!(group is SettingsCard card)) return;
            card.QuietSection = true;
            card.IdentitySection = identity;
            card.BackColor = SettingsPalette.Card;
            card.Padding = identity ? new Padding(0, 0, 0, 12) : new Padding(0, 2, 0, 4);
            card.Margin = new Padding(0, 0, 0, identity ? 13 : 12);
            card.Invalidate();
        }

        private static TableLayoutPanel NewGeneralRows(int separators)
        {
            var rows = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, ColumnCount = 2, GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                Padding = Padding.Empty, Margin = Padding.Empty, BackColor = SettingsPalette.Card
            };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 291));
            void SetColumnWidth()
            {
                int Scale(int n) => Math.Max(1, (int)Math.Round(n * rows.DeviceDpi / 96f));
                int available = rows.ClientSize.Width > 0 ? rows.ClientSize.Width : Scale(702);
                int target = Math.Min(Scale(291), Math.Max(Scale(145), (int)(available * .45)));
                if (rows.ColumnStyles[1].Width != target) rows.ColumnStyles[1].Width = target;
                foreach (Control child in rows.Controls)
                    if (child is Label label && rows.GetColumnSpan(label) == 1)
                    {
                        int maxWidth = Math.Max(Scale(60), available - target - label.Margin.Horizontal);
                        if (label.MaximumSize.Width != maxWidth) label.MaximumSize = new Size(maxWidth, 0);
                    }
            }
            rows.SizeChanged += (_, __) => SetColumnWidth();
            rows.HandleCreated += (_, __) => SetColumnWidth();
            rows.DpiChangedAfterParent += (_, __) => SetColumnWidth();
            if (separators > 0)
                rows.CellPaint += (_, e) =>
                {
                    if (e.Row >= separators || e.CellBounds.Height <= 0) return;
                    using (var pen = new Pen(SettingsPalette.RowSeparator))
                        e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1,
                            e.CellBounds.Right - 1, e.CellBounds.Bottom - 1);
                };
            return rows;
        }

        private static void PrepareGeneralStack(TableLayoutPanel stack, int maximumLogicalWidth)
        {
            stack.BackColor = SettingsPalette.Card;
            stack.Padding = new Padding(26, 4, 26, 12);
            void SetMaximum()
            {
                int max = Math.Max(1, (int)Math.Round(maximumLogicalWidth * stack.DeviceDpi / 96f));
                if (stack.MaximumSize.Width != max) stack.MaximumSize = new Size(max, 0);
            }
            stack.HandleCreated += (_, __) => SetMaximum();
            stack.DpiChangedAfterParent += (_, __) => SetMaximum();
            SetMaximum();
        }

        private void ArrangeSettingsPages(TableLayoutPanel general, TableLayoutPanel oldGrid, Label startupDescription)
        {
            general.SuspendLayout();
            PrepareGeneralStack(general, 782);
            var identity = NewGroup("");
            SetQuietSection(identity, true);

            // Compact identity: title, developer, copyright, then the two
            // distinct actual link controls (not a single pseudo-link).
            var formerInfo = labelAppName.Parent;
            var detail = NewSettingsRows(1);
            detail.Padding = Padding.Empty;
            picAppIcon.Size = new Size(100, 100);
            picAppIcon.Margin = new Padding(0, 2, 0, 0);
            picAppIcon.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            UiFont.Bind(labelAppName, 18f, FontStyle.Bold);
            labelAppName.Margin = new Padding(0, 0, 0, 2);
            labelSign.Margin = new Padding(0, 0, 0, 2);
            labelCopyRight.Margin = new Padding(0, 0, 0, 7);
            labelLinkWebsite.Margin = new Padding(0, 0, 15, 0);
            labelLinkLicenses.Margin = new Padding(0);
            labelLinkWebsite.Tag = "loc:Nav.Website";
            labelLinkWebsite.Text = SR.T("Nav.Website", "Official website");
            toolTip1.SetToolTip(labelLinkWebsite, "https://kiritori.ruhenheim.org");
            var metadata = new FlowLayoutPanel
            {
                AutoSize = true, WrapContents = true, Dock = DockStyle.Top,
                FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty,
                BackColor = SettingsPalette.Card
            };
            metadata.Controls.Add(labelLinkWebsite);
            metadata.Controls.Add(labelLinkLicenses);
            detail.Controls.Add(labelAppName, 0, 0);
            detail.Controls.Add(labelSign, 0, 1);
            detail.Controls.Add(labelCopyRight, 0, 2);
            detail.Controls.Add(metadata, 0, 3);
            detail.Margin = new Padding(0, 5, 0, 0);
            tlpInfoHeader.Controls.Remove(formerInfo);
            formerInfo.Dispose();
            tlpInfoHeader.Controls.Add(detail, 1, 0);
            tlpInfoHeader.Dock = DockStyle.Top;
            tlpInfoHeader.Padding = Padding.Empty;
            tlpInfoHeader.ColumnStyles[0].Width = 119;
            identity.Controls.Add(tlpInfoHeader);
            general.Controls.Add(identity, 0, 0);

            // Keep the existing setting instances, bindings and their exact
            // startup/language/OCR invocation handlers; only reparent them.
            var languageRows = NewGeneralRows(2);
            var labelTheme = NewSettingLabel("Theme");
            labelTheme.Tag = "loc:Theme.Label";
            _themeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, IntegralHeight = true };
            languageRows.Controls.Add(labelTheme, 0, 0);
            languageRows.Controls.Add(_themeCombo, 1, 0);
            languageRows.Controls.Add(labelLanguage, 0, 1);
            languageRows.Controls.Add(cmbLanguage, 1, 1);
            languageRows.Controls.Add(labelOCRLanguage, 0, 2);
            languageRows.Controls.Add(cmbOCRLanguage, 1, 2);
            grpAppSettings.Controls.Remove(oldGrid);
            grpAppSettings.Controls.Add(languageRows);
            grpAppSettings.Text = "Language";
            grpAppSettings.Tag = "loc:Nav.AppearanceLanguage";
            SetQuietSection(grpAppSettings);
            foreach (var label in new[] { labelLanguage, labelOCRLanguage, labelHistory, labelStartup, labelTheme })
            {
                label.Anchor = AnchorStyles.Left;
                label.TextAlign = ContentAlignment.MiddleLeft;
                label.Margin = new Padding(0, 3, 8, 3);
            }

            // Startup enable, opening its folder, and showing this dialog on
            // launch remain three separate operations.
            var startupRows = NewGeneralRows(2);
            chkRunAtStartup.Margin = new Padding(0, 3, 0, 3);
            chkOpenMenuOnAppStart.Margin = new Padding(0, 3, 0, 0);
            chkRunAtStartup.TabIndex = 0;
            btnOpenStartupSettings.Margin = new Padding(0, 3, 0, 3);
            btnOpenStartupSettings.Dock = DockStyle.None;
            btnOpenStartupSettings.Anchor = AnchorStyles.Right;
            btnOpenStartupSettings.TabIndex = 1;
            chkOpenMenuOnAppStart.TabIndex = 2;
            labelStartup.Text = SR.T("Nav.StartupFolder", "Startup folder");
            labelStartup.Tag = "loc:Nav.StartupFolder";
            startupRows.Controls.Add(chkRunAtStartup, 0, 0);
            startupRows.SetColumnSpan(chkRunAtStartup, 2);
            startupRows.Controls.Add(labelStartup, 0, 1);
            startupRows.Controls.Add(btnOpenStartupSettings, 1, 1);
            startupRows.Controls.Add(chkOpenMenuOnAppStart, 0, 2);
            startupRows.SetColumnSpan(chkOpenMenuOnAppStart, 2);
            startupDescription.Margin = new Padding(0, 0, 0, 3);
            UiFont.Bind(startupDescription, 9f);
            startupRows.Controls.Add(startupDescription, 0, 3);
            startupRows.SetColumnSpan(startupDescription, 2);
            var former = grpOnAppLaunch.Controls.Cast<Control>().ToArray();
            foreach (var control in former) grpOnAppLaunch.Controls.Remove(control);
            grpOnAppLaunch.Controls.Add(startupRows);
            grpOnAppLaunch.Text = "Startup";
            grpOnAppLaunch.Tag = "loc:Nav.Startup";
            SetQuietSection(grpOnAppLaunch);
            startupDescription.MaximumSize = new Size(420, 0);
            startupRows.SizeChanged += (_, __) =>
            {
                var max = new Size(Math.Max(120, startupRows.ClientSize.Width - startupRows.Padding.Horizontal), 0);
                if (startupDescription.MaximumSize != max) startupDescription.MaximumSize = max;
            };

            general.SetRow(grpAppSettings, 2);
            general.Controls.Add(grpOnAppLaunch, 0, 1);
            grpOnAppLaunch.TabIndex = 1;
            grpAppSettings.TabIndex = 2;
            var history = NewGroup("History settings");
            history.Tag = "loc:Nav.HistoryOptions";
            history.TabIndex = 3;
            SetQuietSection(history);
            var historyRows = NewGeneralRows(0);
            textBoxHistory.Dock = DockStyle.None;
            textBoxHistory.Anchor = AnchorStyles.Right;
            textBoxHistory.Size = new Size(115, textBoxHistory.Height);
            textBoxHistory.MinimumSize = new Size(115, 0);
            textBoxHistory.MaximumSize = new Size(115, 0);
            historyRows.Controls.Add(labelHistory, 0, 0);
            historyRows.Controls.Add(textBoxHistory, 1, 0);
            history.Controls.Add(historyRows);
            general.Controls.Add(history, 0, 3);
            oldGrid.Dispose();
            foreach (var control in former) control.Dispose();

            _captureStack = AddPageStack(tabCapture);
            _shortcutStack = AddPageStack(tabShortcuts);
            PrepareGeneralStack(_shortcutStack, 1062);
            var shortcutIntro = new Label
            {
                Text = SR.T("Shortcut.ScopeIntro", "Select a key assignment to change its shortcut."),
                Tag = "loc:Shortcut.ScopeIntro", AutoSize = true, Dock = DockStyle.Top,
                BackColor = SettingsPalette.Card, ForeColor = SettingsPalette.Muted, UseMnemonic = false,
                Margin = new Padding(0, 0, 0, 12)
            };
            _shortcutStack.Controls.Add(shortcutIntro, 0, 0);
            _shortcutStack.Controls.Add(grpHotkey, 0, 1);
            SetQuietSection(grpHotkey);
            general.ResumeLayout(false);
        }

        private static void AddOptionRow(TableLayoutPanel grid, int row, CheckBox toggle)
        {
            toggle.Dock = DockStyle.Fill;
            toggle.Margin = new Padding(0, 1, 0, 1);
            grid.Controls.Add(toggle, 0, row);
            grid.SetColumnSpan(toggle, grid.ColumnCount);
        }

        private void RefreshOcrAutoLabel()
        {
            if (cmbOCRLanguage == null || cmbOCRLanguage.Items.Count == 0) return;
            var auto = cmbOCRLanguage.Items[0] as ComboItem;
            if (auto == null || auto.Value != "auto") return;
            var text = SR.T("Nav.OcrAuto", "Auto (installed best)");
            if (auto.Text == text) return;
            int selected = cmbOCRLanguage.SelectedIndex;
            bool previousLoading = _loadingUi;
            _loadingUi = true;
            cmbOCRLanguage.BeginUpdate();
            try
            {
                cmbOCRLanguage.Items[0] = new ComboItem(text, "auto");
                if (selected >= 0 && selected < cmbOCRLanguage.Items.Count) cmbOCRLanguage.SelectedIndex = selected;
            }
            finally { cmbOCRLanguage.EndUpdate(); _loadingUi = previousLoading; }
        }

        private void BuildSidebarShell()
        {
            BackColor = SettingsPalette.Canvas;
            _sidebarShell = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
                Margin = new Padding(0), Padding = new Padding(0), BackColor = SettingsPalette.Canvas
            };
            _sidebarShell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 208));
            _sidebarShell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _sidebarShell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var sidebar = new Panel { Dock = DockStyle.Fill, BackColor = SettingsPalette.Sidebar, Margin = new Padding(0) };
            _navigationFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, AutoScroll = true, Padding = new Padding(8, 10, 8, 8),
                Margin = new Padding(0), BackColor = SettingsPalette.Sidebar
            };
            // Map the page itself, not its index: reordering navigation must not
            // silently change the meaning of its glyph.
            var icons = new Dictionary<TabPage, UiIconKind>
            {
                { tabGeneral, UiIconKind.Settings },
                { tabCapture, UiIconKind.Capture },
                { tabAppearance, UiIconKind.Monitor },
                { tabRecording, UiIconKind.Video },
                { tabShortcuts, UiIconKind.Keyboard },
                { tabHistory, UiIconKind.History },
                { tabExtensions, UiIconKind.Puzzle },
                { tabUpdates, UiIconKind.Refresh },
                { tabAdvanced, UiIconKind.Sliders },
                { tabLogs, UiIconKind.Log }
            };
            for (int i = 0; i < tabControl.TabPages.Count; i++)
            {
                var page = tabControl.TabPages[i];
                var button = new SettingsNavButton
                {
                    Icon = icons.TryGetValue(page, out var icon) ? icon : UiIconKind.Settings,
                    Text = page.Text,
                    AccessibleName = page.Text,
                    Height = 36, Width = 184,
                    Margin = new Padding(0, 1, 0, 1),
                    TabIndex = i
                };
                UiFont.Bind(button, 10f);
                button.Click += (_, __) => tabControl.SelectedTab = page;
                button.KeyDown += NavigationKeyDown;
                _navButtons.Add(page, button);
                _navigationFlow.Controls.Add(button);
            }
            leftButtons.FlowDirection = FlowDirection.TopDown;
            leftButtons.WrapContents = false;
            leftButtons.Dock = DockStyle.Bottom;
            leftButtons.Padding = new Padding(8, 6, 8, 10);
            leftButtons.BackColor = SettingsPalette.Sidebar;
            btnExitAppLeft.Height = 36;
            btnExitAppLeft.Width = 184;
            btnExitAppLeft.Margin = new Padding(0, 1, 0, 1);
            btnExitAppLeft.BackColor = SettingsPalette.Sidebar;
            UiFont.Bind(btnExitAppLeft, 10f);
            sidebar.Controls.Add(_navigationFlow);
            sidebar.Controls.Add(leftButtons);
            _sidebarShell.Controls.Add(sidebar, 0, 0);

            var main = _sidebarMain = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Margin = new Padding(0), BackColor = SettingsPalette.Canvas
            };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            _pageTitle = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(16, 0, 8, 0),
                AutoEllipsis = true, UseMnemonic = false, AccessibleRole = AccessibleRole.StaticText
            };
            UiFont.Bind(_pageTitle, 18f, FontStyle.Bold);
            tabControl.Margin = new Padding(0);
            // The old three-column bottom bar had an implicit autosize row.
            // Use a single explicit fixed-height row so the actions never clip.
            bottomBar.Controls.Remove(rightButtons);
            bottomBar.Dispose();
            bottomBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 1,
                BackColor = SettingsPalette.Sidebar, Padding = new Padding(10, 7, 12, 7),
                Margin = new Padding(0)
            };
            bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottomBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rightButtons.Dock = DockStyle.Fill;
            rightButtons.AutoSize = false;
            rightButtons.BackColor = SettingsPalette.Sidebar;
            bottomBar.Controls.Add(rightButtons, 0, 0);
            foreach (var button in new[] { btnSaveSettings, btnCancelSettings })
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = SettingsPalette.Border;
                button.MinimumSize = new Size(96, 34);
                button.Margin = new Padding(6, 0, 0, 0);
            }
            btnSaveSettings.EnabledChanged += (_, __) => UpdateSaveButtonColor();
            UpdateSaveButtonColor();
            main.Controls.Add(_pageTitle, 0, 0);
            main.Controls.Add(tabControl, 0, 1);
            main.Controls.Add(bottomBar, 0, 2);
            _sidebarShell.Controls.Add(main, 1, 0);
            Controls.Add(_sidebarShell);
            tabControl.Selected += (_, __) => SyncSidebarSelection();
            _navigationFlow.SizeChanged += (_, __) => ResizeSidebarButtons();
            Resize += (_, __) => LayoutSidebar();
            LayoutSidebar();
            SyncSidebarSelection();
        }

        private void UpdateSaveButtonColor()
        {
            ((SettingsActionButton)btnSaveSettings).RefreshAppearance();
        }

        private void LayoutSidebar()
        {
            if (_sidebarShell == null) return;
            int Scale(int v) => Math.Max(1, (int)Math.Round(v * DeviceDpi / 96f));
            _sidebarCompact = ClientSize.Width < Scale(770);
            var width = Scale(_sidebarCompact ? 56 : 208);
            if (_sidebarShell.ColumnStyles[0].Width != width)
                _sidebarShell.ColumnStyles[0].Width = width;
            ResizeSidebarButtons();
        }

        private void ResizeSidebarButtons()
        {
            if (_navigationFlow == null) return;
            var width = Math.Max(22, _navigationFlow.ClientSize.Width - _navigationFlow.Padding.Horizontal -
                (_navigationFlow.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0));
            foreach (var button in _navButtons.Values)
            {
                button.Compact = _sidebarCompact;
                if (button.Width != width) button.Width = width;
                button.Invalidate();
            }
            btnExitAppLeft.Compact = _sidebarCompact;
            if (btnExitAppLeft.Width != width) btnExitAppLeft.Width = width;
            SyncSidebarSelection();
        }

        private void SyncSidebarSelection()
        {
            if (_pageTitle == null || tabControl.SelectedTab == null) return;
            _pageTitle.Text = tabControl.SelectedTab.Text;
            bool flatPage = tabControl.SelectedTab == tabGeneral ||
                tabControl.SelectedTab == tabShortcuts || tabControl.SelectedTab == tabHistory;
            int Scale(int n) => Math.Max(1, (int)Math.Round(n * DeviceDpi / 96f));
            _pageTitle.Margin = new Padding(Scale(flatPage ? 26 : 16), 0, Scale(8), 0);
            _pageTitle.BackColor = flatPage ? SettingsPalette.Card : SettingsPalette.Canvas;
            if (_sidebarMain != null) _sidebarMain.BackColor = _pageTitle.BackColor;
            foreach (var pair in _navButtons)
            {
                pair.Value.Text = pair.Key.Text;
                pair.Value.AccessibleName = pair.Key.Text;
                pair.Value.Checked = ReferenceEquals(pair.Key, tabControl.SelectedTab);
                toolTip1.SetToolTip(pair.Value, pair.Key.Text);
            }
            // The icon-only compact command retains its localized native name.
            var exit = SR.T("Nav.ExitApp", "Exit app");
            btnExitAppLeft.Text = exit;
            btnExitAppLeft.AccessibleName = exit;
            toolTip1.SetToolTip(btnExitAppLeft, exit);
        }

        private void NavigationKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Up && e.KeyCode != Keys.Down && e.KeyCode != Keys.Home && e.KeyCode != Keys.End) return;
            var pages = tabControl.TabPages.Cast<TabPage>().ToArray();
            int index = Array.FindIndex(pages, page => ReferenceEquals(_navButtons[page], sender));
            int target = e.KeyCode == Keys.Home ? 0 : e.KeyCode == Keys.End ? pages.Length - 1
                : (index + (e.KeyCode == Keys.Down ? 1 : -1) + pages.Length) % pages.Length;
            tabControl.SelectedTab = pages[target];
            _navButtons[pages[target]].Focus();
            e.Handled = true; e.SuppressKeyPress = true;
        }

        private static void PopulateOnePresetCombo(ComboBox combo, IEnumerable<string> names)
        {
            combo.BeginUpdate();
            try { combo.Items.Clear(); combo.Items.AddRange(names.Cast<object>().ToArray()); }
            finally { combo.EndUpdate(); }
        }
    }
}
