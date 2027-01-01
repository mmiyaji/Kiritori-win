using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Kiritori.Services.Logging;
using Kiritori.Services.Extensions;
using Kiritori.Helpers;

namespace Kiritori
{
    public partial class PrefForm
    {
        private TableLayoutPanel _moduleCards;
        private Label _moduleStatus;
        private Button _btnExtRefresh;
        private List<ExtRow> _extRows = new List<ExtRow>();
        private readonly List<ModuleCard> _moduleViews = new List<ModuleCard>();
        private bool _extensionsBusy;
        private bool _extensionsRowsCurrent;
        private bool _extensionsInitialLoadFinished;
        private string _moduleFocusId, _moduleFocusAction;
        private bool _restoreModuleFocus;

        private sealed class ExtRow
        {
            public string Id { get; set; }
            public string Name { get; set; }
            public string RepoVersion { get; set; }
            public string InstalledVersion { get; set; }
            public bool Installed { get; set; }
            public bool HasManagedSelection { get; set; }
            public bool SecurityUpgrade { get; set; }
            public bool Enabled { get; set; }
            public bool NeedsInstall { get; set; }
            public bool CanInstall { get; set; }
            public string Description { get; set; }
            public ExtensionManifest ManifestRef { get; set; }
        }

        private sealed class ModuleCard
        {
            internal ExtRow Row;
            internal GroupBox Card;
            internal Label Status, Description, Versions, Notice;
            internal Button Primary, Toggle, More;
            internal FlowLayoutPanel Actions;
            internal ContextMenuStrip Menu;
            internal ToolStripMenuItem Reinstall, OpenFolder, Uninstall;
        }

