using System;
using System.Drawing;
using System.Threading;
using Kiritori.Services.Extensions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Kiritori.Helpers;
using Kiritori.Services.Ocr;

namespace Kiritori
{
    public partial class PrefForm
    {
        private sealed class OptionalOcrCard
        {
            internal GroupBox Card;
            internal Label Status, Description;
            internal Button Install, ImportZip, Remove;
            internal bool Busy;
            internal string Prefix, Title, Explanation;
            internal Func<bool> IsPresent;
            internal Func<string> Version, PreviousVersion;
            internal Func<string, Task> Import;
            internal Func<long> ArchiveSize;
            internal Func<string> ArchiveSha;
            internal Func<Uri> ReleaseUri;
            internal Func<IProgress<ExtensionsManager.DownloadProgress>, CancellationToken, Task<string>> Download;
            internal Func<Task> Uninstall;
        }
        private OptionalOcrCard _paddleOcr, _glmOcr;
        // Keep the existing card handles for the established UI regression probe.
        private GroupBox _enhancedOcrCard;
        private Label _enhancedOcrStatus;
        private Button _enhancedOcrInstall;

        private GroupBox BuildEnhancedOcrCard()
        {
            _paddleOcr = BuildOptionalOcrCard("ocr-enhanced", "OcrEnhanced", "PaddleOCR (preview)",
                "Optional offline OCR for mixed Japanese and English text. Windows OCR remains the default. Select PaddleOCR from the history item menu.",
                () => EnhancedOcrModule.IsPresent, () => EnhancedOcrModule.Version, () => EnhancedOcrModule.PreviousVersion,
                EnhancedOcrModule.InstallAsync, EnhancedOcrModule.UninstallAsync,
                () => EnhancedOcrModule.ArchiveSize, () => EnhancedOcrModule.ArchiveSha,
                () => EnhancedOcrModule.ReleaseUri, EnhancedOcrModule.DownloadAsync);
            _enhancedOcrCard = _paddleOcr.Card;
            _enhancedOcrStatus = _paddleOcr.Status;
            _enhancedOcrInstall = _paddleOcr.Install;
            return _paddleOcr.Card;
        }

        private GroupBox BuildGlmOcrCard()
        {
            _glmOcr = BuildOptionalOcrCard("ocr-glm", "OcrGlm", "GLM-OCR (preview)",
                "Optional offline high-accuracy text recognition. Windows OCR remains the default. Select GLM-OCR from the history item menu. About 1.5 GB download and installation; x64 Windows, Vulkan GPU recommended. CPU mode is much slower. Generated text may include wrong characters, extra formatting or line breaks; review before use. Text only, up to 4 megapixels.",
                () => GlmOcrModule.IsPresent, () => GlmOcrModule.Version, () => GlmOcrModule.PreviousVersion,
                GlmOcrModule.InstallAsync, GlmOcrModule.UninstallAsync,
                () => GlmOcrModule.ArchiveSize, () => GlmOcrModule.ArchiveSha,
                () => GlmOcrModule.ReleaseUri, GlmOcrModule.DownloadAsync);
            return _glmOcr.Card;
        }

