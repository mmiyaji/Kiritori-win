using Kiritori.Helpers;
using Kiritori.Services.Logging;
using Kiritori.Services.Updates;
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Deployment.Application;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Services.Store;

namespace Kiritori
{
    public partial class PrefForm
    {
        private bool _installingManagedUpdate;
        private Dictionary<Control, bool> _managedUpdateControls;
        private static PortableUpdateChannelSession _portableUpdateChannel;
        private bool _includePrereleases;
        private bool _restoringUpdateChannel;

        private void BuildUpdatesTab()
        {
            var stack = AddPageStack(tabUpdates);

            var installed = NewGroup("Installed version");
            installed.Tag = "loc:Update.Installed";
            var versionRows = NewUpdateRows();
            labelVersion = new Label
            {
                Name = "labelVersion",
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            UiFont.Bind(labelVersion, 13f, FontStyle.Bold);
            labelBuildDate = new Label
            {
                Name = "labelBuildDate",
                AutoSize = true,
                ForeColor = SettingsPalette.Muted,
                Margin = new Padding(0)
            };
            versionRows.Controls.Add(labelVersion, 0, 0);
            versionRows.Controls.Add(labelBuildDate, 0, 1);
            installed.Controls.Add(versionRows);
            stack.Controls.Add(installed, 0, 0);

            var actions = NewGroup("Application updates");
            actions.Tag = "loc:Update.Application";
            var actionRows = NewUpdateRows();
            btnCheckForUpdates = new SettingsActionButton
            {
                Name = "btnCheckForUpdates",
                Text = "Check for updates",
                Tag = "loc:Update.Check",
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, 3, 0, 3)
            };
            btnCheckForUpdates.Click += CheckForUpdates_Click;
            chkIncludePrereleases = new SettingsToggle
            {
                Name = "chkIncludePrereleases",
                Text = "Include Beta releases",
                Tag = "loc:Update.IncludePrereleases",
                AutoSize = true,
                Visible = false,
                Margin = new Padding(0, 0, 0, 6)
            };
            labelUpdateStatus = new Label
            {
                Name = "labelUpdateStatus",
                AutoSize = true,
                Visible = false,
                UseMnemonic = false,
                Margin = new Padding(0)
            };
            var checkRow = NewSettingsRows(2);
            checkRow.ColumnStyles[0].SizeType = SizeType.Percent;
            checkRow.ColumnStyles[0].Width = 100;
            checkRow.ColumnStyles[1].SizeType = SizeType.AutoSize;
            checkRow.Padding = new Padding(0);
            var checkDescription = new Label
            {
                AutoSize = true, Text = "Check for the latest version.",
                Tag = "loc:Nav.UpdateCheckDescription", Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 8, 3)
            };
            checkRow.Controls.Add(checkDescription, 0, 0);
            checkRow.Controls.Add(btnCheckForUpdates, 1, 0);
            actionRows.Controls.Add(checkRow, 0, 0);
            actionRows.Controls.Add(labelUpdateStatus, 0, 1);
            actionRows.Controls.Add(chkIncludePrereleases, 0, 2);
            actions.Controls.Add(actionRows);
            stack.Controls.Add(actions, 0, 1);
            // Wrap long update errors and translated messages without widening
            // the tab or shifting the controls on the app-info page.
            actionRows.SizeChanged += (_, __) =>
            {
                var size = new Size(Math.Max(120, actionRows.ClientSize.Width - actionRows.Padding.Horizontal), 0);
                if (labelUpdateStatus.MaximumSize != size)
                    labelUpdateStatus.MaximumSize = size;
                if (chkIncludePrereleases.MaximumSize != size)
                    chkIncludePrereleases.MaximumSize = size;
                var descWidth = new Size(Math.Max(100, size.Width - btnCheckForUpdates.PreferredSize.Width - 12), 0);
                if (checkDescription.MaximumSize != descWidth)
                    checkDescription.MaximumSize = descWidth;
            };
        }