        private void BuildExtensionsTab()
        {
            var stack = AddPageStack(tabExtensions);
            var intro = new TableLayoutPanel
            {
                ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 8)
            };
            intro.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            intro.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var description = new Label
            {
                Text = SR.T("Modules.Intro", "Add optional capabilities to Kiritori."),
                Tag = "loc:Modules.Intro", AutoSize = true,
                Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 6, 3)
            };
            _btnExtRefresh = NewModuleButton("refresh");
            _btnExtRefresh.Text = SR.T("Button.Extensions.Refresh", "Refresh");
            _btnExtRefresh.Click += (_, __) => ReloadExtensionsIntoGrid();
            intro.Controls.Add(description, 0, 0);
            intro.Controls.Add(_btnExtRefresh, 1, 0);
            intro.SizeChanged += (_, __) =>
            {
                var size = new Size(Math.Max(70, intro.ClientSize.Width - _btnExtRefresh.PreferredSize.Width - 18), 0);
                if (description.MaximumSize != size) description.MaximumSize = size;
            };
            stack.Controls.Add(intro, 0, 0);
            // One stable status position: reuse the intro line while checking
            // or reporting an error. Never push the cards down with a new row.
            _moduleStatus = description;
            _moduleCards = NewSettingsRows(1);
            _moduleCards.BackColor = SettingsPalette.Canvas;
            stack.Controls.Add(_moduleCards, 0, 1);
            stack.Controls.Add(BuildEnhancedOcrCard(), 0, 2);
            stack.Controls.Add(BuildGlmOcrCard(), 0, 3);
            _moduleCards.SizeChanged += (_, __) => UpdateModuleTextWidths();
            UpdateExtButtons();
        }

        private static Button NewModuleButton(string action)
        {
            return new SettingsActionButton
            {
                Name = "ModuleAction_" + action, AutoSize = true, Anchor = AnchorStyles.Left,
                FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 3, 6, 3),
                MinimumSize = new Size(0, 34), UseVisualStyleBackColor = true
            };
        }

        private static Label NewModuleLabel(Color color)
        {
            return new Label
            {
                AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 0, 3),
                ForeColor = color, UseMnemonic = false
            };
        }

        private ModuleCard CreateModuleCard(ExtRow row)
        {
            var view = new ModuleCard { Row = row, Card = NewGroup(row.Name) };
            view.Card.Name = "ModuleCard_" + row.Id;
            view.Card.AccessibleName = row.Name;
            var body = NewSettingsRows(1);
            view.Status = NewModuleLabel(SettingsPalette.Text);
            view.Description = NewModuleLabel(SettingsPalette.Text);
            view.Versions = NewModuleLabel(SettingsPalette.Muted);
            view.Notice = NewModuleLabel(SettingsPalette.Text);
            body.Controls.Add(view.Status, 0, 0);
            body.Controls.Add(view.Description, 0, 1);
            body.Controls.Add(view.Versions, 0, 2);
            body.Controls.Add(view.Notice, 0, 3);

            // Actions remain next to their module. Native controls provide Tab,
            // Enter/Space, focus cues and Windows high-contrast behavior.
            var actions = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(0)
            };
            view.Actions = actions;
            view.Primary = NewModuleButton("primary");
            view.Toggle = NewModuleButton("toggle");
            view.More = NewModuleButton("more");
            view.Primary.Name += "_" + row.Id;
            view.Toggle.Name += "_" + row.Id;
            view.More.Name += "_" + row.Id;
            view.Primary.Click += (_, __) => DoInstallOrUpdateSelected(row);
            view.Toggle.Click += (_, __) => DoEnableDisableSelected(row);
            foreach (var button in new[] { view.Primary, view.Toggle, view.More })
                button.Enter += (_, __) => { _moduleFocusId = row.Id; _moduleFocusAction = button.Name; };
            view.Menu = new ContextMenuStrip();
            UiFont.Bind(view.Menu, 9f);
            view.Reinstall = new ToolStripMenuItem();
            view.OpenFolder = new ToolStripMenuItem();
            view.Uninstall = new ToolStripMenuItem();
            view.Reinstall.Click += (_, __) => DoInstallOrUpdateSelected(row);
            view.OpenFolder.Click += (_, __) => DoOpenFolderSelected(row);
            view.Uninstall.Click += (_, __) => DoUninstallSelected(row);
            view.Menu.Items.AddRange(new ToolStripItem[] { view.Reinstall, view.OpenFolder, view.Uninstall });
            view.Menu.Opening += (_, e) =>
            {
                if (GetActionableRow(row) == null) e.Cancel = true;
            };
            view.More.Click += (_, __) =>
            {
                if (GetActionableRow(row) != null)
                    view.Menu.Show(view.More, new Point(0, view.More.Height));
            };
            view.Card.Disposed += (_, __) => view.Menu.Dispose();
            actions.Controls.AddRange(new Control[] { view.Primary, view.Toggle, view.More });
            body.Controls.Add(actions, 0, 4);
            view.Card.Controls.Add(body);
            RefreshModuleCardText(view);
            StyleSettingsCard(view.Card);
            return view;
        }

        private void RefreshModuleCardText(ModuleCard view)
        {
            var row = view.Row;
            bool repair = !row.Installed && (row.HasManagedSelection || !string.IsNullOrWhiteSpace(row.InstalledVersion));
            var status = row.SecurityUpgrade ? SR.T("Extensions.Status.SecurityUpgrade", "Security update required") :
                repair ? SR.T("Extensions.Status.RepairRequired", "Repair required") :
                row.Installed ? (row.Enabled ? SR.T("Modules.Status.Enabled", "Installed • Enabled") :
                    SR.T("Modules.Status.Disabled", "Installed • Disabled")) :
                    SR.T("Modules.Status.NotInstalled", "Not installed");
            if (row.Installed && row.NeedsInstall && !row.SecurityUpgrade)
                status += " · " + SR.T("Modules.Status.UpdateAvailable", "Update available");
            view.Status.Text = status;
            view.Status.ForeColor = (row.SecurityUpgrade || repair) && !SystemInformation.HighContrast
                ? SettingsPalette.Warning : SettingsPalette.Text;

            bool ffmpeg = string.Equals(row.Id, "ffmpeg", StringComparison.OrdinalIgnoreCase);
            view.Description.Text = ffmpeg ? SR.T("Modules.Ffmpeg.Purpose", "Enables MP4 and GIF recording in Live Preview.") : row.Description;
            view.Description.Visible = !string.IsNullOrWhiteSpace(view.Description.Text);
            var installed = string.IsNullOrWhiteSpace(row.InstalledVersion)
                ? SR.T("Modules.Version.None", "None") : row.InstalledVersion;
            view.Versions.Text = SR.F("Modules.Versions", "Installed: {0}    |    Available: {1}",
                installed, string.IsNullOrWhiteSpace(row.RepoVersion) ? "—" : row.RepoVersion);

            var notices = new List<string>();
            if (ffmpeg && !string.IsNullOrWhiteSpace(Properties.Settings.Default.FfmpegPath))
                notices.Add(SR.T("Extensions.Status.ExternalConfigured", "Explicit external FFmpeg path is checked separately when recording."));
            if (!row.CanInstall && (row.NeedsInstall || row.SecurityUpgrade))
                notices.Add(SR.T("Modules.InstallUnavailable", "Installation is currently unavailable. Refresh to check again."));
            view.Notice.Text = string.Join(Environment.NewLine, notices);
            view.Notice.Visible = notices.Count > 0;

            bool needsPrimary = row.NeedsInstall || row.SecurityUpgrade;
            view.Primary.Visible = needsPrimary;
            view.Primary.Text = row.SecurityUpgrade || (row.Installed && row.NeedsInstall)
                ? SR.T("Modules.Action.Update", "Update")
                : repair ? SR.T("Modules.Action.Repair", "Repair") : SR.T("Modules.Action.Install", "Install");
            view.Toggle.Visible = row.Installed;
            view.Toggle.Text = row.Enabled ? SR.T("Button.Extensions.Disable", "Disable") : SR.T("Button.Extensions.Enable", "Enable");
            view.More.Text = SR.T("Modules.Action.More", "More options…");
            view.Reinstall.Text = SR.T("Button.Extensions.Reinstall", "Reinstall");
            view.OpenFolder.Text = SR.T("Button.Extensions.OpenFolder", "Open Folder");
            view.Uninstall.Text = SR.T("Button.Extensions.Uninstall", "Uninstall");
            view.Reinstall.Available = row.CanInstall && !needsPrimary;
            view.OpenFolder.Available = row.Installed;
            view.Uninstall.Available = row.HasManagedSelection;
            view.More.Visible = view.Reinstall.Available || view.OpenFolder.Available || view.Uninstall.Available;
            foreach (var button in new[] { view.Primary, view.Toggle, view.More })
                button.AccessibleName = row.Name + ": " + button.Text;
        }

        private void UpdateModuleTextWidths()
        {
            if (_moduleCards == null || _moduleCards.IsDisposed) return;
            var size = new Size(Math.Max(70, _moduleCards.ClientSize.Width - 40), 0);
            foreach (var view in _moduleViews)
            {
                foreach (var label in new[] { view.Status, view.Description, view.Versions, view.Notice })
                    if (label.MaximumSize != size) label.MaximumSize = size;
                if (view.Actions.MaximumSize != size) view.Actions.MaximumSize = size;
            }
        }

        private void RenderModuleCards()
        {
            _moduleCards.SuspendLayout();
            try
            {
                foreach (var view in _moduleViews.ToArray())
                {
                    _moduleCards.Controls.Remove(view.Card);
                    view.Card.Dispose();
                }
                _moduleViews.Clear();
                _moduleCards.RowCount = 0;
                _moduleCards.RowStyles.Clear();
                foreach (var row in _extRows)
                {
                    var view = CreateModuleCard(row);
                    _moduleCards.Controls.Add(view.Card, 0, _moduleViews.Count);
                    _moduleViews.Add(view);
                }
                UpdateModuleTextWidths();
            }
            finally { _moduleCards.ResumeLayout(true); }
        }

        private void RestoreModuleFocus()
        {
            bool restore = _restoreModuleFocus;
            _restoreModuleFocus = false;
            if (!restore || tabControl.SelectedTab != tabExtensions || !Visible || !ContainsFocus) return;
            // Don't steal focus after the user navigated to a different area.
            var active = ActiveControl;
            if (active != null && !tabExtensions.Contains(active) && active != tabControl) return;
            var view = _moduleViews.FirstOrDefault(card => card.Row.Id == _moduleFocusId);
            if (view == null) return;
            var buttons = new[] { view.Primary, view.Toggle, view.More };
            var button = buttons.FirstOrDefault(b => b.Name == _moduleFocusAction && b.Visible && b.Enabled)
                ?? buttons.FirstOrDefault(b => b.Visible && b.Enabled);
            if (button != null) button.Focus();
        }

        private void RefreshExtensionCardTexts()
        {
            if (!ExtensionsUiAvailable) return;
            _moduleCards.SuspendLayout();
            try
            {
                foreach (var view in _moduleViews) RefreshModuleCardText(view);
                UpdateModuleTextWidths();
                UpdateExtButtons();
            }
            finally { _moduleCards.ResumeLayout(true); }
        }

        private async void ReloadExtensionsIntoGrid()
        {
            if (!BeginExtensionsOperation()) return;
            try { await ReloadExtensionsCoreAsync(); }
            finally { EndExtensionsOperation(); }
        }

        // A single UI-thread operation owns the cards until the asynchronous
        // refresh/mutation completes. No actions use stale or unverified rows.
        private bool ExtensionsUiAvailable => !IsDisposed && !Disposing &&
            _moduleCards != null && !_moduleCards.IsDisposed && !_moduleCards.Disposing;

        private bool BeginExtensionsOperation()
        {
            if (_extensionsBusy || !ExtensionsUiAvailable) return false;
            _restoreModuleFocus = tabControl.SelectedTab == tabExtensions &&
                (_moduleCards.ContainsFocus || _moduleViews.Any(view => view.Menu.Visible));
            _extensionsBusy = true;
            UpdateExtButtons();
            return true;
        }

        private void EndExtensionsOperation()
        {
            _extensionsBusy = false;
            _extensionsInitialLoadFinished = true;
            if (ExtensionsUiAvailable)
            { UpdateExtButtons(); RestoreModuleFocus(); }
        }

        private async Task ReloadExtensionsCoreAsync()
        {
            if (!ExtensionsUiAvailable) return;
            var cards = _moduleCards;
            _extensionsRowsCurrent = false;
            UpdateExtButtons();
            try
            {
                var rows = await Task.Run(() =>
                {
                    var result = new List<ExtRow>();
                    var manifests = ExtensionsManager.LoadRepoManifests() ?? Enumerable.Empty<ExtensionManifest>();
                    foreach (var m in manifests)
                    {
                        var id = m.Id ?? "";
                        // Preserve the existing digest and compatibility checks.
                        var installed = ExtensionsManager.IsInstalled(id);
                        var instVer = ExtensionsManager.InstalledVersion(id) ?? "";
                        result.Add(new ExtRow
                        {
                            Id = id,
                            Name = m.DisplayName ?? id,
                            RepoVersion = m.DisplayVersion,
                            InstalledVersion = instVer,
                            SecurityUpgrade = ExtensionsManager.RequiresSecurityUpgrade(id),
                            Installed = installed,
                            HasManagedSelection = ExtensionsManager.HasManagedSelection(),
                            Enabled = installed && ExtensionsManager.IsEnabled(id),
                            NeedsInstall = !installed || ExtensionsManager.IsUpdate(m),
                            CanInstall = ExtensionsManager.CanInstall(m),
                            Description = m.Description ?? "",
                            ManifestRef = m
                        });
                    }
                    return result.OrderBy(r => r.Name).ToList();
                });
                if (!ExtensionsUiAvailable || !ReferenceEquals(cards, _moduleCards)) return;
                _extRows = rows;
                RenderModuleCards();
                _extensionsRowsCurrent = true;
            }
            catch (Exception ex)
            {
                Log.Error("Failed to load extensions list: " + ex.Message, "Extensions");
                if (ExtensionsUiAvailable && ReferenceEquals(cards, _moduleCards))
                    ShowExtensionsError(SR.T("Extensions.Errors.LoadFailed", "Failed to load extension repository."), ex, MessageBoxIcon.Warning);
                // Failed refresh leaves operations disabled until verified again.
            }
        }

        private ExtRow GetActionableRow(ExtRow row)
            => !_extensionsBusy && _extensionsRowsCurrent && ExtensionsUiAvailable &&
                row != null && _extRows.Contains(row) ? row : null;

        private void UpdateExtButtons()
        {
            if (!ExtensionsUiAvailable || _btnExtRefresh == null || _btnExtRefresh.IsDisposed) return;
            bool has = !_extensionsBusy && _extensionsRowsCurrent;
            _btnExtRefresh.Enabled = !_extensionsBusy;
            RefreshEnhancedOcrCard();
            _btnExtRefresh.Text = SR.T("Button.Extensions.Refresh", "Refresh");
            _moduleStatus.Text = _extensionsBusy ? SR.T("Modules.Status.Checking", "Checking module availability…") :
                !_extensionsRowsCurrent && _extensionsActivated
                    ? SR.T("Modules.Status.CheckFailed", "Module status could not be verified. Refresh to try again.")
                    : _extensionsRowsCurrent && _extRows.Count == 0
                        ? SR.T("Modules.Status.Empty", "No additional modules are available.") :
                        SR.T("Modules.Intro", "Add optional capabilities to Kiritori.");
            foreach (var view in _moduleViews)
            {
                view.Primary.Enabled = has && view.Row.CanInstall;
                view.Toggle.Enabled = has && view.Row.Installed;
                view.More.Enabled = has;
                view.Reinstall.Enabled = has && view.Row.CanInstall;
                view.OpenFolder.Enabled = has && view.Row.Installed;
                view.Uninstall.Enabled = has && view.Row.HasManagedSelection;
                if (!has && view.Menu.Visible) view.Menu.Close();
            }
        }
        private void ShowExtensionsError(string message, Exception ex, MessageBoxIcon icon = MessageBoxIcon.Error)
        {
            if (!ExtensionsUiAvailable) return;
            MessageBox.Show(this, message + (ex == null ? "" : "\n" + ex.Message),
                SR.T("Tab.Extensions", "Extensions"), MessageBoxButtons.OK, icon);
        }

        private async Task ExecuteExtensionsActionAsync(Func<Task> action, string error)
        {
            if (!BeginExtensionsOperation()) return;
            try { await action(); }
            catch (Exception ex)
            {
                Log.Error(error + " " + ex.Message, "Extensions");
                ShowExtensionsError(error, ex);
            }
            finally
            {
                try { await ReloadExtensionsCoreAsync(); }
                finally { EndExtensionsOperation(); }
            }
        }

        private async void DoInstallOrUpdateSelected(ExtRow requested)
        {
            var r = GetActionableRow(requested);
            if (r == null || r.ManifestRef == null || !r.CanInstall) return;
            await ExecuteExtensionsActionAsync(() =>
            {
                // ExtDownloadDialog owns the only confirmation and the modal
                // UI. Do not disable the owner manually or re-enable an install
                // that the manager already published as enabled.
                if (ExtDownloadDialog.Run(this, r.ManifestRef))
                    Log.Info($"[ExtensionsUI] Installed: {r.Id} {r.RepoVersion}", "Extensions");
                return Task.CompletedTask;
            }, SR.T("Extensions.InstallDialog.InstallFailed", "Installation failed"));
        }

        private async void DoEnableDisableSelected(ExtRow requested)
        {
            var r = GetActionableRow(requested);
            if (r == null || !r.Installed) return;
            await ExecuteExtensionsActionAsync(() => Task.Run(() =>
            {
                ExtensionsManager.Enable(r.Id, !r.Enabled);
                Log.Info($"{(!r.Enabled ? "Enabled" : "Disabled")}: {r.Id}", "Extensions");
            }), SR.T("Extensions.Errors.OperationFailed", "Operation failed:"));
        }

        private async void DoUninstallSelected(ExtRow requested)
        {
            var r = GetActionableRow(requested);
            if (r == null || !r.HasManagedSelection) return;
            await ExecuteExtensionsActionAsync(async () =>
            {
                if (MessageBox.Show(this, SR.F("Extensions.ConfirmUninstall", "Uninstall \"{0}\"?", r.Name),
                    SR.T("Tab.Extensions", "Extensions"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                await Task.Run(() =>
                {
                    ExtensionsManager.Uninstall(r.Id);
                    Log.Info($"Uninstalled: {r.Id}", "Extensions");
                });
            }, SR.T("Extensions.Errors.UninstallFailed", "Uninstall failed:"));
        }

        private async void DoOpenFolderSelected(ExtRow requested)
        {
            var r = GetActionableRow(requested);
            if (r == null || !r.Installed) return;
            await ExecuteExtensionsActionAsync(async () =>
            {
                // Revalidate the actual managed generation, including portable
                // roots, in the background. Never trust a cached folder path.
                string open = await Task.Run(() => ExtensionsManager.InstalledDirectory(r.Id));
                if (!ExtensionsUiAvailable) return;
                if (string.IsNullOrEmpty(open))
                {
                    ShowExtensionsError(SR.T("Extensions.Errors.FolderNotFound", "Install folder not found."), null, MessageBoxIcon.Information);
                    return;
                }
                using (Process.Start(new ProcessStartInfo { FileName = open, UseShellExecute = true })) { }
            }, SR.T("Extensions.Errors.OperationFailed", "Operation failed:"));
        }
    }
}