        private OptionalOcrCard BuildOptionalOcrCard(string id, string prefix, string title, string explanation,
            Func<bool> present, Func<string> version, Func<string> previousVersion, Func<string, Task> import, Func<Task> uninstall,
            Func<long> archiveSize, Func<string> archiveSha, Func<Uri> releaseUri,
            Func<IProgress<ExtensionsManager.DownloadProgress>, CancellationToken, Task<string>> download)
        {
            var view = new OptionalOcrCard
            {
                Prefix = prefix, Title = title, Explanation = explanation, IsPresent = present, Version = version, PreviousVersion = previousVersion,
                Import = import, Uninstall = uninstall, ArchiveSize = archiveSize, ArchiveSha = archiveSha, ReleaseUri = releaseUri, Download = download, Card = NewGroup(SR.T(prefix + ".Title", title))
            };
            view.Card.Name = "ModuleCard_" + id;
            var body = NewSettingsRows(1);
            view.Status = NewModuleLabel(SettingsPalette.Text);
            view.Description = NewModuleLabel(SettingsPalette.Text);
            body.Controls.Add(view.Status, 0, 0);
            body.Controls.Add(view.Description, 0, 1);
            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top,
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Margin = new Padding(0, 6, 0, 0) };
            view.Install = NewModuleButton(id == "ocr-enhanced" ? "ocrDownload" : "glmDownload");
            view.ImportZip = NewModuleButton(id == "ocr-enhanced" ? "ocrImport" : "glmImport");
            view.Remove = NewModuleButton(id == "ocr-enhanced" ? "ocrRemove" : "glmRemove");
            view.Install.Click += async (_, __) =>
            {
                if (view.Busy) return;
                await RunOptionalOcrActionAsync(view, () =>
                {
                    ExtDownloadDialog.RunPinned(this, view.Card.Text, view.Version(), view.ArchiveSize(),
                        view.ReleaseUri().AbsoluteUri, view.ArchiveSha(), view.Download);
                    return Task.CompletedTask;
                });
            };
            view.ImportZip.Click += async (_, __) =>
            {
                if (view.Busy) return;
                using (var dialog = new OpenFileDialog { Filter = "ZIP (*.zip)|*.zip", CheckFileExists = true, Multiselect = false })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        await RunOptionalOcrActionAsync(view, () => view.Import(dialog.FileName));
            };
            view.Remove.Click += async (_, __) =>
            {
                if (view.Busy || MessageBox.Show(this, SR.T(prefix + ".RemoveConfirm",
                    "Remove this optional OCR module? Windows OCR will remain available."),
                    view.Card.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                await RunOptionalOcrActionAsync(view, view.Uninstall);
            };
            actions.Controls.AddRange(new Control[] { view.Install, view.ImportZip, view.Remove });
            body.Controls.Add(actions, 0, 2);
            view.Card.Controls.Add(body);
            view.Card.SizeChanged += (_, __) =>
            {
                if (!view.Description.IsDisposed)
                    view.Description.MaximumSize = new Size(Math.Max(70, view.Card.ClientSize.Width - 30), 0);
            };
            RefreshOptionalOcrCard(view);
            StyleSettingsCard(view.Card);
            return view;
        }

        private void RefreshEnhancedOcrCard()
        {
            RefreshOptionalOcrCard(_paddleOcr);
            RefreshOptionalOcrCard(_glmOcr);
        }

        private void RefreshOptionalOcrCard(OptionalOcrCard view)
        {
            if (view == null || view.Card.IsDisposed || view.Card.Disposing) return;
            bool installed = view.IsPresent();
            string previous = view.PreviousVersion();
            view.Card.Text = SR.T(view.Prefix + ".Title", view.Title);
            view.Description.Text = SR.T(view.Prefix + ".Description", view.Explanation) + "\r\n" +
                SR.F("OcrEnhanced.DownloadSize", "Download size: {0}", ExtDownloadDialog.FormatBytes(view.ArchiveSize()));
            view.Status.Text = view.Busy ? SR.T("OcrEnhanced.Busy", "Checking package…") :
                installed ? SR.F("OcrEnhanced.Installed", "Installed · {0}", view.Version()) :
                previous != null ? SR.F("OcrEnhanced.UpdateAvailable", "Previous package {0} · Available {1}", previous, view.Version()) :
                SR.F("OcrEnhanced.NotInstalled", "Not installed · {0}", view.Version());
            view.Install.Text = installed ? SR.T("OcrEnhanced.Reinstall", "Reinstall") : previous != null ? SR.T("Modules.Action.Update", "Update") : SR.T("OcrEnhanced.Install", "Install");
            view.ImportZip.Text = SR.T("OcrEnhanced.Import", "Install from ZIP…");
            view.Remove.Text = SR.T("OcrEnhanced.Remove", "Uninstall");
            view.Install.Enabled = !view.Busy;
            view.ImportZip.Enabled = !view.Busy;
            view.Remove.Enabled = !view.Busy && (installed || previous != null);
        }

        private async Task RunOptionalOcrActionAsync(OptionalOcrCard view, Func<Task> operation)
        {
            if (view.Busy) return;
            view.Busy = true;
            RefreshOptionalOcrCard(view);
            try { await operation(); }
            catch (Exception)
            {
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, SR.T("OcrEnhanced.Failed", "Could not complete the optional OCR module operation. Use a package built for this version."),
                        view.Card.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                view.Busy = false;
                if (!IsDisposed && !Disposing) RefreshOptionalOcrCard(view);
            }
        }

        private bool ShowGlmOcrResult(string text)
        {
            using (var dialog = new Form
            {
                Text = SR.T("OcrGlm.Result", "GLM-OCR result (preview)"),
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false, Icon = Icon,
                Size = new Size(620, 450), MinimumSize = new Size(420, 300), Font = Font,
                AutoScaleMode = AutoScaleMode.Dpi, BackColor = SettingsPalette.Canvas, ForeColor = SettingsPalette.Text
            })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14), BackColor = SettingsPalette.Canvas };
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var warning = new Label { AutoSize = true, Dock = DockStyle.Top, ForeColor = SettingsPalette.Text,
                    Text = SR.T("OcrGlm.ResultWarning", "Review the generated text. It may contain incorrect characters, extra formatting or line breaks. Your previous OCR text is kept unless you choose Use result."), Margin = new Padding(0, 0, 0, 10) };
                layout.Controls.Add(warning, 0, 0);
                layout.SizeChanged += (_, __) => warning.MaximumSize = new Size(Math.Max(100, layout.ClientSize.Width - 30), 0);
                var result = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false, WordWrap = false, BorderStyle = BorderStyle.FixedSingle,
                    BackColor = SettingsPalette.Card, ForeColor = SettingsPalette.Text, Font = Font,
                    AccessibleName = dialog.Text, Name = "GlmOcrResultText" };
                UiFont.BindReadingText(result, text);
                result.Text = text;
                result.SelectionStart = 0;
                layout.Controls.Add(result, 0, 1);
                var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, FlowDirection = FlowDirection.RightToLeft, WrapContents = true };
                var close = NewModuleButton("glmClose"); close.Text = SR.T("OcrGlm.Close", "Close"); close.DialogResult = DialogResult.Cancel;
                var apply = NewModuleButton("glmUse"); apply.Text = SR.T("OcrGlm.Use", "Use result"); apply.DialogResult = DialogResult.OK;
                var copy = NewModuleButton("glmCopy"); copy.Text = SR.T("OcrGlm.Copy", "Copy text");
                copy.Click += (_, __) =>
                {
                    try { Clipboard.SetText(text); }
                    catch (Exception) { MessageBox.Show(dialog, SR.T("OcrGlm.CopyFailed", "Could not copy the result."), dialog.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                };
                actions.Controls.AddRange(new Control[] { close, apply, copy });
                layout.Controls.Add(actions, 0, 2);
                dialog.Controls.Add(layout);
                dialog.CancelButton = close;
                dialog.ActiveControl = result;
                dialog.Shown += (_, __) => ThemeColors.ApplyTitleBar(dialog);
                return dialog.ShowDialog(this) == DialogResult.OK;
            }
        }
    }
}
