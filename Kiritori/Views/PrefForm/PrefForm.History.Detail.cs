using Kiritori.Helpers;
using Kiritori.Services.History;
using Kiritori.Services.Ocr;
using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class PrefForm
    {
        private SplitContainer _historySplit;
        private Panel _historyMaster;
        private PictureBox _historyPreview;
        private Label _historyPreviewMessage, _historySelectionMeta, _historyCount;
        private LinkLabel _historyRetryPreview;
        private RichTextBox _historyOcrText;
        private Label _historyOcrMessage;
        private Button _historyOpen, _historyCopy, _historyFolder, _historyDelete, _historyRunOcr, _historyCopyOcr;
        private SettingsActionButton _historyGridToggle, _historyListToggle;
        private System.Windows.Forms.Timer _historyPreviewTimer, _historySearchTimer;
        private CancellationTokenSource _historyPreviewCancellation;
        private Task<HistoryPreviewResult> _historyPreviewTask;
        private int _historyPreviewTaskVersion;
        private string _historyPreviewTaskKey;
        private int _historyPreviewVersion;
        private int _historyPreviewLoadingStartedAt;
        private bool _historyPreviewBusy, _historyPreviewClosed, _historyGridMode, _historyRebuilding;
        private bool _historySplitUserAdjusted, _historySizingSplit, _historyOcrBusy;
        private string _historyPreviewKey, _historyPendingKey, _historyPendingPath;
        private HistoryPreviewStatus _historyPreviewStatus;
        private bool _historyPreviewFileAvailable;
        private const int HistoryOcrDisplayLimit = 32000;
        private int HistoryPx(int logical) => Math.Max(1, (int)Math.Round(logical * DeviceDpi / 96f));

        private SettingsActionButton NewHistoryButton(string text, string resource, EventHandler onClick,
            SettingsActionIcon icon = SettingsActionIcon.None, bool stackIcon = false)
        {
            var button = new SettingsActionButton
            {
                Text = SR.T(resource, text), Tag = "loc:" + resource, AutoSize = true,
                MinimumSize = new Size(0, 32), Margin = new Padding(0, 3, 6, 3),
                AutoSizeMode = icon == SettingsActionIcon.None ? AutoSizeMode.GrowOnly : AutoSizeMode.GrowAndShrink,
                ActionIcon = icon, StackIcon = stackIcon, Anchor = AnchorStyles.Left
            };
            button.FlatAppearance.BorderColor = SettingsPalette.Border;
            button.Click += onClick;
            return button;
        }

        // Treat related actions as an indivisible group when the outer row
        // wraps: the primary actions lay out 4 or 2+2, never 3+1.
        private static FlowLayoutPanel HistoryActionPair(Control first, Control second)
        {
            var pair = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty,
                Anchor = AnchorStyles.Left
            };
            pair.Controls.AddRange(new[] { first, second });
            return pair;
        }

        private Control BuildHistoryMasterDetail()
        {
            _historyMaster = new Panel
            {
                Dock = DockStyle.Fill, Padding = new Padding(27, 0, 27, 12), BackColor = SettingsPalette.Card
            };
            _historySplit = new SplitContainer
            {
                Dock = DockStyle.Fill, Orientation = Orientation.Vertical,
                Width = 600, SplitterWidth = HistoryPx(13), SplitterDistance = 230,
                BackColor = SettingsPalette.Card, FixedPanel = FixedPanel.Panel1, Margin = new Padding(0)
            };
            _historySplit.Panel1.BackColor = SettingsPalette.Card;
            _historySplit.Panel2.BackColor = SettingsPalette.Card;
            // Keep the native splitter draggable while showing only a quiet divider.
            _historySplit.Paint += (_, e) =>
            {
                if (_historySplit.Panel2Collapsed) return;
                var divider = _historySplit.SplitterRectangle;
                if (divider.Width <= 0 || divider.Height <= 0) return;
                int x = divider.Left + divider.Width / 2;
                using (var pen = new Pen(SettingsPalette.Border))
                    e.Graphics.DrawLine(pen, x, divider.Top, x, divider.Bottom - 1);
            };
            _historySplit.Panel1.Controls.Add(_lvHistory);
            var detail = BuildHistoryDetailPane();
            detail.Dock = DockStyle.Top;
            _historySplit.Panel2.AutoScroll = true;
            _historySplit.Panel2.Controls.Add(detail);
            EventHandler fitDetail = (_, __) => {
                int minimum = HistoryPx(_historySplit.Panel2.ClientSize.Width < HistoryPx(410) ? 440 : 360);
                int height = Math.Max(minimum, _historySplit.Panel2.ClientSize.Height);
                if (detail.Height != height) detail.Height = height;
            };
            _historySplit.Panel2.SizeChanged += fitDetail;
            fitDetail(null, EventArgs.Empty);
            _historyMaster.Controls.Add(_historySplit);
            _historySplit.SizeChanged += (_, __) => LayoutHistorySplit();
            _historySplit.SplitterMoving += (_, __) => { if (!_historySizingSplit) _historySplitUserAdjusted = true; };
            _historySplit.SplitterMoved += (_, __) => UpdateHistoryTileMetrics();
            _lvHistory.SizeChanged += (_, __) => UpdateHistoryTileMetrics();
            _lvHistory.SelectedIndexChanged += (_, __) =>
            {
                if (!_historyRebuilding) UpdateHistoryDetailSelection();
            };
            LayoutHistorySplit();
            return _historyMaster;
        }

        private TableLayoutPanel BuildHistoryDetailPane()
        {
            var pane = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(12, 0, 0, 5), BackColor = SettingsPalette.Card
            };
            pane.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
            pane.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pane.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pane.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pane.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
            pane.SuspendLayout();
            try
            {
                var imageHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(1), BackColor = SettingsPalette.Border };
                _historyPreview = new PictureBox
                {
                    Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
                    BackColor = SettingsPalette.Canvas, Margin = new Padding(0), TabStop = false,
                    AccessibleName = SR.T("History.Detail.Preview", "Image preview")
                };
                _historyPreviewMessage = new Label
                {
                    Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = SettingsPalette.Canvas, ForeColor = SettingsPalette.Muted,
                    Text = SR.T("History.Detail.Select", "Select a capture to preview it.")
                };
                _historyRetryPreview = new LinkLabel
                {
                    Text = SR.T("History.Detail.RetryPreview", "Retry preview"),
                    Tag = "loc:History.Detail.RetryPreview", Dock = DockStyle.Bottom,
                    AutoSize = false, Height = HistoryPx(24),
                    TextAlign = ContentAlignment.MiddleCenter, Visible = false, TabStop = true,
                    BackColor = SettingsPalette.Canvas
                };
                _historyRetryPreview.LinkClicked += (_, __) => RetryHistoryPreview();
                imageHost.Controls.Add(_historyPreview);
                imageHost.Controls.Add(_historyPreviewMessage);
                imageHost.Controls.Add(_historyRetryPreview);
                _historyPreviewMessage.BringToFront();
                _historyRetryPreview.BringToFront();
                pane.Controls.Add(imageHost, 0, 0);

                _historySelectionMeta = new Label
                {
                    AutoSize = true, Dock = DockStyle.Top, ForeColor = SettingsPalette.Muted,
                    UseMnemonic = false, Margin = new Padding(0, 9, 0, 4)
                };
                pane.Controls.Add(_historySelectionMeta, 0, 1);

                var actionBar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    WrapContents = true, Margin = new Padding(0), Padding = new Padding(0, 0, 0, 10)
                };
                _historyOpen = NewHistoryButton("Open", "History.Menu.Open", (_, __) => OpenSelected(), SettingsActionIcon.OpenImage);
                _historyCopy = NewHistoryButton("Copy image", "History.Detail.CopyImage", (_, __) => CopyImageSelected(), SettingsActionIcon.Copy);
                _historyFolder = NewHistoryButton("Open folder", "History.Detail.Folder", (_, __) => RevealInExplorerSelected(), SettingsActionIcon.Folder);
                _historyDelete = NewHistoryButton("Delete", "History.Menu.Delete", (_, __) => DeleteSelected(), SettingsActionIcon.Delete);
                ((SettingsActionButton)_historyOpen).PrimaryAction = true;
                actionBar.Controls.AddRange(new Control[]
                {
                    HistoryActionPair(_historyOpen, _historyCopy),
                    HistoryActionPair(_historyFolder, _historyDelete)
                });
                pane.Controls.Add(actionBar, 0, 2);

                var ocrBar = new FlowLayoutPanel
                {
                    Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    WrapContents = true, Margin = new Padding(0), Padding = new Padding(0, 7, 0, 7)
                };
                var ocrTitle = new Label
                {
                    Text = SR.T("History.Detail.Ocr", "OCR (extracted text)"), Tag = "loc:History.Detail.Ocr",
                    Anchor = AnchorStyles.Left, AutoSize = true, Margin = new Padding(0, 3, 8, 3)
                };
                UiFont.Bind(ocrTitle, 10f, FontStyle.Bold);
                var runOcr = NewHistoryButton("Run OCR", "History.Menu.RunOcr", async (_, __) => await RunOcrForSelectedAsync(false), SettingsActionIcon.ScanText);
                var copyOcr = NewHistoryButton("Copy text", "History.Detail.CopyText", (_, __) => CopyHistoryDetailOcr(), SettingsActionIcon.Copy);
                _historyRunOcr = runOcr;
                _historyCopyOcr = copyOcr;
                var ocrActions = HistoryActionPair(runOcr, copyOcr);
                ocrBar.Controls.AddRange(new Control[] { ocrTitle, ocrActions });
                // Right-align the pair when it fits. On a narrower page, keep
                // both OCR actions together and wrap them below the title.
                bool aligningOcrActions = false;
                void AlignOcrActions()
                {
                    if (aligningOcrActions || ocrBar.IsDisposed) return;
                    aligningOcrActions = true;
                    try
                    {
                        int spare = ocrBar.ClientSize.Width - ocrBar.Padding.Horizontal -
                            ocrTitle.PreferredSize.Width - ocrTitle.Margin.Horizontal - ocrActions.PreferredSize.Width;
                        var margin = new Padding(Math.Max(0, spare), 0, 0, 0);
                        if (ocrActions.Margin != margin) ocrActions.Margin = margin;
                    }
                    finally { aligningOcrActions = false; }
                }
                ocrBar.Layout += (_, __) => AlignOcrActions();
                ocrBar.SizeChanged += (_, __) => AlignOcrActions();
                // Keep the two OCR actions together with a stable horizontal
                // icon layout. The detail splitter minimum provides space
                // for the full localized labels; only the heading may wrap.
                pane.Controls.Add(ocrBar, 0, 3);

                var ocrHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0), BackColor = SettingsPalette.Border };
                _historyOcrText = new RichTextBox
                {
                    Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None,
                    BackColor = SettingsPalette.Canvas, ForeColor = SettingsPalette.Text,
                    DetectUrls = false, WordWrap = true, HideSelection = false,
                    AccessibleName = SR.T("History.Detail.Ocr", "OCR (extracted text)")
                };
                UiFont.BindReadingText(_historyOcrText, string.Empty);
                _historyOcrText.HandleCreated += (_, __) => ApplyHistoryOcrTextInsets();
                _historyOcrText.SizeChanged += (_, __) => ApplyHistoryOcrTextInsets();
                _historyOcrText.DpiChangedAfterParent += (_, __) => ApplyHistoryOcrTextInsets();
                AttachHistoryOcrContextMenu(_historyOcrText);
                _historyOcrMessage = new Label
                {
                    Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = SettingsPalette.Muted, BackColor = SettingsPalette.Canvas,
                    Text = SR.T("History.Detail.NoOcr", "No extracted text.")
                };
                ocrHost.Controls.Add(_historyOcrText);
                ocrHost.Controls.Add(_historyOcrMessage);
                _historyOcrMessage.BringToFront();
                pane.Controls.Add(ocrHost, 0, 4);
                SetHistoryDetailActions(false, false, false, false);
            }
            finally { pane.ResumeLayout(false); }
            return pane;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HistoryTextRect
        {
            internal int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendHistoryTextRect(IntPtr hwnd, int message, IntPtr wParam, ref HistoryTextRect rect);

        private void ApplyHistoryOcrTextInsets()
        {
            if (_historyOcrText == null || !_historyOcrText.IsHandleCreated || _historyOcrText.IsDisposed) return;
            var bounds = _historyOcrText.ClientRectangle;
            var rect = new HistoryTextRect
            {
                Left = HistoryPx(14), Top = HistoryPx(9),
                Right = bounds.Right - HistoryPx(12), Bottom = bounds.Bottom - HistoryPx(9)
            };
            if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return;
            // EM_SETRECT: real Rich Edit formatting margins, no overlay over
            // selection or caret; native text navigation remains unchanged.
            SendHistoryTextRect(_historyOcrText.Handle, 0x00b3, IntPtr.Zero, ref rect);
        }

        private void LayoutHistorySplit()
        {
            if (_historySplit == null || _historySplit.IsDisposed || _historySizingSplit) return;
            _historySizingSplit = true;
            try
            {
                int w = _historySplit.ClientSize.Width;
                // The detail pane must fit two localized OCR action buttons,
                // its padding and a possible vertical scrollbar. Below this
                // width keep the existing list-only layout instead of clipping.
                int leftMin = HistoryPx(196), rightMin = HistoryPx(340);
                bool collapse = _historyGridMode || w < leftMin + rightMin + _historySplit.SplitterWidth;
                _historySplit.Panel1MinSize = 0;
                _historySplit.Panel2MinSize = 0;
                // Keep the alternate gallery usable at small window widths.
                if (collapse)
                {
                    if (!_historySplit.Panel2Collapsed)
                    {
                        PauseHistoryDetail();
                        _historySplit.Panel2Collapsed = true;
                    }
                }
                else
                {
                    if (_historySplit.Panel2Collapsed) _historySplit.Panel2Collapsed = false;
                    int max = w - rightMin - _historySplit.SplitterWidth;
                    int wanted = _historySplitUserAdjusted ? _historySplit.SplitterDistance : Math.Min(HistoryPx(390), (int)Math.Round(w * .36));
                    int next = Math.Min(max, Math.Max(leftMin, wanted));
                    if (_historySplit.SplitterDistance != next) _historySplit.SplitterDistance = next;
                    _historySplit.Panel1MinSize = leftMin;
                    _historySplit.Panel2MinSize = rightMin;
                }
            }
            finally { _historySizingSplit = false; }
            UpdateHistoryTileMetrics();
            if (_btnDelete != null) _btnDelete.Visible = _historyGridMode || _historySplit.Panel2Collapsed;
            if (_historyUiInitialized && !_historySplit.Panel2Collapsed && CanPresentHistory)
                UpdateHistoryDetailSelection();
        }

        private Rectangle GetHistoryListMenuRect(Rectangle row)
        {
            int w = HistoryPx(24);
            return new Rectangle(row.Right - w - HistoryPx(4), row.Top + (row.Height - w) / 2, w, w);
        }

        private void DrawHistoryListRow(DrawListViewItemEventArgs e)
        {
            var bounds = e.Bounds;
            if (bounds.Width < 10 || bounds.Height < 10) return;
            bool selected = e.Item.Selected;
            bool hot = !selected && e.ItemIndex == _historyHotIndex;
            Color background = selected ? SettingsPalette.Selection : hot ? SettingsPalette.Hover : SettingsPalette.Card;
            Color foreground = selected && SystemInformation.HighContrast ? SystemColors.HighlightText : SettingsPalette.Text;
            Color muted = selected && SystemInformation.HighContrast ? SystemColors.HighlightText : SettingsPalette.Muted;
            using (var baseBrush = new SolidBrush(SettingsPalette.Card)) e.Graphics.FillRectangle(baseBrush, bounds);
            if (selected || hot)
            {
                var face = Rectangle.Inflate(bounds, -1, -1);
                using (var path = SettingsPalette.Rounded(face, SystemInformation.HighContrast ? 1 : HistoryPx(5)))
                using (var brush = new SolidBrush(background))
                {
                    e.Graphics.FillPath(brush, path);
                    if (selected)
                    {
                        var borderColor = ThemeColors.Choose(SystemColors.HighlightText,
                            Color.FromArgb(174, 204, 229), SettingsPalette.Accent);
                        using (var border = new Pen(borderColor)) e.Graphics.DrawPath(border, path);
                    }
                }
            }
            else
            {
                using (var separator = new Pen(SettingsPalette.Border))
                    e.Graphics.DrawLine(separator, bounds.Left + HistoryPx(3), bounds.Bottom - 1, bounds.Right - HistoryPx(3), bounds.Bottom - 1);
            }

            int thumbWidth = HistoryPx(bounds.Width < HistoryPx(245) ? 68 : 82);
            int thumbHeight = Math.Min(bounds.Height - HistoryPx(10), HistoryPx(48));
            var thumbnail = new Rectangle(bounds.Left + HistoryPx(10), bounds.Top + (bounds.Height - thumbHeight) / 2, thumbWidth, thumbHeight);
            DrawHistoryThumbnail(e.Graphics, e.Item, thumbnail);
            using (var border = new Pen(SettingsPalette.Border))
                e.Graphics.DrawRectangle(border, thumbnail.X, thumbnail.Y, thumbnail.Width - 1, thumbnail.Height - 1);

            var menu = GetHistoryListMenuRect(bounds);
            var entry = e.Item.Tag as HistoryEntry;
            int textX = thumbnail.Right + HistoryPx(13);
            int textWidth = Math.Max(1, menu.Left - textX - HistoryPx(3));
            if (entry != null)
            {
                string date = bounds.Width < HistoryPx(245)
                    ? entry.LoadedAt.ToString(_lvHistory.ShowGroups ? "HH:mm" : "MM/dd HH:mm")
                    : entry.LoadedAt.ToString("yyyy/MM/dd HH:mm");
                int h = Font.Height + HistoryPx(3);
                int y = bounds.Top + Math.Max(1, (bounds.Height - h * 2) / 2);
                var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(e.Graphics, date, Font, new Rectangle(textX, y, textWidth, h), foreground, flags);
                TextRenderer.DrawText(e.Graphics, entry.Resolution.Width + "×" + entry.Resolution.Height, Font,
                    new Rectangle(textX, y + h, textWidth, h), muted, flags);
            }

            UiIcon.Draw(e.Graphics, menu, UiIconKind.More, foreground, HistoryPx(16));
            if (e.Item.Focused && _lvHistory.Focused)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -3, -3), foreground, background);
        }

        private static string FormatHistoryGroup(DateTime day)
        {
            if (day == DateTime.Today) return SR.T("History.Detail.Today", "Today");
            if (day == DateTime.Today.AddDays(-1)) return SR.T("History.Detail.Yesterday", "Yesterday");
            return day.ToString("yyyy/MM/dd", CultureInfo.CurrentCulture);
        }

        private void RefreshHistoryGroupHeaders()
        {
            if (_lvHistory == null || _lvHistory.IsDisposed || !_lvHistory.ShowGroups) return;
            foreach (ListViewGroup group in _lvHistory.Groups)
            {
                if (DateTime.TryParseExact(group.Name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    group.Header = SR.F("History.Detail.GroupCount", "{0} ({1})", FormatHistoryGroup(date), group.Items.Count);
            }
        }

        private void UpdateHistoryDetailTexts()
        {
            if (_historyPreview == null || _historyPreviewClosed) return;
            _historyPreview.AccessibleName = SR.T("History.Detail.Preview", "Image preview");
            _historyOcrText.AccessibleName = SR.T("History.Detail.Ocr", "OCR (extracted text)");
            _historyOcrMessage.Text = SR.T("History.Detail.NoOcr", "No extracted text.");
            if (CanPresentHistory) UpdateHistoryDetailSelection();
            if (_historyPreviewMessage.Visible && _historyPendingKey != null)
                RefreshHistoryPreviewLoadingText();
            else if (_historyPreviewMessage.Visible && _historyPreviewKey != null)
                SetPreviewMessage(HistoryPreviewStatusText(_historyPreviewStatus), CanRetryHistoryPreview(_historyPreviewStatus));
            UpdateHistoryViewButtons();
        }

        private static bool CanRetryHistoryPreview(HistoryPreviewStatus status) => status == HistoryPreviewStatus.Missing || status == HistoryPreviewStatus.Unreadable;

        private static string HistoryPreviewStatusText(HistoryPreviewStatus status)
        {
            if (status == HistoryPreviewStatus.TooLarge)
                return SR.T("History.Detail.Large", "This image is too large for a preview. Use Open to view the original.");
            if (status == HistoryPreviewStatus.Missing)
                return SR.T("History.Detail.Missing", "The original image is no longer available.");
            return SR.T("History.Detail.Unreadable", "The image could not be previewed.");
        }

        private void SetHistoryView(bool gallery)
        {
            if (_historyGridMode == gallery) return;
            _historyGridMode = gallery;
            if (gallery)
            {
                PauseHistoryDetail();
                ClearHistoryPreviewImage();
                _historyPreviewKey = null;
            }
            LayoutHistorySplit();
            UpdateHistoryViewButtons();
            if (CanPresentHistory)
            {
                RebuildListView(_viewHistory);
                UpdateHistoryDetailSelection();
                StartLazyThumbLoad();
            }
        }

        private void UpdateHistoryViewButtons()
        {
            if (_historyGridToggle == null || _historyListToggle == null) return;
            _historyGridToggle.SelectedAction = _historyGridMode;
            _historyListToggle.SelectedAction = !_historyGridMode;
            _historyGridToggle.AccessibleDescription = _historyGridMode ? SR.T("History.Detail.ActiveView", "Current view") : "";
            _historyListToggle.AccessibleDescription = !_historyGridMode ? SR.T("History.Detail.ActiveView", "Current view") : "";
        }

        private void SetHistoryDetailActions(bool single, bool available, bool hasText, bool hasSelection)
        {
            if (_historyOpen == null) return;
            _historyOpen.Enabled = single && available;
            _historyCopy.Enabled = single && available;
            _historyFolder.Enabled = single && available;
            _historyDelete.Enabled = hasSelection;
            _historyRunOcr.Enabled = single && available && !_historyOcrBusy;
            string ocrKey = _historyOcrBusy ? "History.Menu.OcrRunning" : hasText ? "History.Menu.RetryOcr" : "History.Menu.RunOcr";
            _historyRunOcr.Tag = "loc:" + ocrKey;
            string ocrLabel = SR.T(ocrKey, _historyOcrBusy ? "Recognizing…" : hasText ? "Run OCR again" : "Run OCR");
            if (_historyRunOcr.Text != ocrLabel) _historyRunOcr.Text = ocrLabel;
            _historyCopyOcr.Enabled = hasText;
            if (_btnDelete != null) _btnDelete.Enabled = hasSelection;
        }

        private void UpdateHistoryDetailSelection()
        {
            if (_historyPreviewClosed || _historyPreview == null || _lvHistory.IsDisposed) return;
            var selected = GetSelectedEntries();
            if (_btnDelete != null) _btnDelete.Enabled = selected.Count > 0;
            if (_historyCount != null)
                _historyCount.Text = _viewHistory.Count == _allHistory.Count
                    ? SR.F("History.Detail.Count", "{0} items", _viewHistory.Count)
                    : SR.F("History.Detail.FilteredCount", "{0} / {1} items", _viewHistory.Count, _allHistory.Count);

            int protectedCount = _allHistory.Count(e => e.RetentionProtected);
            if (_historyCount != null && protectedCount > 0)
            {
                _historyCount.Text += "  ·  " + SR.F("History.Retention.ProtectedCount", "{0} protected", protectedCount);
                toolTip1?.SetToolTip(_historyCount, SR.T("History.Retention.Hint"));
            }
            else if (_historyCount != null) toolTip1?.SetToolTip(_historyCount, string.Empty);

            if (_historyGridMode || _historySplit.Panel2Collapsed || !CanPresentHistory) return;
            var entry = selected.Count == 1 ? selected[0] : null;
            if (entry == null)
            {
                CancelHistoryPreviewRequest();
                ClearHistoryPreviewImage();
                _historyPreviewKey = null;
                _historySelectionMeta.Text = selected.Count > 1
                    ? SR.F("History.Detail.SelectedCount", "{0} selected", selected.Count) : "";
                SetPreviewMessage(selected.Count > 1
                    ? SR.T("History.Detail.Multiple", "Select one capture to preview it.")
                    : SR.T("History.Detail.Select", "Select a capture to preview it."));
                SetHistoryOcrText("");
                SetHistoryDetailActions(false, false, selected.Any(e => !string.IsNullOrWhiteSpace(e.Description)), selected.Count > 0);
                return;
            }
            string key = GetStableKey(entry);
            _historySelectionMeta.Text = entry.LoadedAt.ToString("yyyy/MM/dd HH:mm") + "  |  " +
                entry.Resolution.Width + " × " + entry.Resolution.Height;
            SetHistoryOcrText(entry.Description ?? "");
            bool available = !string.IsNullOrWhiteSpace(entry.Path);
            if (key == _historyPreviewKey)
                available = _historyPreviewFileAvailable;
            SetHistoryDetailActions(true, available, !string.IsNullOrWhiteSpace(entry.Description), true);
            if (key == _historyPreviewKey || key == _historyPendingKey) return;
            CancelHistoryPreviewRequest();
            ClearHistoryPreviewImage();
            _historyPreviewKey = null;
            _historyPendingKey = key;
            _historyPendingPath = entry.Path;
            _historyPreviewLoadingStartedAt = Environment.TickCount;
            SetPreviewMessage(string.Empty);
            if (_historyPreviewTimer == null)
            {
                _historyPreviewTimer = new System.Windows.Forms.Timer { Interval = 120 };
                _historyPreviewTimer.Tick += HistoryPreviewTick;
            }
            _historyPreviewTimer.Interval = _historyPreviewTask == null ? 120 : 20;
            _historyPreviewTimer.Start();
        }

        private void AttachHistoryOcrContextMenu(RichTextBox textBox)
        {
            var menu = new ContextMenuStrip(components) { ShowImageMargin = false };
            UiFont.Bind(menu, 9f);
            var copy = new ToolStripMenuItem { ShortcutKeyDisplayString = "Ctrl+C" };
            var selectAll = new ToolStripMenuItem { ShortcutKeyDisplayString = "Ctrl+A" };
            var copySingleLine = new ToolStripMenuItem();
            Action copySelection = () =>
            {
                if (textBox.SelectionLength > 0)
                    CopyHistorySelection(OcrTextFormatter.ClipboardText(textBox.SelectedText));
            };
            copy.Click += (_, __) => copySelection();
            textBox.KeyDown += (_, e) =>
            {
                if (e.Control && !e.Alt && !e.Shift && e.KeyCode == Keys.C)
                {
                    copySelection();
                    e.SuppressKeyPress = true;
                }
            };
            copySingleLine.Click += (_, __) =>
            {
                if (textBox.SelectionLength <= 0) return;
                var flattened = OcrTextFormatter.SingleLine(textBox.SelectedText);
                if (flattened.Length > 0) CopyHistorySelection(flattened);
            };
            selectAll.Click += (_, __) => textBox.SelectAll();
            menu.Items.AddRange(new ToolStripItem[] { copy, copySingleLine, selectAll });
            menu.Opening += (_, __) =>
            {
                copy.Text = SR.T("History.Detail.CopySelection", "Copy");
                selectAll.Text = SR.T("History.Detail.SelectAll", "Select all");
                copy.Enabled = textBox.SelectionLength > 0;
                copySingleLine.Text = SR.T("History.Detail.CopySingleLine", "Copy as single line");
                copySingleLine.Enabled = copy.Enabled;
                selectAll.Enabled = textBox.TextLength > 0;
                ThemeColors.ApplyMenu(menu);
            };
            textBox.ContextMenuStrip = menu;
        }

        private static void CopyHistorySelection(string text)
        {
            try { Clipboard.SetText(text); }
            catch (Exception ex) { Log.Debug("OCR selection copy failed: " + ex.Message, "History"); }
        }

        private void CopyHistoryDetailOcr()
        {
            var selected = GetSelectedEntries();
            if (selected.Count == 1 && !string.IsNullOrWhiteSpace(selected[0].Description))
            {
                try { Clipboard.SetText(selected[0].Description); } catch { /* same safe behavior as existing copy */ }
            }
            else CopyOcrSelected();
        }

        private void SetHistoryOcrText(string text)
        {
            if (_historyOcrText == null) return;
            bool has = !string.IsNullOrWhiteSpace(text);
            var display = text.Length > HistoryOcrDisplayLimit ? text.Substring(0, HistoryOcrDisplayLimit) +
                "\r\n" + SR.T("History.Detail.OcrTruncated", "(Preview shortened; Copy text copies the full result.)") : text;
            // RichEdit returns paragraph breaks as LF even when the source
            // uses CRLF. Compare the display representation so re-selecting
            // the same entry or changing UI language does not reset its caret.
            // Full-result copy still uses the untouched history Description.
            display = display.Replace("\r\n", "\n").Replace('\r', '\n');
            if (_historyOcrText.Text != display)
            {
                UiFont.BindReadingText(_historyOcrText, display);
                _historyOcrText.Text = display;
                _historyOcrText.SelectionStart = 0;
            }
            _historyOcrMessage.Visible = !has;
            if (!has) _historyOcrMessage.BringToFront();
        }

        private void SetPreviewMessage(string message, bool retry = false)
        {
            if (_historyRetryPreview != null)
                _historyRetryPreview.Visible = retry;
            if (_historyPreviewMessage.Text != message) _historyPreviewMessage.Text = message;
            _historyPreviewMessage.Visible = true;
            _historyPreviewMessage.BringToFront();
            if (retry) _historyRetryPreview.BringToFront();
        }

        private void RefreshHistoryPreviewLoadingText()
        {
            if (_historyPendingKey == null || !CanPresentHistory || _historyGridMode || _historySplit.Panel2Collapsed) return;
            string text = unchecked(Environment.TickCount - _historyPreviewLoadingStartedAt) >= LoadingTextDelayMs
                ? SR.T("Settings.Loading", "Loading...") : string.Empty;
            if (_historyPreviewMessage.Text != text || !_historyPreviewMessage.Visible) SetPreviewMessage(text);
        }

        private void RetryHistoryPreview()
        {
            var selected = GetSelectedEntries();
            if (!CanPresentHistory || selected.Count != 1) return;
            _historyThumbFailedKeys.Remove(GetStableKey(selected[0]));
            RefreshHistoryItemToolTips();
            _lvHistory?.Invalidate();
            CancelHistoryPreviewRequest();
            _historyPreviewKey = null;
            UpdateHistoryDetailSelection();
            StopLazyThumbLoad();
            StartLazyThumbLoad();
        }

        private void ClearHistoryPreviewImage()
        {
            if (_historyPreview == null || _historyPreview.IsDisposed) return;
            var old = _historyPreview.Image;
            _historyPreview.Image = null;
            old?.Dispose();
        }

        private void CancelHistoryPreviewRequest()
        {
            _historyPreviewCancellation?.Cancel();
            _historyPreviewVersion++;
            _historyPendingKey = null;
            _historyPendingPath = null;
            if (_historyPreviewTask == null) _historyPreviewTimer?.Stop();
        }

        // The timer polls the worker task; completion is published exclusively
        // on the WinForms thread, regardless of ambient SynchronizationContext.
        private void HistoryPreviewTick(object sender, EventArgs e)
        {
            if (InvokeRequired) return;
            if (_historyPreviewTask != null)
            {
                if (!_historyPreviewTask.IsCompleted) { RefreshHistoryPreviewLoadingText(); return; }
                var task = _historyPreviewTask;
                var cancellation = _historyPreviewCancellation;
                int version = _historyPreviewTaskVersion;
                string key = _historyPreviewTaskKey;
                HistoryPreviewResult result = null;
                try
                {
                    result = task.GetAwaiter().GetResult(); // completed only
                    if (!_historyPreviewClosed && !IsDisposed && !Disposing && version == _historyPreviewVersion &&
                        CanPresentHistory && !_historyGridMode && !_historySplit.Panel2Collapsed &&
                        result.Status != HistoryPreviewStatus.Cancelled)
                    {
                        _historyPreviewKey = key;
                        _historyPreviewStatus = result.Status;
                        _historyPreviewFileAvailable = result.FileAvailable;
                        _historyPendingKey = null;
                        _historyPendingPath = null;
                        if (result.Status == HistoryPreviewStatus.Ready)
                        {
                            ClearHistoryPreviewImage();
                            _historyPreview.Image = result.TakeFrame();
                            _historyPreviewMessage.Visible = false;
                            _historyRetryPreview.Visible = false;
                        }
                        else SetPreviewMessage(HistoryPreviewStatusText(result.Status), CanRetryHistoryPreview(result.Status));
                        var entry = GetSelectedEntries().FirstOrDefault();
                        SetHistoryDetailActions(true, result.FileAvailable, !string.IsNullOrWhiteSpace(entry?.Description), true);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("History image preview failed: " + ex.Message, "History");
                    if (!_historyPreviewClosed && !IsDisposed && version == _historyPreviewVersion)
                    {
                        _historyPreviewKey = key;
                        _historyPreviewStatus = HistoryPreviewStatus.Unreadable;
                        _historyPreviewFileAvailable = false;
                        _historyPendingKey = null;
                        _historyPendingPath = null;
                        SetPreviewMessage(SR.T("History.Detail.Unreadable", "The image could not be previewed."), true);
                    }
                }
                finally
                {
                    result?.Dispose();
                    _historyPreviewTask = null;
                    _historyPreviewCancellation = null;
                    _historyPreviewTaskKey = null;
                    _historyPreviewBusy = false;
                    cancellation?.Dispose();
                }
                // A selection changed during decoding. Debounce again rather
                // than immediately opening the next file on a rapid key repeat.
                if (_historyPendingKey != null && CanPresentHistory && !_historyGridMode && !_historySplit.Panel2Collapsed)
                {
                    _historyPreviewTimer.Interval = 120;
                    RefreshHistoryPreviewLoadingText();
                    return;
                }
            }

            if (_historyPreviewClosed || !CanPresentHistory || _historyGridMode || _historySplit.Panel2Collapsed ||
                _historyPendingKey == null)
            {
                CancelHistoryPreviewRequest();
                return;
            }
            RefreshHistoryPreviewLoadingText();
            string path = _historyPendingPath;
            var tokenSource = new CancellationTokenSource();
            _historyPreviewCancellation = tokenSource;
            _historyPreviewTaskKey = _historyPendingKey;
            _historyPreviewTaskVersion = _historyPreviewVersion;
            _historyPreviewBusy = true;
            _historyPreviewTask = Task.Run(() => HistoryPreviewLoader.Load(path, tokenSource.Token));
            _historyPreviewTimer.Interval = 20;
        }

        private void DisposePreviewTask()
        {
            var task = _historyPreviewTask;
            var cancellation = _historyPreviewCancellation;
            _historyPreviewTask = null;
            _historyPreviewCancellation = null;
            _historyPreviewBusy = false;
            if (task != null)
                task.ContinueWith(completed =>
                {
                    try
                    {
                        if (completed.Status == TaskStatus.RanToCompletion) completed.Result?.Dispose();
                        else if (completed.IsFaulted) { var ignored = completed.Exception; }
                    }
                    finally { cancellation?.Dispose(); }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else cancellation?.Dispose();
        }

        private void PauseHistoryDetail()
        {
            if (_historySearchTimer?.Enabled == true) { _historySearchTimer.Stop(); _historyRefreshPending = true; }
            CancelHistoryPreviewRequest();
        }

        private void QueueHistorySearch()
        {
            if (_loadingUi || !CanPresentHistory) return;
            if (_historySearchTimer == null)
            {
                _historySearchTimer = new System.Windows.Forms.Timer { Interval = 130 };
                _historySearchTimer.Tick += (_, __) =>
                {
                    _historySearchTimer.Stop();
                    ApplyFilterAndRefresh();
                };
            }
            _historySearchTimer.Stop();
            _historySearchTimer.Start();
        }

        private void DisposeHistoryDetail()
        {
            if (_historyPreviewClosed) return;
            _historyPreviewClosed = true;
            PauseHistoryDetail();
            if (_historyPreviewTimer != null) { _historyPreviewTimer.Tick -= HistoryPreviewTick; _historyPreviewTimer.Dispose(); _historyPreviewTimer = null; }
            DisposePreviewTask();
            _historySearchTimer?.Dispose();
            _historySearchTimer = null;
            ClearHistoryPreviewImage();
        }
    }
}