        private static TableLayoutPanel NewUpdateRows()
        {
            var rows = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Padding = new Padding(0),
                Margin = new Padding(0)
            };
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            return rows;
        }

        private void InitializePortableUpdateChannel()
        {
            // Do not access portable preferences for Store/ClickOnce or
            // ambiguous package-identity results.
            try
            {
                if (!PortableInstaller.IsSupported()) return;
                chkIncludePrereleases.Visible = true;
                if (_portableUpdateChannel == null)
                    _portableUpdateChannel = new PortableUpdateChannelSession(PortableUpdatePreferences.ForCurrentUser());
                _includePrereleases = _portableUpdateChannel.LoadIncludePrereleases();
                if (_portableUpdateChannel.IsBlocked) SetUpdateStatus("Update.ChannelFailed");
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read portable update channel: " + ex.Message, "Updates");
                SetUpdateStatus("Update.ChannelFailed");
            }
            chkIncludePrereleases.Checked = _includePrereleases;
            chkIncludePrereleases.Enabled = _portableUpdateChannel != null;
            chkIncludePrereleases.CheckedChanged += IncludePrereleases_CheckedChanged;
        }

        private void IncludePrereleases_CheckedChanged(object sender, EventArgs e)
        {
            if (_restoringUpdateChannel || _portableUpdateChannel == null) return;
            try
            {
                // Persist only this preference immediately, independently of
                // the ordinary Save/Cancel settings controls.
                _portableUpdateChannel.SaveIncludePrereleases(chkIncludePrereleases.Checked);
                _includePrereleases = chkIncludePrereleases.Checked;
                labelUpdateStatus.Visible = false;
                labelUpdateStatus.Tag = null;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save portable update channel: " + ex.Message, "Updates");
                // Never keep offering Beta after a failed opt-out, or
                // enable it when persistence failed.
                _includePrereleases = false;
                _restoringUpdateChannel = true;
                try { chkIncludePrereleases.Checked = false; }
                finally { _restoringUpdateChannel = false; }
                SetUpdateStatus("Update.ChannelFailed");
            }
        }

        private async void CheckForUpdates_Click(object sender, EventArgs e)
        {
            if (!btnCheckForUpdates.Enabled) return;
            btnCheckForUpdates.Enabled = false;
            chkIncludePrereleases.Enabled = false;
            bool store = PackagedHelper.IsPackaged();
            try
            {
                SetUpdateStatus("Update.Checking");
                if (store)
                    await UpdateFromStoreAsync();
                else if (ApplicationDeployment.IsNetworkDeployed)
                    await UpdateClickOnceAsync();
                else if (PortableInstaller.IsSupported())
                    await UpdatePortableAsync(_includePrereleases && _portableUpdateChannel?.IsBlocked != true);
                else
                    SetUpdateStatus("Update.UnsupportedEnvironment");
            }
            catch (Exception ex)
            {
                Log.Warn("Application update failed: " + ex, "Updates");
                if (!IsDisposed)
                {
                    SetUpdateStatus(store ? "Update.StoreFailed" : "Update.Failed");
                    labelUpdateStatus.Text += Environment.NewLine + ex.Message + $" (0x{ex.HResult:X8})";
                    labelUpdateStatus.Tag = null;
                }
            }
            finally
            {
                EndManagedUpdate();
                if (!IsDisposed)
                {
                    btnCheckForUpdates.Enabled = true;
                    chkIncludePrereleases.Enabled = _portableUpdateChannel != null;
                }
            }
        }

        private void SetUpdateStatus(string key)
        {
            if (IsDisposed) return;
            labelUpdateStatus.Tag = "loc:" + key;
            labelUpdateStatus.Text = SR.T(key);
            labelUpdateStatus.Visible = true;
        }

        private bool ConfirmUpdate(string available)
        {
            if (IsDisposed) return false;
            var answer = MessageBox.Show(this, available + Environment.NewLine + SR.T("Update.ConfirmRestart"),
                SR.T("Update.Check"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Yes) return true;
            SetUpdateStatus("Update.Canceled");
            return false;
        }

        // Store and ClickOnce own the restart; they cannot rely on our
        // portable updater's orderly Application.Exit and recorder drain.
        // A capture window may hold unexported pixels/annotation changes even
        // outside editor mode, so conservatively ask the user to save/close it.
        private bool TryBeginManagedUpdate()
        {
            if (!ManagedUpdateGate.Shared.TryBegin(() =>
            {
                var main = ResolveMain();
                return _isDirty || _languageChanging || _historyOcrBusy || _extensionsBusy ||
                    (_paddleOcr?.Busy ?? false) || (_glmOcr?.Busy ?? false) ||
                    (main?.HasManagedUpdateCaptureWork ?? false) ||
                    Application.OpenForms.OfType<SnapWindow>().Any(window => !window.IsDisposed) ||
                    Application.OpenForms.OfType<Views.LiveCapture.LivePreviewWindow>().Any(window => !window.IsDisposed) ||
                    Views.LiveCapture.LivePreviewWindow.HasManagedUpdateRecordingWork();
            }))
            {
                SetUpdateStatus("Update.FinishWorkFirst");
                return false;
            }

            _installingManagedUpdate = true;
            // Do not allow new unsaved settings or module work during the
            // download. Keep the owner HWND enabled for the Store consent UI.
            _managedUpdateControls = Controls.Cast<Control>().ToDictionary(c => c, c => c.Enabled);
            foreach (var child in _managedUpdateControls.Keys) child.Enabled = false;
            return true;
        }

        private void EndManagedUpdate()
        {
            if (!_installingManagedUpdate) return;
            _installingManagedUpdate = false;
            ManagedUpdateGate.Shared.End();
            if (_managedUpdateControls != null)
            {
                foreach (var entry in _managedUpdateControls)
                    if (!entry.Key.IsDisposed) entry.Key.Enabled = entry.Value;
                _managedUpdateControls = null;
            }
        }

        private async Task UpdateFromStoreAsync()
        {
            var update = await StoreAppUpdate.CheckAsync(Handle);
            if (IsDisposed) return;
            if (update == null)
            {
                SetUpdateStatus("Update.Current");
                return;
            }
            if (!ConfirmUpdate(SR.T("Update.StoreAvailable")) || !TryBeginManagedUpdate()) return;
            SetUpdateStatus("Update.Installing");
            var state = await update.InstallAsync();
            switch (state)
            {
                case StorePackageUpdateState.Completed: SetUpdateStatus("Update.Completed"); break;
                case StorePackageUpdateState.Canceled: SetUpdateStatus("Update.Canceled"); break;
                case StorePackageUpdateState.ErrorLowBattery: SetUpdateStatus("Update.LowBattery"); break;
                case StorePackageUpdateState.ErrorWiFiRequired:
                case StorePackageUpdateState.ErrorWiFiRecommended: SetUpdateStatus("Update.Wifi"); break;
                default: throw new InvalidOperationException(state.ToString());
            }
        }

        private async Task UpdatePortableAsync(bool includePrereleases)
        {
            var current = PortableReleaseVersion.FromAssembly(typeof(Program).Assembly);
            var release = await PortableRelease.CheckAsync(current, includePrereleases);
            if (IsDisposed) return;
            if (release == null)
            {
                SetUpdateStatus(includePrereleases ? "Update.Current" : "Update.NoNewerStable");
                return;
            }
            // Channel changes are disabled during the check; Beta always
            // requires its own clear warning and the existing default-No consent.
            var available = release.IsPrerelease
                ? string.Format(SR.T("Update.BetaVersionAvailable"), release.ReleaseVersion.Value) + Environment.NewLine + SR.T("Update.BetaWarning")
                : string.Format(SR.T("Update.VersionAvailable"), release.ReleaseVersion.Value);
            if (!ConfirmUpdate(available)) return;
            SetUpdateStatus("Update.Downloading");
            string staged = PortableInstaller.CreateStagingPath();
            await release.DownloadAsync(staged);
            if (IsDisposed)
            {
                File.Delete(staged);
                return;
            }
            try
            {
                PortableInstaller.Prepare(staged, release.ReleaseVersion, release.Sha256);
            }
            catch
            {
                File.Delete(staged);
                throw;
            }
            var exit = new CancelEventArgs();
            try { Application.Exit(exit); }
            catch
            {
                PortableInstaller.Cancel();
                throw;
            }
            if (!exit.Cancel) return; // Program completes the update after releasing the single-instance mutex.
            PortableInstaller.Cancel();
            SetUpdateStatus("Update.Canceled");
        }

        private async Task UpdateClickOnceAsync()
        {
            var deployment = ApplicationDeployment.CurrentDeployment;
            var info = await Task.Run(() => deployment.CheckForDetailedUpdate());
            if (IsDisposed) return;
            if (!info.UpdateAvailable)
            {
                SetUpdateStatus("Update.Current");
                return;
            }
            if (!ConfirmUpdate(string.Format(SR.T("Update.VersionAvailable"), info.AvailableVersion)) || !TryBeginManagedUpdate()) return;
            SetUpdateStatus("Update.Installing");
            if (await Task.Run(() => deployment.Update()))
                Application.Restart();
            else
                SetUpdateStatus("Update.Current");
        }
    }
}
