using Kiritori.Helpers;
using Kiritori.Services.History;
using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class PrefForm
    {
        private readonly List<Control> _tabLayoutBatch = new List<Control>();
        private bool _tabActivationQueued;
        private Timer _tabPreparationTimer;
        private bool _preparationStarted;
        private bool _wasMinimized;
        private IEnumerator<int> _shortcutPreparation;
        private readonly HashSet<TabPage> _failedTabPreparation = new HashSet<TabPage>();
        private bool _advancedActivated, _extensionsActivated, _historyActivated;
        private TabPage _loadingPage;
        private Label _tabLoadingLabel;
        private int _tabLoadingStartedAt;
        private const int LoadingTextDelayMs = 180;
        private int _lastTabNavigation;
        private const int PrewarmDelayMs = 550;
        

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO { internal uint Size; internal uint Time; }
        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        private void InitializeTabActivation()
        {
            tabControl.Deselecting += (s, e) => BeginTabLayout(e.TabPage);
            tabControl.Selecting += (s, e) => BeginTabLayout(e.TabPage);
            tabControl.Selected += (s, e) =>
            {
                _lastTabNavigation = Environment.TickCount;
                QueueTabActivation();
            };
            Shown += (s, e) =>
            {
                _preparationStarted = true;
                _lastTabNavigation = Environment.TickCount;
                QueueTabActivation();
            };
            VisibleChanged += (s, e) =>
            {
                if (_preparationStarted && Visible) QueueTabActivation();
                else if (!Visible)
                {
                    _tabPreparationTimer?.Stop();
                    StopLazyThumbLoad();
                    PauseHistoryDetail();
                }
            };
            Resize += (s, e) =>
            {
                if (!_preparationStarted) return;
                if (WindowState == FormWindowState.Minimized)
                {
                    _wasMinimized = true;
                    _tabPreparationTimer?.Stop();
                    StopLazyThumbLoad();
                    PauseHistoryDetail();
                }
                else if (Visible && _wasMinimized)
                {
                    _wasMinimized = false;
                    QueueTabActivation();
                }
                else if (Visible) StartTabPreparation();
            };
        }

        private void BeginTabLayout(TabPage page)
        {
            if (!IsHandleCreated || IsDisposed || Disposing) return;
            if (_tabLayoutBatch.Count == 0)
            {
                tabControl.SuspendLayout();
                _tabLayoutBatch.Add(tabControl);
            }
            // Only the old and new pages can change visibility during a switch.
            // Suspending every cached page on every switch adds avoidable work.
            if (page != null && !_tabLayoutBatch.Contains(page))
                SuspendTabLayout(page, _tabLayoutBatch);
            QueueTabActivation();
        }

        private static void SuspendTabLayout(Control root, List<Control> batch)
        {
            root.SuspendLayout();
            batch.Add(root);
            foreach (Control child in root.Controls)
                if (child.HasChildren) SuspendTabLayout(child, batch);
        }

        private void ReleaseTabLayout() => ResumeTabLayout(_tabLayoutBatch);

        private static void ResumeTabLayout(List<Control> batch)
        {
            for (int i = batch.Count - 1; i >= 0; i--)
                if (!batch[i].IsDisposed) batch[i].ResumeLayout(false);
            batch.Clear();
        }

        private void QueueTabActivation()
        {
            if (_tabActivationQueued || !IsHandleCreated || IsDisposed || Disposing) return;
            _tabActivationQueued = true;
            try { BeginInvoke((Action)ActivateCurrentTab); }
            catch (InvalidOperationException) { _tabActivationQueued = false; ReleaseTabLayout(); }
        }

        private bool TabNeedsBuild(TabPage page)
        {
            return (page == tabAdvanced && !_advancedBuilt)
                || (page == tabExtensions && !_extensionsBuilt)
                || (page == tabAppearance && !_appearanceBuilt)
                || (page == tabCapture && !_captureBuilt)
                || (page == tabRecording && !_recordingBuilt)
                || (page == tabShortcuts && !_shortcutsBuilt)
                || (page == tabHistory && !_historyBuilt);
        }

        private bool TabNeedsData(TabPage page) =>
            (page == tabAdvanced && !_advancedActivated) ||
            (page == tabExtensions && (!_extensionsActivated || (_extensionsBusy && !_extensionsInitialLoadFinished))) ||
            (page == tabHistory && !_historyActivated);

        private bool TabNeedsWork(TabPage page) =>
            page != null && !_failedTabPreparation.Contains(page) &&
            (TabNeedsBuild(page) || TabNeedsData(page));

        private bool CanPrepareTabs => _preparationStarted && Visible &&
            WindowState != FormWindowState.Minimized && !_languageChanging && !IsDisposed && !Disposing;

        private TabPage NextPrewarmPage()
        {
            // These are only UI shells. History snapshots, the Advanced value
            // grid and module catalogue are NOT read until an actual visit.
            foreach (var page in new[] { tabCapture, tabAppearance, tabRecording,
                tabShortcuts, tabHistory, tabExtensions, tabAdvanced })
                if (TabNeedsBuild(page) && !_failedTabPreparation.Contains(page))
                    return page;
            return null;
        }

        private void StartTabPreparation()
        {
            if (!CanPrepareTabs || _tabPreparationTimer?.Enabled == true) return;
            if (!TabNeedsWork(tabControl.SelectedTab) && NextPrewarmPage() == null) return;
            if (_tabPreparationTimer == null)
            {
                _tabPreparationTimer = new Timer { Interval = 20 };
                _tabPreparationTimer.Tick += PrepareTabTick;
            }
            _tabPreparationTimer.Start();
        }

        private void ActivateCurrentTab()
        {
            _tabActivationQueued = false;
            ReleaseTabLayout();
            if (IsDisposed || Disposing || _languageChanging) return;
            var page = tabControl.SelectedTab;
            if (page != tabHistory) { StopLazyThumbLoad(); PauseHistoryDetail(); }
            if (page == null) return;

            // A loading label belongs only to the currently selected page.
            if (_loadingPage != null && _loadingPage != page) HideTabLoading();
            if (_failedTabPreparation.Contains(page)) ShowTabLoading(page, true);
            else if (!TabNeedsWork(page))
            {
                page.PerformLayout();
                if (page == tabHistory) ShowPendingHistory();
            }
            else
            {
                // Present a stable placeholder before starting the first
                // preparation slice. Warm pages never show it. The low-priority
                // timer permits painting and another navigation click first.
                ShowTabLoading(page, false);
            }
            StartTabPreparation();
        }

        private bool UserIdleForPrewarm()
        {
            if (unchecked(Environment.TickCount - _lastTabNavigation) < PrewarmDelayMs) return false;
            if (Form.ActiveForm != null && Form.ActiveForm != this) return false;
            var info = new LASTINPUTINFO { Size = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return !GetLastInputInfo(ref info) || unchecked((uint)Environment.TickCount - info.Time) >= 300;
        }

        private void PrepareTabTick(object sender, EventArgs e)
        {
            if (!CanPrepareTabs)
            {
                _tabPreparationTimer?.Stop();
                return;
            }
            // Do not contend with an owned modal dialog or another app window.
            if (Form.ActiveForm != null && Form.ActiveForm != this)
            {
                _tabPreparationTimer.Interval = 80;
                return;
            }
            // Always prioritize a real selection over an idle preparation.
            var selected = tabControl.SelectedTab;
            if (_loadingPage == selected && !TabNeedsWork(selected) && !_failedTabPreparation.Contains(selected)) HideTabLoading();
            var page = TabNeedsWork(selected) ? selected :
                UserIdleForPrewarm() ? NextPrewarmPage() : null;
            if (page == null)
            {
                if (NextPrewarmPage() == null) _tabPreparationTimer.Stop();
                else _tabPreparationTimer.Interval = 80;
                return;
            }
            _tabPreparationTimer.Interval = page == selected ? 20 : 45;
            if (page == selected && _loadingPage != page)
            {
                ShowTabLoading(page, false);
                return; // give the placeholder a paint turn before any work
            }

            try
            {
                if (TabNeedsBuild(page))
                    PreparePageStep(page);
                else if (page == selected)
                    ActivatePageData(page);

                if (!TabNeedsWork(page) && _loadingPage == page) HideTabLoading();
                else if (_loadingPage == page) ShowTabLoading(page, false);
            }
            catch (Exception ex)
            {
                Log.Error("Could not prepare settings page " + page.Text, "Settings", ex);
                _failedTabPreparation.Add(page);
                if (page == tabShortcuts)
                {
                    _shortcutPreparation?.Dispose();
                    _shortcutPreparation = null;
                }
                if (page == selected) ShowTabLoading(page, true);
            }
        }

        private void PreparePageStep(TabPage page)
        {
            bool oldLoading = _loadingUi;
            _loadingUi = true;
            // Each pass runs on the WinForms thread, but the shortcut page
            // yields after a few detached rows and the timer yields between pages.
            // No WinForms controls are created or mutated on a worker thread.
            page.SuspendLayout();
            try
            {
                if (page == tabShortcuts)
                {
                    if (_shortcutPreparation == null)
                        _shortcutPreparation = PrepareShortcutsTab().GetEnumerator();
                    if (_shortcutPreparation.MoveNext()) return;
                    _shortcutPreparation.Dispose();
                    _shortcutPreparation = null;
                    _shortcutsBuilt = true;
                }
                else
                {
                    if (page == tabAdvanced) { BuildAdvancedTab(); _advancedBuilt = true; }
                    else if (page == tabExtensions) { BuildExtensionsTab(); _extensionsBuilt = true; }
                    else if (page == tabAppearance) { BuildAppearanceTab(); _appearanceBuilt = true; }
                    else if (page == tabCapture) { BuildCaptureTab(); _captureBuilt = true; }
                    else if (page == tabRecording) { BuildRecordingTab(); _recordingBuilt = true; }
                    else if (page == tabHistory) { BuildHistoryTab(); _historyBuilt = true; }
                }
                if (page == tabAdvanced || page == tabExtensions || page == tabHistory)
                    StyleSettingsPage(page);
            }
            finally
            {
                _loadingUi = oldLoading;
                page.ResumeLayout(page == tabControl.SelectedTab && !TabNeedsBuild(page));
                if (!TabNeedsBuild(page))
                    foreach (Control child in page.Controls)
                        if (child is TableLayoutPanel) child.PerformLayout();
            }
        }

        private void ActivatePageData(TabPage page)
        {
            if (page == tabAdvanced && !_advancedActivated)
            {
                ReloadSettingsIntoGrid();
                _advancedActivated = true;
            }
            else if (page == tabExtensions && !_extensionsActivated)
            {
                _extensionsActivated = true;
                ReloadExtensionsIntoGrid();
            }
            else if (page == tabHistory && !_historyActivated)
            {
                if (!_historyRefreshPending) SetupHistoryTabIfNeededAndShow(HistoryBridge.GetSnapshot());
                ShowPendingHistory();
                _historyActivated = true;
            }
            if (page != tabExtensions || !_extensionsBusy) page.PerformLayout();
        }

        private void ShowTabLoading(TabPage page, bool failed)
        {
            if (_loadingPage != page || _tabLoadingLabel == null || _tabLoadingLabel.IsDisposed)
            {
                HideTabLoading();
                _loadingPage = page;
                _tabLoadingStartedAt = Environment.TickCount;
                _tabLoadingLabel = new Label
                {
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = SettingsPalette.Muted,
                    BackColor = SettingsPalette.Canvas,
                    Tag = "_loadingOverlay"
                };
            }
            // Some shell builders clear the tab before adding the actual
            // grid. Clear detaches the overlay; restore it before painting.
            if (_tabLoadingLabel.Parent != page) page.Controls.Add(_tabLoadingLabel);
            _tabLoadingLabel.Text = failed
                ? SR.T("Settings.LoadFailed", "Could not load settings. Close and reopen this window to retry.")
                : unchecked(Environment.TickCount - _tabLoadingStartedAt) >= LoadingTextDelayMs
                    ? SR.T("Settings.Loading", "Loading...") : string.Empty;
            _tabLoadingLabel.BringToFront();
        }

        private void HideTabLoading()
        {
            var label = _tabLoadingLabel;
            _tabLoadingLabel = null;
            _loadingPage = null;
            if (label != null && !label.IsDisposed)
            {
                label.Parent?.Controls.Remove(label);
                label.Dispose();
            }
        }

        // A prepared shell must not retain the language used during idle
        // construction. Refresh display strings without reloading data or
        // changing the user's selected backend/draft values.
        private void RefreshPreparedPageTexts()
        {
            bool oldLoading = _loadingUi;
            _loadingUi = true;
            try
            {
                if (cmbLiveCaptureBackend != null && !cmbLiveCaptureBackend.IsDisposed)
                {
                    var items = new[]
                    {
                        new KeyValuePair<LiveCaptureBackendMode, string>(LiveCaptureBackendMode.Auto,
                            SR.T("Menu.CaptureBackend.Auto", "Auto (recommended)")),
                        new KeyValuePair<LiveCaptureBackendMode, string>(LiveCaptureBackendMode.WindowsGraphicsCapture,
                            SR.T("Menu.CaptureBackend.Gpu", "GPU (Windows Graphics Capture)")),
                        new KeyValuePair<LiveCaptureBackendMode, string>(LiveCaptureBackendMode.Gdi,
                            SR.T("Menu.CaptureBackend.Gdi", "GDI compatibility mode"))
                    };
                    if (!cmbLiveCaptureBackend.Items.Cast<object>()
                            .OfType<KeyValuePair<LiveCaptureBackendMode, string>>().SequenceEqual(items))
                    {
                        int selected = cmbLiveCaptureBackend.SelectedIndex;
                        cmbLiveCaptureBackend.BeginUpdate();
                        try
                        {
                            cmbLiveCaptureBackend.Items.Clear();
                            cmbLiveCaptureBackend.Items.AddRange(items.Cast<object>().ToArray());
                            cmbLiveCaptureBackend.SelectedIndex = selected >= 0 && selected < items.Length ? selected : 0;
                        }
                        finally { cmbLiveCaptureBackend.EndUpdate(); }
                    }
                }
                foreach (var grid in new[] { _gridSettings })
                {
                    if (grid == null || grid.IsDisposed) continue;
                    foreach (DataGridViewColumn column in grid.Columns)
                        if (column.Tag is string key && key.StartsWith("loc:", StringComparison.Ordinal))
                            column.HeaderText = SR.T(key.Substring(4), column.HeaderText);
                }
                RefreshCapturePostActionTexts();
                RefreshAppearancePresetTexts();
                RefreshExtensionCardTexts();
                if (_gridSettings != null)
                    foreach (DataGridViewColumn column in _gridSettings.Columns)
                        if (column.DataPropertyName == nameof(SettingRow.ValueString))
                            column.HeaderCell.ToolTipText = SR.T("Column.Advanced.Value.Editable", "This is the only editable column");
                if (_rows != null)
                {
                    foreach (var row in _rows)
                    {
                        var property = Properties.Settings.Default.Properties[row.Name];
                        if (property != null) row.Description = GetSettingDescription(row.Name, property);
                    }
                    RefreshAdvancedProjection(false);
                }
                if (_tabLoadingLabel != null && _loadingPage != null)
                    ShowTabLoading(_loadingPage, _failedTabPreparation.Contains(_loadingPage));
            }
            finally { _loadingUi = oldLoading; }
        }

        private void DisposeTabPreparation()
        {
            if (_tabPreparationTimer != null)
            {
                _tabPreparationTimer.Stop();
                _tabPreparationTimer.Tick -= PrepareTabTick;
                _tabPreparationTimer.Dispose();
                _tabPreparationTimer = null;
            }
            _shortcutPreparation?.Dispose();
            _shortcutPreparation = null;
            HideTabLoading();
            ReleaseTabLayout();
        }
    }
}

