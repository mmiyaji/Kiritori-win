using Kiritori.Helpers;
using Microsoft.Win32;
using System;
using System.Drawing;
using System.Linq;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows.Forms;

namespace Kiritori
{
    internal static class ThemeColors
    {
        private static bool _dark;
        internal static bool IsDark => _dark && !SystemInformation.HighContrast;
        internal static string Normalize(string value) => value == "Dark" || value == "System" ? value : "Light";
        internal static void Refresh()
        {
            string mode = Normalize(Properties.Settings.Default.UiTheme);
            bool systemDark = false;
            if (mode == "System")
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        systemDark = (key?.GetValue("AppsUseLightTheme", 1) is int value && value == 0);
                }
                catch { }
            }
            _dark = mode == "Dark" || mode == "System" && systemDark;
        }

        internal static Color Choose(Color highContrast, Color light, Color dark) =>
            SystemInformation.HighContrast ? highContrast : IsDark ? dark : light;

        private static bool Matches(Color value, Color light, Color dark) =>
            value.ToArgb() == light.ToArgb() || value.ToArgb() == dark.ToArgb();

        private static Color Surface(Color color, Control control)
        {
            if (color.A == 0) return color;
            if (control is TabPage page)
            {
                var key = page.Tag as string;
                return key == "loc:Tab.General" || key == "loc:Tab.Shortcut" || key == "loc:Tab.History"
                    ? SettingsPalette.Card : SettingsPalette.Canvas;
            }
            if (control is Form) return SettingsPalette.Canvas;
            if (control is SettingsCard) return SettingsPalette.Card;
            if (Matches(color, Color.FromArgb(248,249,251), Color.FromArgb(32,33,36))) return SettingsPalette.Canvas;
            if (Matches(color, Color.FromArgb(239,242,246), Color.FromArgb(39,41,45))) return SettingsPalette.Sidebar;
            if (Matches(color, Color.FromArgb(217,234,250), Color.FromArgb(47,70,98))) return SettingsPalette.Selection;
            if (Matches(color, Color.FromArgb(229,234,241), Color.FromArgb(60,63,70))) return SettingsPalette.Hover;
            if (Matches(color, Color.FromArgb(0,103,192), Color.FromArgb(81,153,230))) return SettingsPalette.Accent;
            if (Matches(color, Color.FromArgb(247,249,251), Color.FromArgb(41,43,48))) return SettingsPalette.ReadOnly;
            if (Matches(color, Color.FromArgb(218,222,228), Color.FromArgb(79,82,90))) return SettingsPalette.Border;
            if (control is TextBoxBase || control is ComboBox || control is NumericUpDown || control is ListView)
                return control.Enabled ? SettingsPalette.Card : SettingsPalette.Disabled;
            if (Matches(color, SystemColors.Window, Color.FromArgb(47,49,54))) return SettingsPalette.Card;
            if (Matches(color, SystemColors.Control, Color.FromArgb(57,59,64)))
                return control is Button ? SettingsPalette.Disabled : control.Parent?.BackColor ?? SettingsPalette.Canvas;
            return color;
        }

        private static Color Foreground(Color color)
        {
            if (Matches(color, SystemColors.GrayText, Color.FromArgb(177,184,194))) return SettingsPalette.Muted;
            if (Matches(color, Color.FromArgb(157,63,0), Color.FromArgb(255,190,118))) return SettingsPalette.Warning;
            if (Matches(color, Color.FromArgb(0,103,192), Color.FromArgb(132,190,255))) return SettingsPalette.Link;
            return SettingsPalette.Text;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string appName, string subIdList);

        // Win32 controls that expose Explorer theme parts can use the OS dark
        // visual style where present. The explicit palette remains the fallback.
        private sealed class NativeThemeState
        {
            internal IntPtr Handle;
            internal bool? Dark;
        }
        private static readonly ConditionalWeakTable<Button, object> DarkButtonPaint = new ConditionalWeakTable<Button, object>();
        private static readonly ConditionalWeakTable<Control, NativeThemeState> NativeThemes =
            new ConditionalWeakTable<Control, NativeThemeState>();

        internal static void ApplyNativeTheme(Control control)
        {
            var state = NativeThemes.GetValue(control, c =>
            {
                c.HandleCreated += NativeControlHandleCreated;
                return new NativeThemeState();
            });
            if (!control.IsHandleCreated || state.Handle == control.Handle && state.Dark == IsDark) return;
            state.Handle = control.Handle;
            state.Dark = IsDark;
            try { SetWindowTheme(control.Handle, IsDark ? (control is ComboBox ? "DarkMode_CFD" : "DarkMode_Explorer") : null, null); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        private static void NativeControlHandleCreated(object sender, EventArgs e)
        {
            var control = (Control)sender;
            if (NativeThemes.TryGetValue(control, out var state)) state.Dark = null;
            ApplyNativeTheme(control);
        }

        internal static void ApplyTree(Control control)
        {
            if (control == null || control.IsDisposed) return;
            if (control is ScrollableControl || control is ListView || control is TextBoxBase || control is ComboBox || control is NumericUpDown || control is ScrollBar)
                ApplyNativeTheme(control);
            if (control is SettingsFieldFrame frame)
            {
                frame.RefreshTheme();
                return;
            }
            if (control is DataGridView grid)
            {
                grid.BackgroundColor = SettingsPalette.Card;
                grid.GridColor = SettingsPalette.Border;
                grid.EnableHeadersVisualStyles = !IsDark;
                ApplyCellStyle(grid.DefaultCellStyle);
                ApplyCellStyle(grid.RowsDefaultCellStyle);
                ApplyCellStyle(grid.AlternatingRowsDefaultCellStyle);
                ApplyCellStyle(grid.ColumnHeadersDefaultCellStyle);
                ApplyCellStyle(grid.RowHeadersDefaultCellStyle);
                foreach (Control child in grid.Controls) ApplyNativeTheme(child);
                grid.Invalidate();
                return;
            }
            if (control is SettingsActionButton action)
            {
                action.RefreshAppearance();
                return;
            }
            control.BackColor = Surface(control.BackColor, control);
            control.ForeColor = Foreground(control.ForeColor);
            if (control is Button button)
            {
                button.UseVisualStyleBackColor = !IsDark && button.FlatStyle != FlatStyle.Flat;
                if (button.GetType() == typeof(Button))
                    DarkButtonPaint.GetValue(button, b => { b.Paint += PaintDisabledDarkButton; return new object(); });
                button.FlatAppearance.BorderColor = SettingsPalette.Border;
                button.FlatAppearance.MouseOverBackColor = SettingsPalette.Hover;
                button.FlatAppearance.MouseDownBackColor = SettingsPalette.Selection;
            }
            if (control is LinkLabel link)
            {
                link.LinkColor = SettingsPalette.Link;
                link.ActiveLinkColor = SettingsPalette.Link;
                link.VisitedLinkColor = SettingsPalette.Link;
            }
            if (control.ContextMenuStrip != null) ApplyMenu(control.ContextMenuStrip);
            foreach (Control child in control.Controls) ApplyTree(child);
            control.Invalidate();
        }

        private static void PaintDisabledDarkButton(object sender, PaintEventArgs e)
        {
            var button = (Button)sender;
            if (!IsDark || button.Enabled || button.Image != null || button.ImageList != null || string.IsNullOrEmpty(button.Text)) return;
            var rect = Rectangle.Inflate(button.ClientRectangle, -Math.Max(1, button.FlatAppearance.BorderSize), -1);
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (var brush = new SolidBrush(SettingsPalette.Disabled)) e.Graphics.FillRectangle(brush, rect);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
            if (!button.UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            switch (button.TextAlign)
            {
                case ContentAlignment.TopLeft: case ContentAlignment.MiddleLeft: case ContentAlignment.BottomLeft:
                    flags |= TextFormatFlags.Left; break;
                case ContentAlignment.TopRight: case ContentAlignment.MiddleRight: case ContentAlignment.BottomRight:
                    flags |= TextFormatFlags.Right; break;
                default: flags |= TextFormatFlags.HorizontalCenter; break;
            }
            TextRenderer.DrawText(e.Graphics, button.Text, button.Font, rect, SettingsPalette.Muted, flags);
        }

        private static void ApplyCellStyle(DataGridViewCellStyle style)
        {
            style.BackColor = SettingsPalette.Card;
            style.ForeColor = SettingsPalette.Text;
            style.SelectionBackColor = IsDark ? SettingsPalette.Selection : SystemColors.Highlight;
            style.SelectionForeColor = IsDark ? SettingsPalette.Text : SystemColors.HighlightText;
        }

        internal static void ApplyMenu(ToolStrip menu)
        {
            menu.Renderer = IsDark ? (ToolStripRenderer)new ToolStripProfessionalRenderer(new DarkMenuColors()) : new ToolStripSystemRenderer();
            menu.BackColor = SettingsPalette.Card;
            menu.ForeColor = SettingsPalette.Text;
            foreach (ToolStripItem item in menu.Items)
            {
                item.ForeColor = SettingsPalette.Text;
                if (item is ToolStripDropDownItem drop && drop.HasDropDownItems) ApplyMenu(drop.DropDown);
            }
        }

        private sealed class DarkMenuColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => SettingsPalette.Card;
            public override Color ImageMarginGradientBegin => SettingsPalette.Card;
            public override Color ImageMarginGradientMiddle => SettingsPalette.Card;
            public override Color ImageMarginGradientEnd => SettingsPalette.Card;
            public override Color MenuItemSelected => SettingsPalette.Selection;
            public override Color MenuItemBorder => SettingsPalette.Border;
            public override Color MenuBorder => SettingsPalette.Border;
            public override Color SeparatorDark => SettingsPalette.Border;
            public override Color SeparatorLight => SettingsPalette.Card;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal static void ApplyTitleBar(Form form)
        {
            if (!form.IsHandleCreated) return;
            try
            {
                int dark = IsDark ? 1 : 0;
                DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
                int caption = IsDark ? ColorTranslator.ToWin32(SettingsPalette.Sidebar) : unchecked((int)0xffffffff);
                int text = IsDark ? ColorTranslator.ToWin32(SettingsPalette.Text) : unchecked((int)0xffffffff);
                DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
                DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }

    public partial class PrefForm
    {
        private ComboBox _themeCombo;
        private bool _refreshingThemeChoices;
        private bool _themeSubscribed;
        private bool _lastAppliedDark, _lastAppliedHighContrast;
        private Bitmap _darkAppImage;
        private static readonly string[] ThemeModes = { "System", "Light", "Dark" };

        private void InitThemeCombo()
        {
            RefreshThemeChoices();
            _themeCombo.SelectedIndexChanged += ThemeSelectionChanged;
        }

        private void RefreshThemeChoices()
        {
            if (_themeCombo == null || _themeCombo.IsDisposed) return;
            var labels = ThemeModes.Select(mode => SR.T("Theme." + mode)).ToArray();
            int selected = Array.IndexOf(ThemeModes, ThemeColors.Normalize(Properties.Settings.Default.UiTheme));
            if (_themeCombo.SelectedIndex == selected && _themeCombo.Items.Cast<object>().Select(item => _themeCombo.GetItemText(item)).SequenceEqual(labels)) return;
            _refreshingThemeChoices = true;
            try
            {
                _themeCombo.BeginUpdate();
                try
                {
                    _themeCombo.Items.Clear();
                    foreach (string label in labels) _themeCombo.Items.Add(label);
                    _themeCombo.SelectedIndex = selected;
                }
                finally { _themeCombo.EndUpdate(); }
            }
            finally { _refreshingThemeChoices = false; }
        }

        private void ThemeSelectionChanged(object sender, EventArgs e)
        {
            if (_refreshingThemeChoices || _loadingUi || _themeCombo.SelectedIndex < 0) return;
            var settings = Properties.Settings.Default;
            string previous = settings.UiTheme;
            string requested = ThemeModes[_themeCombo.SelectedIndex];
            if (previous == requested) return;
            settings.UiTheme = requested;
            if (!PersistSettingsOnly(nameof(settings.UiTheme)))
            {
                settings.UiTheme = previous;
                RefreshThemeChoices();
                MessageBox.Show(this, SR.T("Theme.SaveFailed"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ApplyPreferencesTheme();
        }

        private void ApplyPreferencesTheme()
        {
            ThemeColors.Refresh();
            _lastAppliedDark = ThemeColors.IsDark;
            _lastAppliedHighContrast = SystemInformation.HighContrast;
            var batch = new System.Collections.Generic.List<Control>();
            SuspendTabLayout(this, batch);
            try
            {
                ThemeColors.ApplyTree(this);
                SyncSidebarSelection();
                UpdateSaveButtonColor();
                UpdateHistoryViewButtons();
                // Repaint visible theme-dependent history glyphs; no history
                // reload, ImageList recreation or thumbnail decode is necessary.
                if (_lvHistory != null && !_lvHistory.IsDisposed) _lvHistory.Invalidate();
                if (_advancedBulkMenu != null) ThemeColors.ApplyMenu(_advancedBulkMenu);
                RefreshThemeIcon();
                ThemeColors.ApplyTitleBar(this);
            }
            finally { ResumeTabLayout(batch); }
            Invalidate(true);
        }

        private void RefreshThemeIcon()
        {
            if (_settingsAppImage == null || picAppIcon == null) return;
            if (!ThemeColors.IsDark) { picAppIcon.Image = _settingsAppImage; return; }
            if (_darkAppImage == null)
            {
                // Keep the original brand artwork intact. A muted neutral plate gives
                // its black strokes and white blades contrast on the dark settings card.
                // Render once at source resolution; PictureBox handles DPI scaling.
                const int size = 256;
                _darkAppImage = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(_darkAppImage))
                using (var plate = SettingsPalette.Rounded(new Rectangle(1, 1, size - 3, size - 3), 40))
                using (var fill = new SolidBrush(Color.FromArgb(195, 197, 200)))
                using (var border = new Pen(Color.FromArgb(211, 213, 216), 2f))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.FillPath(fill, plate);
                    g.DrawPath(border, plate);
                    // The original PNG has asymmetric transparent margins. These
                    // optical insets center the visible scissors instead of the canvas.
                    g.DrawImage(_settingsAppImage, new Rectangle(19, 10, 230, 230),
                        0, 0, _settingsAppImage.Width, _settingsAppImage.Height, GraphicsUnit.Pixel);
                }
            }
            picAppIcon.Image = _darkAppImage;
        }

        private void SubscribeThemeChanges()
        {
            if (_themeSubscribed) return;
            _themeSubscribed = true;
            HandleCreated += ThemeHandleCreated;
            SystemEvents.UserPreferenceChanged += SystemThemeChanged;
            if (IsHandleCreated) ThemeColors.ApplyTitleBar(this);
        }

        private void UnsubscribeThemeChanges()
        {
            if (!_themeSubscribed) return;
            _themeSubscribed = false;
            HandleCreated -= ThemeHandleCreated;
            SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
        }

        private void ThemeHandleCreated(object sender, EventArgs e) => ApplyPreferencesTheme();
        private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_preferencesClosed || IsDisposed || !IsHandleCreated) return;
            if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color &&
                e.Category != UserPreferenceCategory.VisualStyle && e.Category != UserPreferenceCategory.Accessibility) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_preferencesClosed || IsDisposed) return;
                    ThemeColors.Refresh();
                    if (_lastAppliedDark != ThemeColors.IsDark || _lastAppliedHighContrast != SystemInformation.HighContrast ||
                        SystemInformation.HighContrast && e.Category == UserPreferenceCategory.Color)
                        ApplyPreferencesTheme();
                }));
            }
            catch (InvalidOperationException) { }
        }
    }
}
