using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Kiritori.Services.Logging;
using Kiritori.Helpers;

namespace Kiritori.Services.Extensions
{
    internal sealed class ExtDownloadDialog : Form
    {
        private readonly string _name, _version;
        private readonly Func<IProgress<ExtensionsManager.DownloadProgress>, CancellationToken, Task<string>> _install;
        private CancellationTokenSource _cts;
        private bool _working;
        private bool _cancelRequested;

        private Label _lblTitle;
        private Label _lblStatus;
        private ProgressBar _bar;
        private Button _btnCancel;

        private ExtDownloadDialog(ExtensionManifest manifest) :
            this(manifest?.DisplayName ?? manifest?.Id ?? throw new ArgumentNullException(nameof(manifest)),
                manifest.DisplayVersion, (progress, ct) => ExtensionsManager.InstallAsync(manifest, progress, ct))
        { }

        private ExtDownloadDialog(string name, string version,
            Func<IProgress<ExtensionsManager.DownloadProgress>, CancellationToken, Task<string>> install)
        {
            _name = name;
            _version = version;
            _install = install ?? throw new ArgumentNullException(nameof(install));
            InitializeComponent();
            UiFont.Bind(this, 9f);
        }

        public static bool Run(IWin32Window owner, ExtensionManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));

            return RunPinned(owner, manifest.DisplayName ?? manifest.Id ?? "(unknown)", manifest.DisplayVersion,
                manifest.Download?.Size ?? 0L, manifest.Download?.Url ?? "-", manifest.Download?.Sha256,
                (progress, ct) => ExtensionsManager.InstallAsync(manifest, progress, ct));
        }

        internal static bool RunPinned(IWin32Window owner, string name, string version, long size,
            string url, string sha, Func<IProgress<ExtensionsManager.DownloadProgress>, CancellationToken, Task<string>> install)
        {
            string sizeText = FormatBytes(size);
            string shaShort = !string.IsNullOrEmpty(sha) && sha.Length >= 8 ? sha.Substring(0, 8) : "-";
            string title = SR.T("Extensions.InstallDialog.ConfirmTitle", "Install Extension");
            string body = SR.F("Extensions.InstallDialog.ConfirmDetails",
                "Install \"{0}\" ({1})?\r\nDownload size: {2}\r\nSource: {3}\r\nSHA-256: {4}",
                name, version, sizeText, url, shaShort);
            if (MessageBox.Show(owner, body, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                return false;
            using (var dlg = new ExtDownloadDialog(name, version, install))
            {
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.Shown += async (s, e) => await dlg.DoWorkAsync();
                return dlg.ShowDialog(owner) == DialogResult.OK;
            }
        }

        private void InitializeComponent()
        {
            this.Text = SR.T("Extensions.InstallDialog.Title", "Install Extension");
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MinimizeBox = false;
            this.MaximizeBox = false;
            this.ControlBox = false;
            this.ShowInTaskbar = false;
            this.ClientSize = new System.Drawing.Size(460, 140);

            _lblTitle = new Label
            {
                AutoSize = false,
                Text = $"{_name}  ({_version})",
                Dock = DockStyle.Top,
                Height = 26
            };

            _lblStatus = new Label
            {
                AutoSize = false,
                Text = SR.T("Extensions.InstallDialog.Preparing", "Preparing..."),
                Dock = DockStyle.Top,
                Height = 24
            };

            _bar = new ProgressBar
            {
                Style = ProgressBarStyle.Marquee,
                MarqueeAnimationSpeed = 30,
                Dock = DockStyle.Top,
                Height = 28,
                Minimum = 0,
                Maximum = 100,
                Value = 0
            };

            _btnCancel = new Button
            {
                Text = SR.T("Extensions.InstallDialog.Cancel", "Cancel"),
                Dock = DockStyle.Bottom,
                Height = 32
            };
            _btnCancel.Click += (s, e) => RequestCancel();

            var pad = new Padding(16, 12, 16, 12);
            var panel = new Panel { Dock = DockStyle.Fill, Padding = pad };
            panel.Controls.Add(_btnCancel);
            panel.Controls.Add(_bar);
            panel.Controls.Add(_lblStatus);
            panel.Controls.Add(_lblTitle);

            this.Controls.Add(panel);
        }

        private async Task DoWorkAsync()
        {
            if (_working || IsDisposed || Disposing) return;
            _working = true;
            var cts = new CancellationTokenSource();
            _cts = cts;
            var result = DialogResult.Abort;
            Exception failure = null;
            try
            {
                _lblStatus.Text = SR.T("Extensions.InstallDialog.StartingDownload", "Starting download...");
                var sw = Stopwatch.StartNew();
                // Progress captures the UI synchronization context; the manager
                // already runs its complete transaction off the UI thread.
                var progress = new Progress<ExtensionsManager.DownloadProgress>(UpdateProgress);
                var targetDir = await _install(progress, cts.Token);
                Log.Info($"Install finished: {_name} -> {targetDir} ({sw.ElapsedMilliseconds}ms)", "Extensions");
                result = DialogResult.OK; // A committed activation stays successful even if cancel arrived late.
            }
            catch (OperationCanceledException)
            {
                Log.Warn($"Install canceled: {_name}", "Extensions");
                result = DialogResult.Cancel;
            }
            catch (Exception ex)
            {
                Log.Error($"Install failed: {_name} ({ex.Message})", "Extensions");
                failure = ex;
            }
            finally
            {
                // Dispose only after the transaction and its callbacks have ended.
                _working = false;
                _cts = null;
                cts.Dispose();
            }

            if (IsDisposed || Disposing) return;
            _btnCancel.Enabled = false;
            if (failure != null)
                MessageBox.Show(this, SR.T("Extensions.InstallDialog.InstallFailed", "Installation failed") + "\n" + failure.Message,
                    SR.T("Extensions.InstallDialog.Title", "Install Extension"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            DialogResult = result;
            Close();
        }

        private void UpdateProgress(ExtensionsManager.DownloadProgress progress)
        {
            if (!_working || _cancelRequested || IsDisposed || Disposing) return;
            bool downloading = progress.Phase == "download";
            if (downloading)
            {
                _lblStatus.Text = progress.TotalBytes > 0
                    ? SR.F("Extensions.InstallDialog.DownloadAmount", "Downloading… {0} / {1}", FormatBytes(progress.BytesReceived), FormatBytes(progress.TotalBytes))
                    : SR.T("Extensions.InstallDialog.Downloading", "Downloading...");
                if (progress.Percent >= 0)
                {
                    _bar.Style = ProgressBarStyle.Continuous;
                    _bar.Value = Math.Min(100, Math.Max(0, progress.Percent));
                }
                else _bar.Style = ProgressBarStyle.Marquee;
                return;
            }

            // Verifying, extracting and activating do not report meaningful byte progress.
            _bar.Style = ProgressBarStyle.Marquee;
            switch (progress.Phase)
            {
                case "verify": _lblStatus.Text = SR.T("Extensions.InstallDialog.Verifying", "Verifying..."); break;
                case "extract": _lblStatus.Text = SR.T("Extensions.InstallDialog.Extracting", "Extracting..."); break;
                case "activate": _lblStatus.Text = SR.T("Extensions.InstallDialog.Activating", "Activating..."); break;
                default: if (progress.Stage != null) _lblStatus.Text = progress.Stage; break;
            }
        }

        private void RequestCancel()
        {
            if (!_working || _cancelRequested) return;
            _cancelRequested = true;
            if (!IsDisposed && !Disposing)
            {
                var cancelling = SR.T("Extensions.InstallDialog.Cancelling", "Cancelling...");
                _btnCancel.Text = cancelling;
                _btnCancel.Enabled = false;
                _lblStatus.Text = cancelling;
                _bar.Style = ProgressBarStyle.Marquee;
            }
            CancelToken();
        }

        private void CancelToken()
        {
            try { _cts?.Cancel(); }
            catch (AggregateException ex) { Log.Warn("Cancellation callback failed: " + ex.Message, "Extensions"); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Alt+F4 and owner shutdown must not dispose the token or dismiss
            // a modal download before cancellation/activation has settled.
            if (_working)
            {
                RequestCancel();
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            // An exceptional owner disposal may bypass OnFormClosing. Let
            // the async worker own the CTS until its awaited operation ends.
            if (disposing && _working && !_cancelRequested)
            {
                _cancelRequested = true;
                CancelToken();
            }
            base.Dispose(disposing);
        }

        internal static string FormatBytes(long bytes)
        {
            const long K = 1024, M = K * 1024, G = M * 1024;
            if (bytes >= G) return (bytes / (double)G).ToString("0.0") + " GiB";
            if (bytes >= M) return (bytes / (double)M).ToString("0.0") + " MiB";
            if (bytes >= K) return (bytes / (double)K).ToString("0.0") + " KiB";
            if (bytes >= 0) return bytes + " B";
            return SR.T("Extensions.InstallDialog.SizeUnknown", "Unknown");
        }
    }

}
