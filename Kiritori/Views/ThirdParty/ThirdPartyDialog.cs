using Kiritori.Services.ThirdParty;
using Kiritori.Helpers;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Kiritori.Views
{
    internal sealed class ThirdPartyDialog : Form
    {
        private SplitContainer _split;
        private TextBox _txtSearch;
        private ComboBox _cmbLicenseFilter;
        private ListBox _lv;
        private RichTextBox _rtb;
        private Label _resultCount;
        private Label _selectedName;
        private Label _selectedMeta;
        private Label _status;
        private Label _description;
        private Button _btnOpenProject;
        private Button _btnOpenLicenseUrl;
        private Button _btnSource;
        private Button _btnCopy;
        private Button _btnSave;
        private Button _btnClose;
        private CheckBox _chkWrap;
        private Font _titleFont;
        private Font _nameFont;
        private Font _appFont;
        private bool _updatingList;
        private bool _subscribed;
        private bool _lastDark;
        private bool _lastContrast;
        private List<ThirdPartyComponent> _all = new List<ThirdPartyComponent>();
        private List<ThirdPartyComponent> _view = new List<ThirdPartyComponent>();
        private ThirdPartyComponent SelectedComponent => (_lv.SelectedItem as ComponentEntry)?.Component;

        private sealed class ComponentEntry
        {
            internal ThirdPartyComponent Component { get; }
            internal ComponentEntry(ThirdPartyComponent component) { Component = component; }
            // The native ListBox retains standard keyboard and screen reader support.
            public override string ToString() => Component.Name + "  " + Metadata(Component);
        }

        private static string L(string key, string fallback) => SR.T("LicenseDialog." + key, fallback);
        private static string Metadata(ThirdPartyComponent c) =>
            string.Join("  ·  ", new[] { c.Version, c.License, ModuleBadge(c) }.Where(v => !string.IsNullOrEmpty(v)));

        private static string ModuleBadge(ThirdPartyComponent c)
        {
            switch (c.ModuleStatus)
            {
                case OptionalModuleStatus.Offered: return L("OptionalOffered", "Optional · Not installed");
                case OptionalModuleStatus.Managed: return L("OptionalManaged", "Optional · Managed");
                case OptionalModuleStatus.ManagedDisabled: return L("OptionalDisabled", "Optional · Disabled");
                case OptionalModuleStatus.External: return L("OptionalExternal", "External configuration");
                case OptionalModuleStatus.Legacy: return L("OptionalLegacy", "Older or different registration");
                case OptionalModuleStatus.Unverified: return L("OptionalUnverified", "Unverified");
                default: return string.Empty;
            }
        }

        private static string ModuleDescription(ThirdPartyComponent c)
        {
            switch (c.ModuleStatus)
            {
                case OptionalModuleStatus.Offered:
                    return L("OptionalOfferedDetail", "FFmpeg is an optional download and is not installed. The license and source below apply only to the available Kiritori package.");
                case OptionalModuleStatus.Managed:
                    return L("OptionalManagedDetail", "The installed Kiritori-managed FFmpeg files match the current package. The license and corresponding source below apply to this package.");
                case OptionalModuleStatus.ManagedDisabled:
                    return L("OptionalDisabledDetail", "The installed Kiritori-managed FFmpeg files match the current package, but the module is disabled. The license and corresponding source below apply to this package.");
                case OptionalModuleStatus.External:
                    return L("OptionalExternalDetail", "An external or invalid executable path is configured. Neither its binary nor its license has been verified. The current Kiritori package license and corresponding source are not attributed to that executable.");
                case OptionalModuleStatus.Legacy:
                    return L("OptionalLegacyDetail", "The registered package differs from the current Kiritori package. Its registered version is not a verified binary version. The current license and corresponding source are not attributed to it.");
                case OptionalModuleStatus.Unverified:
                    return L("OptionalUnverifiedDetail", "The optional module or its attribution could not be verified. Current package source and license are withheld to avoid incorrect attribution.");
                default:
                    return string.Empty;
            }
        }

        public ThirdPartyDialog()
        {
            ThemeColors.Refresh();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            _appFont = UiFont.Create(10f);
            _titleFont = UiFont.Create(20f, FontStyle.Bold);
            _nameFont = UiFont.Create(13f, FontStyle.Bold);
            Font = _appFont;
            Text = L("Title", "Third-party licenses");
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(960, 630);
            MinimumSize = new Size(760, 540);
            Icon = Properties.Resources.AppIcon;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = true;
            KeyPreview = true;
            BuildUi();
            ApplyDialogTheme();

            try
            {
                _all = ThirdPartyCatalog.LoadFromEmbedded() ?? new List<ThirdPartyComponent>();
                RebuildLicenseFilter();
                ApplyFilter(false);
            }
            catch
            {
                _all.Clear();
                ApplyFilter(false);
            }
        }

        private static TableLayoutPanel Table(int rows)
        {
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows,
                Margin = Padding.Empty, Padding = Padding.Empty
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return panel;
        }

        private static Label Caption(string text, Padding margin)
        {
            return new Label { Text = text, AutoSize = true, Margin = margin, Anchor = AnchorStyles.Left };
        }

        private static Button Action(string text)
        {
            // The license actions use the settings command button rather
            // than a separate square style. The shared face already provides
            // text padding; keep the existing minimum target and row spacing.
            return new SettingsActionButton
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(84, 34), Margin = new Padding(0, 0, 8, 0)
            };
        }

        private static FlowLayoutPanel ActionRow(FlowDirection direction)
        {
            return new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, FlowDirection = direction,
                Margin = Padding.Empty, Padding = Padding.Empty
            };
        }

        private void BuildUi()
        {
            var root = Table(5);
            root.Padding = new Padding(22, 18, 22, 14);
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var title = Caption(Text, new Padding(0, 0, 0, 3));
            title.Font = _titleFont;
            root.Controls.Add(title, 0, 0);
            _description = Caption(L("Description", "Browse the license and notice text for third-party components used by Kiritori."),
                new Padding(0, 0, 0, 12));
            root.Controls.Add(_description, 0, 1);

            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1,
                Margin = new Padding(0, 0, 0, 12), Padding = Padding.Empty
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
            toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(toolbar, 0, 2);

            var searchLabel = Caption(L("Search", "Search names, licenses and text"), new Padding(0, 0, 8, 0));
            toolbar.Controls.Add(searchLabel, 0, 0);
            _txtSearch = new TextBox
            {
                Dock = DockStyle.Fill, AccessibleName = searchLabel.Text,
                Margin = new Padding(0, 0, 16, 0), TabIndex = 0
            };
            toolbar.Controls.Add(_txtSearch, 1, 0);
            _txtSearch.TextChanged += (s, e) => ApplyFilter(true);

            var licenseLabel = Caption(L("Filter", "License type"), new Padding(14, 0, 8, 0));
            toolbar.Controls.Add(licenseLabel, 2, 0);
            _cmbLicenseFilter = new ComboBox
            {
                Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
                AccessibleName = licenseLabel.Text, Margin = Padding.Empty, TabIndex = 1
            };
            toolbar.Controls.Add(_cmbLicenseFilter, 3, 0);
            _cmbLicenseFilter.SelectedIndexChanged += (s, e) => ApplyFilter(false);

            _split = new SplitContainer
            {
                Dock = DockStyle.Fill, Orientation = Orientation.Vertical, Margin = Padding.Empty,
                SplitterWidth = 8
            };
            root.Controls.Add(_split, 0, 3);
            var leftCard = new SettingsCard { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12, 0, 12, 12) };
            _split.Panel1.Controls.Add(leftCard);
            var left = Table(2);
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            leftCard.Controls.Add(left);
            _resultCount = Caption(string.Empty, new Padding(0, 0, 0, 8));
            _resultCount.AccessibleRole = AccessibleRole.StaticText;
            left.Controls.Add(_resultCount, 0, 0);
            _lv = new ListBox
            {
                Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
                SelectionMode = SelectionMode.One, BorderStyle = BorderStyle.None,
                AccessibleName = L("Components", "Third-party components"), Margin = Padding.Empty, TabIndex = 2
            };
            _lv.DrawItem += DrawComponent;
            _lv.SelectedIndexChanged += (s, e) => { if (!_updatingList) ShowSelected(); };
            left.Controls.Add(_lv, 0, 1);
            SettingsFieldFrame.TryWrap(_txtSearch);
            SettingsFieldFrame.TryWrap(_cmbLicenseFilter);

            var rightCard = new SettingsCard { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(14, 0, 14, 12) };
            _split.Panel2.Controls.Add(rightCard);
            var right = Table(4);
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rightCard.Controls.Add(right);

            _selectedName = new Label
            {
                Dock = DockStyle.Fill, AutoSize = true, Font = _nameFont,
                Margin = new Padding(0, 0, 0, 4)
            };
            right.Controls.Add(_selectedName, 0, 0);
            _selectedMeta = new Label { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 10) };
            right.Controls.Add(_selectedMeta, 0, 1);
            var links = ActionRow(FlowDirection.LeftToRight);
            links.Margin = new Padding(0, 0, 0, 12);
            _btnOpenProject = Action(L("OpenProject", "Project website"));
            _btnOpenProject.Click += (s, e) => OpenSelectedUrl("project");
            _btnOpenLicenseUrl = Action(L("OpenLicense", "License website"));
            _btnOpenLicenseUrl.Click += (s, e) => OpenSelectedUrl("license");
            _btnSource = Action(L("OpenSource", "Corresponding source"));
            _btnSource.Click += (s, e) => OpenSelectedUrl("source");
            links.Controls.AddRange(new Control[] { _btnOpenProject, _btnOpenLicenseUrl, _btnSource });
            right.Controls.Add(links, 0, 2);

            _rtb = new RichTextBox
            {
                ReadOnly = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                Font = _appFont, WordWrap = true, DetectUrls = false, HideSelection = false,
                Margin = Padding.Empty, AccessibleName = L("Document", "License and notice text")
            };
            var documentBorder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = SettingsPalette.Border, Margin = Padding.Empty };
            var documentPadding = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 6, 8, 6), BackColor = SettingsPalette.ReadOnly };
            documentBorder.Controls.Add(documentPadding);
            documentPadding.Controls.Add(_rtb);
            right.Controls.Add(documentBorder, 0, 3);

            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 14, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _status = Caption(string.Empty, Padding.Empty);
            _status.AccessibleRole = AccessibleRole.StatusBar;
            footer.Controls.Add(_status, 0, 0);
            var actions = ActionRow(FlowDirection.RightToLeft);
            actions.WrapContents = false;
            _btnClose = Action(L("Close", "Close"));
            _btnClose.Margin = Padding.Empty;
            _btnClose.DialogResult = DialogResult.Cancel;
            CancelButton = _btnClose;
            _btnSave = Action(L("Save", "Save as…"));
            _btnSave.Click += (s, e) => SaveCurrentText();
            _btnCopy = Action(L("Copy", "Copy text"));
            _btnCopy.Click += (s, e) => CopyCurrentText();
            _chkWrap = new CheckBox
            {
                Text = L("Wrap", "Wrap lines"), Checked = true, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 7, 18, 0)
            };
            _chkWrap.CheckedChanged += (s, e) => _rtb.WordWrap = _chkWrap.Checked;
            actions.Controls.AddRange(new Control[] { _btnClose, _btnSave, _btnCopy, _chkWrap });
            footer.Controls.Add(actions, 1, 0);
            root.Controls.Add(footer, 0, 4);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            UpdateListMetrics();
            // The actual client width is known only after DPI scaling.
            _split.Panel1MinSize = Px(232);
            _split.Panel2MinSize = Px(340);
            int maxDistance = _split.ClientSize.Width - _split.SplitterWidth - _split.Panel2MinSize;
            _split.SplitterDistance = Math.Min(maxDistance, Math.Max(_split.Panel1MinSize,
                (int)Math.Round(_split.ClientSize.Width * 0.34)));
            ApplyDialogTheme();
            _subscribed = true;
            SystemEvents.UserPreferenceChanged += SystemThemeChanged;
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            if (_lv != null)
            {
                UpdateListMetrics();
                _lv.Invalidate();
            }
        }

        private int Px(int logical) => Math.Max(1, (int)Math.Round(logical * DeviceDpi / 96f));

        private void UpdateListMetrics()
        {
            _lv.ItemHeight = Math.Max(Px(58), _lv.Font.Height * 2 + Px(14));
        }

        private void DrawComponent(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _lv.Items.Count) return;
            var entry = (ComponentEntry)_lv.Items[e.Index];
            var c = entry.Component;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var bg = selected ? SettingsPalette.Selection : SettingsPalette.Card;
            var fg = selected && SystemInformation.HighContrast ? SystemColors.HighlightText : SettingsPalette.Text;
            var muted = selected && SystemInformation.HighContrast ? SystemColors.HighlightText : SettingsPalette.Muted;
            using (var background = new SolidBrush(bg)) e.Graphics.FillRectangle(background, e.Bounds);
            if (selected && !SystemInformation.HighContrast)
            {
                using (var bar = new SolidBrush(SettingsPalette.Accent))
                    e.Graphics.FillRectangle(bar, new Rectangle(e.Bounds.Left, e.Bounds.Top + Px(9), Px(3), e.Bounds.Height - Px(18)));
            }
            int left = e.Bounds.Left + Px(12), width = Math.Max(1, e.Bounds.Width - Px(24));
            int h = Math.Max(_lv.Font.Height, (e.Bounds.Height - Px(12)) / 2);
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, c.Name ?? string.Empty, _lv.Font, new Rectangle(left, e.Bounds.Top + Px(5), width, h), fg, flags);
            TextRenderer.DrawText(e.Graphics, Metadata(c), _lv.Font, new Rectangle(left, e.Bounds.Top + Px(5) + h, width, h), muted, flags);
            if ((e.State & DrawItemState.Focus) != 0)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(e.Bounds, -Px(2), -Px(2)), fg, bg);
        }

        private void RebuildLicenseFilter()
        {
            _updatingList = true;
            try
            {
                _cmbLicenseFilter.Items.Clear();
                _cmbLicenseFilter.Items.Add(L("All", "All licenses"));
                foreach (var kind in _all.Select(c => c.License).Where(s => !string.IsNullOrEmpty(s))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                    _cmbLicenseFilter.Items.Add(kind);
                _cmbLicenseFilter.SelectedIndex = 0;
            }
            finally { _updatingList = false; }
        }

        private static bool Matches(ThirdPartyComponent c, string query)
        {
            if (query.Length == 0) return true;
            bool Contains(string value) => value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            if (new[] { c.Name, c.Version, c.License, c.ProjectUrl, c.LicenseUrl, c.SourceUrl, c.LicenseText, c.NoticeText }.Any(Contains))
                return true;
            return (c.Packages ?? new List<ThirdPartyPackage>()).Any(package => package != null &&
                (Contains(package.Id) || Contains(package.Version) || Contains(package.Copyright)));
        }

        private void ApplyFilter(bool preserveFocus)
        {
            if (_updatingList || _lv == null) return;
            var selected = SelectedComponent;
            var query = _txtSearch.Text.Trim();
            bool allLicenses = _cmbLicenseFilter.SelectedIndex <= 0;
            var license = _cmbLicenseFilter.SelectedItem as string;
            _view = _all.Where(c => (allLicenses || string.Equals(c.License, license, StringComparison.OrdinalIgnoreCase))
                && Matches(c, query)).ToList();
            _updatingList = true;
            _lv.BeginUpdate();
            try
            {
                _lv.Items.Clear();
                foreach (var c in _view) _lv.Items.Add(new ComponentEntry(c));
                int index = _view.IndexOf(selected);
                if (_view.Count > 0) _lv.SelectedIndex = index < 0 ? 0 : index;
            }
            finally { _lv.EndUpdate(); _updatingList = false; }
            _resultCount.Text = SR.F("LicenseDialog.Count", "{0} of {1} components", _view.Count, _all.Count);
            // Updating the native list does not change search focus or the caret.
            ShowSelected();
        }

        private void ShowSelected()
        {
            var c = SelectedComponent;
            _status.Text = string.Empty;
            _btnOpenProject.Enabled = c != null && IsWebUrl(c.ProjectUrl);
            _btnOpenLicenseUrl.Enabled = c != null && IsWebUrl(c.LicenseUrl);
            bool hasSource = c != null && IsWebUrl(c.SourceUrl);
            _btnSource.Visible = hasSource;
            _btnSource.Enabled = hasSource;
            _btnCopy.Enabled = _btnSave.Enabled = c != null && c.CanExport;
            _chkWrap.Enabled = c != null;
            if (c == null)
            {
                _selectedName.Text = _all.Count == 0 ? L("Unavailable", "License catalog unavailable") : L("NoResults", "No matching components");
                _selectedMeta.Text = string.Empty;
                var emptyText = _all.Count == 0 ? L("UnavailableDetail", "The embedded third-party license catalog could not be loaded.") :
                    L("NoResultsDetail", "Try changing the search or license filter.");
                UiFont.BindReadingText(_rtb, emptyText);
                _rtb.Text = emptyText;
                return;
            }
            _selectedName.Text = c.Name;
            _selectedMeta.Text = Metadata(c);
            var sb = new StringBuilder();
            sb.AppendLine(c.Name + (string.IsNullOrEmpty(c.Version) ? "" : "  v" + c.Version));
            var moduleDescription = ModuleDescription(c);
            if (!string.IsNullOrEmpty(moduleDescription))
            {
                sb.AppendLine(moduleDescription);
                sb.AppendLine();
            }
            if (!string.IsNullOrEmpty(c.License)) sb.AppendLine(L("LicenseLabel", "License: ") + c.License);
            if (!string.IsNullOrEmpty(c.ProjectUrl)) sb.AppendLine(L("ProjectLabel", "Project: ") + c.ProjectUrl);
            if (!string.IsNullOrEmpty(c.LicenseUrl)) sb.AppendLine(L("LicenseUrlLabel", "License URL: ") + c.LicenseUrl);
            if (!string.IsNullOrEmpty(c.SourceUrl)) sb.AppendLine(L("SourceLabel", "Corresponding source: ") + c.SourceUrl);
            if (!string.IsNullOrEmpty(c.LicenseOrigin)) sb.AppendLine(L("LicenseOrigin", "License text source: ") + c.LicenseOrigin);
            if (!string.IsNullOrEmpty(c.NoticeOrigin)) sb.AppendLine(L("NoticeOrigin", "Additional text source: ") + c.NoticeOrigin);
            foreach (var pkg in c.Packages ?? new List<ThirdPartyPackage>())
            {
                if (pkg == null) continue;
                sb.AppendLine(pkg.Id + " " + pkg.Version);
                if (!string.IsNullOrEmpty(pkg.Copyright)) sb.AppendLine(pkg.Copyright);
            }
            sb.AppendLine();
            if (c.MissingLicense || c.MissingNotice)
            {
                sb.AppendLine(L("Incomplete", "LICENSE OR NOTICE TEXT UNAVAILABLE"));
                if (c.MissingLicense) sb.AppendLine(L("MissingLicense", "The embedded license text could not be read."));
                if (c.MissingNotice) sb.AppendLine(L("MissingNotice", "The declared embedded notice text could not be read."));
                sb.AppendLine(L("ExportUnavailable", "Copy and save are unavailable for incomplete text."));
                sb.AppendLine();
            }

            if (!string.IsNullOrEmpty(c.NoticeText))
            {
                sb.AppendLine("==== NOTICE ====");
                if (!string.IsNullOrEmpty(c.NoticeContext))
                    sb.AppendLine(L("PreviousAttribution", "Previously bundled attribution; not the version-specific upstream license file."));
                sb.AppendLine(c.NoticeText);
                sb.AppendLine();
            }
            if (!string.IsNullOrEmpty(c.LicenseText))
            {
                sb.AppendLine("==== LICENSE ====");
                sb.AppendLine(c.LicenseText);
            }
            // Only the metadata is localized; the original embedded legal texts
            // are always shown in full and exported together with attribution.
            var documentText = sb.ToString();
            UiFont.BindReadingText(_rtb, documentText);
            _rtb.Text = documentText;
            _rtb.SelectionStart = 0;
            _rtb.ScrollToCaret();
        }

        private static bool IsWebUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        private void OpenSelectedUrl(string kind)
        {
            var c = SelectedComponent;
            if (c == null) return;
            var url = kind == "source" ? c.SourceUrl : kind == "project" ? c.ProjectUrl : c.LicenseUrl;
            if (!IsWebUrl(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { _status.Text = L("OpenFailed", "Could not open the website."); }
        }

        private void CopyCurrentText()
        {
            if (SelectedComponent == null || !SelectedComponent.CanExport || string.IsNullOrEmpty(_rtb.Text)) return;
            try
            {
                Clipboard.SetText(_rtb.Text);
                _status.Text = L("Copied", "Copied.");
            }
            catch { _status.Text = L("CopyFailed", "Could not copy text."); }
        }

        private void SaveCurrentText()
        {
            if (SelectedComponent == null || !SelectedComponent.CanExport || string.IsNullOrEmpty(_rtb.Text)) return;
            using (var sfd = new SaveFileDialog())
            {
                sfd.Title = L("SaveTitle", "Save license and notice text");
                sfd.Filter = L("FileFilter", "Text file (*.txt)|*.txt|All files (*.*)|*.*");
                sfd.FileName = "ThirdParty-Licenses.txt";
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    System.IO.File.WriteAllText(sfd.FileName, _rtb.Text, new UTF8Encoding(false));
                    _status.Text = L("Saved", "Saved.");
                }
                catch { _status.Text = L("SaveFailed", "Could not save the file."); }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F))
            {
                _txtSearch.Focus();
                _txtSearch.SelectAll();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ApplyDialogTheme()
        {
            ThemeColors.Refresh();
            _lastDark = ThemeColors.IsDark;
            _lastContrast = SystemInformation.HighContrast;
            SuspendLayout();
            try
            {
                ThemeColors.ApplyTree(this);
                // Apply the actual design roles to the document and list; the
                // native controls continue to own editing, scrolling and focus.
                _lv.BackColor = SettingsPalette.Card;
                _lv.ForeColor = SettingsPalette.Text;
                ThemeColors.ApplyNativeTheme(_lv);
                _rtb.BackColor = SettingsPalette.ReadOnly;
                _rtb.ForeColor = SettingsPalette.Text;
                _description.ForeColor = SettingsPalette.Muted;
                _resultCount.ForeColor = SettingsPalette.Muted;
                _selectedMeta.ForeColor = SettingsPalette.Muted;
                _status.ForeColor = SettingsPalette.Muted;
                ThemeColors.ApplyTitleBar(this);
                _lv.Invalidate();
            }
            finally { ResumeLayout(true); }
        }

        private void SystemThemeChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color &&
                e.Category != UserPreferenceCategory.VisualStyle && e.Category != UserPreferenceCategory.Accessibility) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed) return;
                    ThemeColors.Refresh();
                    if (_lastDark != ThemeColors.IsDark || _lastContrast != SystemInformation.HighContrast ||
                        e.Category == UserPreferenceCategory.Color && SystemInformation.HighContrast)
                        ApplyDialogTheme();
                }));
            }
            catch (InvalidOperationException) { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _subscribed)
            {
                SystemEvents.UserPreferenceChanged -= SystemThemeChanged;
                _subscribed = false;
            }
            base.Dispose(disposing);
            if (disposing)
            {
                _nameFont?.Dispose();
                _titleFont?.Dispose();
                _appFont?.Dispose();
            }
        }
    }
}
