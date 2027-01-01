using Kiritori.Helpers;
using Kiritori.Services.Logging; 
using Kiritori.Services.History;
using Kiritori.Services.Ocr;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;
using System.Windows.Forms;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;

namespace Kiritori
{
    // Repaint only the visible native group labels with the palette's readable
    // foreground. Preserve the native grouping, scrolling and item drawing.
    internal sealed class HistoryThemeListView : ListView
    {
        private const int WmPaint = 0x000f, WmPrintClient = 0x0318;
        private const int GetGroupInfoByIndex = 0x1000 + 153, GetGroupRect = 0x1000 + 98;
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            internal int Left, Top, Right, Bottom;
            internal Rectangle Rectangle => Rectangle.FromLTRB(Left, Top, Right, Bottom);
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct GroupInfo
        {
            internal uint Size, Mask;
            internal IntPtr Header;
            internal int HeaderCapacity;
            internal IntPtr Footer;
            internal int FooterCapacity, GroupId;
            internal uint StateMask, State, Align;
            internal IntPtr Subtitle;
            internal uint SubtitleCapacity;
            internal IntPtr Task;
            internal uint TaskCapacity;
            internal IntPtr DescriptionTop;
            internal uint DescriptionTopCapacity;
            internal IntPtr DescriptionBottom;
            internal uint DescriptionBottomCapacity;
            internal int TitleImage, ExtendedImage, FirstItem;
            internal uint ItemCount;
            internal IntPtr SubsetTitle;
            internal uint SubsetTitleCapacity;
        }
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendGroupInfo(IntPtr hwnd, int message, IntPtr group, ref GroupInfo value);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendGroupRect(IntPtr hwnd, int message, IntPtr group, ref NativeRect value);

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != WmPaint && m.Msg != WmPrintClient) return;
            if (!ThemeColors.IsDark || !IsHandleCreated || !ShowGroups || Groups.Count == 0) return;
            if (m.Msg == WmPaint)
            {
                using (var graphics = Graphics.FromHwnd(Handle)) DrawVisibleGroupLabels(graphics);
            }
            else if (m.Msg == WmPrintClient && m.WParam != IntPtr.Zero)
            {
                using (var graphics = Graphics.FromHdc(m.WParam)) DrawVisibleGroupLabels(graphics);
            }
        }

        private bool TryGetLabelBounds(int index, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            var group = new GroupInfo { Size = (uint)Marshal.SizeOf(typeof(GroupInfo)), Mask = 0x10 }; // LVGF_GROUPID
            if (SendGroupInfo(Handle, GetGroupInfoByIndex, new IntPtr(index), ref group) == IntPtr.Zero) return false;
            var rect = new NativeRect { Top = 2 }; // LVGGR_LABEL
            if (SendGroupRect(Handle, GetGroupRect, new IntPtr(group.GroupId), ref rect) == IntPtr.Zero) return false;
            bounds = rect.Rectangle;
            return bounds.Width > 0 && bounds.Height > 0;
        }

        private void DrawVisibleGroupLabels(Graphics graphics)
        {
            // Day groups are inserted in their displayed chronological order.
            // Locate the viewport start in O(log groups), then visit only visible labels.
            int first = 0, end = Groups.Count;
            while (first < end)
            {
                int middle = first + (end - first) / 2;
                if (!TryGetLabelBounds(middle, out var rect)) return;
                if (rect.Bottom <= ClientRectangle.Top) first = middle + 1;
                else end = middle;
            }
            using (var brush = new SolidBrush(BackColor))
            {
                for (int i = first; i < Groups.Count; i++)
                {
                    if (!TryGetLabelBounds(i, out var label)) break;
                    if (label.Top >= ClientRectangle.Bottom) break;
                    string caption = Groups[i].Header;
                    var textSize = TextRenderer.MeasureText(graphics, caption, Font, Size.Empty,
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
                    label.Width = Math.Max(label.Width, textSize.Width + 6);
                    var area = Rectangle.Intersect(label, ClientRectangle);
                    if (area.Width <= 0 || area.Height <= 0) continue;
                    graphics.FillRectangle(brush, area);
                    TextRenderer.DrawText(graphics, caption, Font, area, SettingsPalette.Text,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                        TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.NoPadding);
                }
            }
        }
    }

    // The real native edit control owns keystrokes, selection and accessibility.
    // Reserve a small leading margin for a theme-aware decorative search glyph.
    internal sealed class HistorySearchBox : TextBox
    {
        private const int WmPaint = 0x000f, WmPrintClient = 0x0318, EmSetMargins = 0x00d3;
        private const int EcLeftMargin = 1;
        private int SearchPx(int logical) => Math.Max(1, (int)Math.Round(logical * DeviceDpi / 96f));
        private string _cue;
        internal string Cue
        {
            get => _cue;
            set { _cue = value; Invalidate(); }
        }

        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendSearchMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        private void ApplySearchMargin()
        {
            if (IsHandleCreated)
                SendSearchMessage(Handle, EmSetMargins, new IntPtr(EcLeftMargin), new IntPtr(SearchPx(20)));
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ApplySearchMargin(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); ApplySearchMargin(); Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); ApplySearchMargin(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (!IsHandleCreated || (m.Msg != WmPaint && m.Msg != WmPrintClient)) return;
            if (m.Msg == WmPaint)
            {
                using (var graphics = Graphics.FromHwnd(Handle)) PaintSearchFace(graphics);
            }
            else if (m.WParam != IntPtr.Zero)
            {
                using (var graphics = Graphics.FromHdc(m.WParam)) PaintSearchFace(graphics);
            }
        }

        private void PaintSearchFace(Graphics graphics)
        {
            var bounds = ClientRectangle;
            int margin = Math.Min(SearchPx(20), bounds.Width);
            if (margin < 1 || bounds.Height < 1) return;
            // Keep the icon and placeholder out of the real editable text/caret area.
            var icon = new Rectangle(0, 0, margin - SearchPx(3), bounds.Height);
            using (var brush = new SolidBrush(BackColor)) graphics.FillRectangle(brush, new Rectangle(0, 0, margin, bounds.Height));
            UiIcon.Draw(graphics, icon, UiIconKind.Magnify, SettingsPalette.Muted, SearchPx(14));
            if (TextLength != 0 || string.IsNullOrEmpty(Cue)) return;
            var cueRect = Rectangle.FromLTRB(margin + SearchPx(Focused ? 2 : 0), 0, bounds.Right, bounds.Bottom);
            if (cueRect.Width < 1) return;
            TextRenderer.DrawText(graphics, Cue, Font, cueRect, SettingsPalette.Muted,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);
        }
    }

    public partial class PrefForm
    {
        // History タブ用
        private ListView _lvHistory;
        private ImageList _imgThumbs; // native layout: one immutable placeholder only
        private readonly Dictionary<string, Bitmap> _historyThumbCache = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        private bool _historyUiInitialized;
        private bool _thumbLoadingActive, _thumbDecodeBusy;
        private CancellationTokenSource _thumbDecodeCancellation;
        private int _thumbGeneration;
        private Queue<HistoryEntry> _thumbQueue;
        private System.Windows.Forms.Timer _thumbTimer;
        private Task<Bitmap> _thumbDecodeTask;
        private string _thumbDecodeKey;
        private int _thumbDecodeGeneration;
        private EventHandler _historyChangedHandler;
        private Action _historyCultureChangedHandler;
        private Color _historyPageBackColor => SettingsPalette.Card;
        private Color _historyCardBackColor => ThemeColors.Choose(SystemColors.Window, Color.White, SettingsPalette.Card);
        private Color _historyCardBorderColor => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(218, 226, 236), SettingsPalette.Border);
        private Color _historyCardHoverBorderColor => ThemeColors.Choose(SystemColors.Highlight, Color.FromArgb(135, 167, 214), SettingsPalette.Accent);
        private Color _historyCardSelectedColor => ThemeColors.Choose(SystemColors.Highlight, Color.FromArgb(45, 108, 223), Color.FromArgb(35, 83, 145));
        private Color _historyMutedTextColor => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(108, 117, 129), SettingsPalette.Muted);
        private Color _historyMetaFillColor => ThemeColors.Choose(SystemColors.Window, Color.FromArgb(237, 242, 248), SettingsPalette.Hover);
        
        private Color _historyMetaTextColor => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(69, 84, 104), SettingsPalette.Text);
        
        private Color _historyActionFillColor => ThemeColors.Choose(SystemColors.Window, Color.FromArgb(248, 250, 252), SettingsPalette.ReadOnly);
        private Color _historyActionBorderColor => ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(201, 210, 222), SettingsPalette.Border);

        // サムネ設定
        private const int THUMB_W = 192 / 2;
        private const int THUMB_H = 108 / 2;
        private Bitmap _placeholder; // transparent native layout placeholder; visual glyphs are drawn live
        private readonly HashSet<string> _historyThumbFailedKeys = new HashSet<string>(StringComparer.Ordinal);
        // タブが今表示中かどうか（通知の最適化に使える）
        internal bool IsHistoryTabActive =>
            this.tabControl?.SelectedTab == this.tabHistory;
        private bool CanPresentHistory => IsHistoryTabActive && Visible &&
            WindowState != FormWindowState.Minimized && !IsDisposed && !Disposing;

        // データ
        private readonly HistorySearchIndex _historySearchIndex = new HistorySearchIndex();
        private List<HistoryEntry> _allHistory = new List<HistoryEntry>();
        private List<HistoryEntry> _viewHistory = new List<HistoryEntry>();

        // UI
        private Panel _historyToolbar;
        private TextBox _txtSearch;
        private ComboBox _cboSort;
        private ComboBox _cboOrder;
        private Button _btnClearHistory;
        private Button _btnDelete;
        private ContextMenuStrip _ctxHistory;
        private ToolStripMenuItem _miOpen, _miOpenFolder, _miCopyPath, _miCopyOcr, _miCopyImage, _miDelete;
        private ToolStripMenuItem _miRunOcr;

        private enum SortKey { LoadedAt, FileName, Width, Height }
        private SortKey _sortKey = SortKey.LoadedAt;
        private bool _sortAsc = false;

        // 空表示用
        private Panel _emptyState;
        private Label _emptyTitle;
        private Label _emptyBody;
        private Button _btnEnableHistory;
        
        public void BuildHistoryTab()
        {
            EnsureHistoryTabUi();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        private const int EM_SETCUEBANNER = 0x1501;
        private void SetCueBanner(TextBox tb, string text, bool showWhenFocused = true)
        {
            if (tb == null || tb.IsDisposed) return;
            if (tb is HistorySearchBox historySearch)
            {
                historySearch.Cue = text;
                historySearch.AccessibleName = text;
                historySearch.Invalidate();
                text = string.Empty; // the themed edit control paints its own cue
            }

            Action apply = () =>
            {
                try
                {
                    // wParam=1 でフォーカス時も表示（好みで false に）
                    SendMessage(tb.Handle, EM_SETCUEBANNER, showWhenFocused ? new IntPtr(1) : IntPtr.Zero, text ?? "");
                }
                catch { /* noop */ }
            };

            if (tb.IsHandleCreated) apply();
            else
            {
                // ハンドル作成後に一度だけ適用
                EventHandler h = null;
                h = (s, e) =>
                {
                    tb.HandleCreated -= h;
                    apply();
                };
                tb.HandleCreated += h;
            }
        }
        private void EnsureHistoryEmptyStateUi()
        {
            if (_emptyState != null) return;

            _emptyState = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = _historyPageBackColor,
                Visible = false  // 初期は非表示
            };

            _emptyTitle = new Label
            {
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Top,
                Height = 36
            };

            _emptyBody = new Label
            {
                AutoSize = false,
                TextAlign = ContentAlignment.TopCenter,
                Dock = DockStyle.Top,
                Height = 48
            };

            UiFont.Bind(_emptyTitle, 11f, FontStyle.Bold);
            UiFont.Bind(_emptyBody, 9f);

            _btnEnableHistory = new SettingsActionButton
            {
                AutoSize = false,
                // Anchor = AnchorStyles.Top,
                Width = 200,
                Dock = DockStyle.Top,
                Visible = false // 無効化時のみ表示
            };
            _btnEnableHistory.Click += (s, e) =>
            {
                try
                {
                    // 上限を1件にして有効化（好みで既定値を変更可）
                    var settings = Properties.Settings.Default;
                    int previous = settings.HistoryLimit;
                    settings.HistoryLimit = Math.Max(10, Decimal.ToInt32(textBoxHistory.Value));
                    if (!PersistSettingsOnly(nameof(Properties.Settings.Default.HistoryLimit)))
                    {
                        settings.HistoryLimit = previous;
                        RefreshDirtyState();
                        return;
                    }

                    // 画面をリロード
                    _txtSearch.Text = "";
                    if (ResolveMain() == null) HistoryBridge.RaiseChanged(this);
                    UpdateHistoryEmptyState();        // 念のため更新
                }
                catch { /* noop */ }
            };

            // 中央寄せのためのレイアウト
            var host = new Panel { Dock = DockStyle.Fill };
            var spacerTop = new Panel { Dock = DockStyle.Top, Height = 40 };
            var center = new Panel { Dock = DockStyle.Top, Height = 140 };
            var spacerBottom = new Panel { Dock = DockStyle.Fill };

            center.Controls.Add(_btnEnableHistory);
            center.Controls.Add(_emptyBody);
            center.Controls.Add(_emptyTitle);

            _emptyState.Controls.Add(spacerBottom);
            _emptyState.Controls.Add(center);
            _emptyState.Controls.Add(spacerTop);

            if (_historyMaster != null) _historyMaster.Controls.Add(_emptyState);
            else this.tabHistory.Controls.Add(_emptyState);
            _emptyState.BringToFront();

            UpdateHistoryEmptyTexts(); // 初回文言設定
        }

        private void UpdateHistoryEmptyTexts()
        {
            // ローカライズ
            _emptyTitle.Text = SR.T("History.Empty.Title", "No history yet");
            _emptyBody.Text  = SR.T("History.Empty.Body", "Your captures will appear here.\nUse the capture shortcut or toolbar to get started.");

            _btnEnableHistory.Text = SR.T("History.Empty.EnableButton", "Enable history");
        }
        private void UpdateHistoryEmptyState()
        {
            EnsureHistoryEmptyStateUi();

            int limit = ResolveMain()?.CommittedHistoryLimit ?? Properties.Settings.Default.HistoryLimit;
            bool disabled = (limit <= 0 && _allHistory.Count == 0);
            bool empty = (_viewHistory == null || _viewHistory.Count == 0);

            // 空状態にするか？
            bool show = disabled || empty;

            _emptyState.Visible = show;
            if (!show) return;

            // 文言とボタンの出し分け
            if (disabled)
            {
                _emptyTitle.Text = SR.T("History.Empty.Disabled.Title", "History is turned off");
                _emptyBody.Text  = SR.T("History.Empty.Disabled.Body", "Set the history limit above 0 to save new captures.");
                _btnEnableHistory.Visible = true;
            }
            else // 件数0
            {
                UpdateHistoryEmptyTexts();
                if (!string.IsNullOrWhiteSpace(_txtSearch?.Text))
                {
                    _emptyTitle.Text = SR.T("History.Detail.NoMatches", "No matching captures");
                    _emptyBody.Text = SR.T("History.Detail.NoMatchesBody", "Try another search or clear the filter.");
                }
                _btnEnableHistory.Visible = false;
            }

            // オーバーレイを最前面に
            _emptyState.BringToFront();
        }

        private void BuildHistoryToolbar()
        {
            if (_historyToolbar != null) return;

            _historyToolbar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
                Padding = new Padding(27, 6, 27, 12), BackColor = SettingsPalette.Card
            };

            _txtSearch = new HistorySearchBox { Name = "HistorySearch", Width = 185 };
            // プレースホルダー（ハンドル生成後に設定）
            // _txtSearch.HandleCreated += (s, e) => { try { SendMessage(_txtSearch.Handle, EM_SETCUEBANNER, 1, "検索（ファイル名 / パス）"); } catch { } };
            _txtSearch.TextChanged += (s, e) => QueueHistorySearch();

            _cboSort = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 115 };
            _cboSort.Items.AddRange(new object[] {
                SR.T("History.Toolbar.SortByDate", "Captured Time"),
                SR.T("History.Toolbar.SortByName", "File Name"),
                SR.T("History.Toolbar.SortByWidth", "Width"),
                SR.T("History.Toolbar.SortByHeight", "Height"),
                });
            _cboSort.SelectedIndex = 0;
            _cboSort.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingUi || _cboSort.SelectedIndex < 0) return;
                switch (_cboSort.SelectedIndex)
                {
                    case 1: _sortKey = SortKey.FileName; break;
                    case 2: _sortKey = SortKey.Width; break;
                    case 3: _sortKey = SortKey.Height; break;
                    default: _sortKey = SortKey.LoadedAt; break;
                }
                ApplySortAndRefresh();
            };

            _cboOrder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 94 };
            _cboOrder.Items.AddRange(new object[] {
                SR.T("History.Toolbar.OrderDesc", "Descending"),
                SR.T("History.Toolbar.OrderAsc", "Ascending")
                });
            _cboOrder.SelectedIndex = 0; // 既定：降順
            _cboOrder.SelectedIndexChanged += (s, e) => { if (_loadingUi || _cboOrder.SelectedIndex < 0) return; _sortAsc = (_cboOrder.SelectedIndex == 1); ApplySortAndRefresh(); };

            _btnClearHistory = new SettingsActionButton
            {
                Text = SR.T("History.Toolbar.Clear", "Clear search"),
                Left = _cboOrder.Right + 8,
                Top = 10,
                Width = 62,
                Height = 28,
                AutoSize = true,
                Tag = "History.Toolbar.Clear"
            };
            _btnClearHistory.Click += (s, e) =>
            {
                _txtSearch.Text = "";
                _historyThumbFailedKeys.Clear();
                _historySearchTimer?.Stop();
                CancelHistoryPreviewRequest();
                ClearHistoryPreviewImage();
                _historyPreviewKey = null;
                try
                {
                    var snap = HistoryBridge.GetSnapshot();
                    RefreshAllHistory(snap);
                }
                catch
                {
                    ApplyFilterAndRefresh();
                }
            };
            _btnDelete = new SettingsActionButton
            {
                Text = SR.T("History.Toolbar.DeleteSelected", "Delete Selected"),
                Left = _btnClearHistory.Right + 8,
                Top = 10,
                Width = 112,
                Height = 28,
                AutoSize = true
            };
            _btnDelete.Click += (s, e) => DeleteSelected();

            _historyListToggle = NewHistoryButton("List", "History.Detail.List", (_, __) => SetHistoryView(false));
            _historyGridToggle = NewHistoryButton("Grid", "History.Detail.Grid", (_, __) => SetHistoryView(true));
            _historyListToggle.Margin = new Padding(0, 3, 0, 3);
            _historyGridToggle.Margin = new Padding(0, 3, 6, 3);
            _historyListToggle.MinimumSize = new Size(HistoryPx(58), HistoryPx(32));
            _historyGridToggle.MinimumSize = new Size(HistoryPx(64), HistoryPx(32));
            _historyCount = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(4, 3, 6, 3), ForeColor = SettingsPalette.Muted };
            UiFont.Bind(_historyCount, 9f);
            foreach (var control in new Control[] { _txtSearch, _cboSort, _cboOrder, _btnClearHistory, _btnDelete })
            {
                UiFont.Bind(control, 10f);
                control.Margin = new Padding(0, 3, 6, 3);
            }
            // Keep the mutually exclusive view choices adjacent when the toolbar wraps.
            var views = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                Margin = Padding.Empty, Padding = Padding.Empty, BackColor = SettingsPalette.Card
            };
            views.Controls.AddRange(new Control[] { _historyListToggle, _historyGridToggle });
            _historyToolbar.Controls.AddRange(new Control[] { _txtSearch, _cboSort, _cboOrder,
                _btnClearHistory, views, _btnDelete, _historyCount });
            foreach (var combo in new[] { _cboSort, _cboOrder })
            {
                combo.FontChanged += (_, __) => FitHistoryToolbarWidths();
                combo.DpiChangedAfterParent += (_, __) => FitHistoryToolbarWidths();
                combo.HandleCreated += (_, __) => FitHistoryToolbarWidths();
            }
            _historyToolbar.SizeChanged += (_, __) => FitHistoryToolbarWidths();
            var host = BuildHistoryMasterDetail();
            this.tabHistory.Controls.Add(host);
            this.tabHistory.Controls.Add(_historyToolbar);
            host.BringToFront();
            UpdateHistoryViewButtons();
            _btnDelete.Enabled = false;
            UpdateHistoryToolbarTexts();
        }

        private static bool IsUsableImage(Image img)
        {
            if (img == null) return false;
            try
            {
                // Width/Height アクセスで ObjectDisposed や Argument 例外が出るケースを吸収
                return img.Width > 0 && img.Height > 0;
            }
            catch { return false; }
        }

        // he.Thumb を安全に取り出す（使えなければ placeholder）
        bool _subscribedToHistory = false;
        internal bool ReceivesHistoryChanges => _subscribedToHistory;
        private void EnsureHistoryTabUi()
        {
            if (_historyUiInitialized) return;

            _lvHistory = new HistoryThemeListView
            {
                Dock = DockStyle.Fill,
                View = View.Tile,                 // ← Tile 表示
                OwnerDraw = true,                 // ← 自前描画ON
                BorderStyle = BorderStyle.None,
                HideSelection = false,
                FullRowSelect = true,
                MultiSelect = true,
                BackColor = _historyPageBackColor,
                UseCompatibleStateImageBehavior = false,
                ShowItemToolTips = true,
                ShowGroups = true,
                Padding = new Padding(0)
            };
            this.tabHistory.BackColor = _historyPageBackColor;
            // タイル寸法（DPI対応）
            UpdateHistoryTileMetrics();
            this.FontChanged += (s, e) => UpdateHistoryTileMetrics();
            this.HandleCreated += (s, e) => UpdateHistoryTileMetrics();

            // OwnerDraw フック
            _lvHistory.DrawItem += LvHistory_DrawItem;
            _lvHistory.MouseMove += LvHistory_MouseMove;
            _lvHistory.MouseUp += LvHistory_MouseUp;
            _lvHistory.MouseLeave += (s, e) => { _historyHotIndex = -1; _lvHistory.Invalidate(); };

            _lvHistory.GetType().GetProperty("DoubleBuffered",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.SetValue(_lvHistory, true, null);

            // _imgThumbs = new ImageList { ImageSize = new Size(THUMB_W, THUMB_H), ColorDepth = ColorDepth.Depth32Bit };
            // _lvHistory.LargeImageList = _imgThumbs;
            _imgThumbs = new ImageList
            {
                ImageSize = new Size(THUMB_W, THUMB_H),
                ColorDepth = ColorDepth.Depth32Bit
            };
            // Native ImageList supplies layout only. Never regenerate its handle or
            // change the thumbnail queue/cache for a theme switch.
            _placeholder = new Bitmap(THUMB_W, THUMB_H);
            _imgThumbs.Images.Add("__placeholder__", _placeholder);
            _lvHistory.LargeImageList = _imgThumbs;
            _thumbQueue = new Queue<HistoryEntry>();


            BuildHistoryToolbar();
            BuildHistoryContextMenu();
            
            _historyCultureChangedHandler = () =>
            {
                try
                {
                    UpdateHistoryToolbarTexts();
                    if (_emptyTitle != null) UpdateHistoryEmptyTexts();
                    UpdateHistoryContextMenuTexts();
                    RefreshHistoryItemToolTips();
                    RefreshHistoryGroupHeaders();
                    UpdateHistoryDetailTexts();
                    if (CanPresentHistory && _historyActivated)
                    {
                        UpdateHistoryEmptyState();
                        _lvHistory?.Invalidate();
                    }
                }
                catch { /* noop */ }
            };
            SR.CultureChanged += _historyCultureChangedHandler;
            _historyUiInitialized = true;

            _lvHistory.ItemActivate += (s, e) => OpenSelected();
            _lvHistory.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; }
                else if (e.KeyCode == Keys.Enter) { OpenSelected(); e.Handled = true; }
            };

            if (!_subscribedToHistory)
            {
                _historyChangedHandler = (s, e) =>
                {
                    if (!CanPresentHistory || !_historyActivated)
                    {
                        _historySnapshotStale = true;
                        return;
                    }
                    var snap = Kiritori.Services.History.HistoryBridge.GetSnapshot();
                    RefreshAllHistory(snap);
                };
                Kiritori.Services.History.HistoryBridge.HistoryChanged += _historyChangedHandler;
                _subscribedToHistory = true;
            }
        }
        private void UpdateHistoryTileMetrics()
        {
            if (_lvHistory == null || _lvHistory.IsDisposed) return;
            Size next;
            if (_historyGridMode)
            {
                int tileW = THUMB_W + HistoryPx(132 + 12 + 22);
                next = new Size(tileW, Math.Max(THUMB_H + HistoryPx(16), HistoryPx(88)));
            }
            else
            {
                // A native single-column tile list, not nested per-row controls.
                // Reserve scrollbar space so tiles cannot wrap into two columns.
                int width = Math.Max(HistoryPx(170), _lvHistory.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - HistoryPx(4));
                next = new Size(width, Math.Max(HistoryPx(68), Font.Height * 2 + HistoryPx(14)));
            }
            if (_lvHistory.TileSize != next) _lvHistory.TileSize = next;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct HistoryComboRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct HistoryComboInfo
        {
            internal int Size;
            internal HistoryComboRect Item, Button;
            internal uint ButtonState;
            internal IntPtr Combo, ItemHandle, List;
        }
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetComboBoxInfo(IntPtr hwnd, ref HistoryComboInfo info);

        private bool _fittingHistoryToolbarWidths;

        // Keep the closed native combo and dropdown wide enough for the
        // longest translated option; the toolbar wraps naturally on narrow windows.
        private void FitHistoryToolbarWidths()
        {
            if (_fittingHistoryToolbarWidths || _historyToolbar == null || _historyToolbar.IsDisposed) return;
            _fittingHistoryToolbarWidths = true;
            _historyToolbar.SuspendLayout();
            try
            {
                foreach (var combo in new[] { _cboSort, _cboOrder })
                {
                    if (combo == null || combo.IsDisposed || combo.Items.Count == 0) continue;
                    var frame = combo.Parent as SettingsFieldFrame ?? combo.Parent?.Parent as SettingsFieldFrame;
                    var host = (Control)frame ?? combo;
                    int widest = 0;
                    var flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                    // Native device context supplies the actual per-monitor font
                    // metrics; a prewarmed shell may not have an HWND yet.
                    using (var graphics = combo.IsHandleCreated ? combo.CreateGraphics() : null)
                    {
                        foreach (var item in combo.Items)
                        {
                            string text = combo.GetItemText(item);
                            int measured = graphics == null
                                ? TextRenderer.MeasureText(text, combo.Font, Size.Empty, flags).Width
                                : TextRenderer.MeasureText(graphics, text, combo.Font, Size.Empty, flags).Width;
                            widest = Math.Max(widest, measured);
                        }
                    }
                    int dpi = Math.Max(96, host.DeviceDpi);
                    Func<int, int> px = value => Math.Max(1, (int)Math.Ceiling(value * dpi / 96d));
                    // Match DrawComboItem: default text padding, a four-pixel
                    // inset on each side, and native edit rectangle (not full
                    // combo width). The native chrome also includes the wrapper.
                    int chrome = px(26);
                    if (combo.IsHandleCreated)
                    {
                        var info = new HistoryComboInfo { Size = Marshal.SizeOf(typeof(HistoryComboInfo)) };
                        if (GetComboBoxInfo(combo.Handle, ref info))
                        {
                            int itemWidth = info.Item.Right - info.Item.Left;
                            if (itemWidth > 0) chrome = Math.Max(chrome, host.Width - itemWidth);
                        }
                    }
                    int desired = widest + chrome + 2 * px(4) + px(8); // extra breathing room
                    int available = _historyToolbar.ClientSize.Width - _historyToolbar.Padding.Horizontal - host.Margin.Horizontal;
                    int width = available > 0 ? Math.Min(desired, available) : desired;
                    if (frame != null) frame.SetContentWidth(width);
                    else if (combo.Width != width) combo.Width = width;
                    int popupWidth = Math.Max(combo.Width, desired);
                    if (combo.DropDownWidth != popupWidth) combo.DropDownWidth = popupWidth;
                }
            }
            finally
            {
                _historyToolbar.ResumeLayout(true);
                _fittingHistoryToolbarWidths = false;
            }
        }

        private void UpdateHistoryToolbarTexts()
        {
            if (_historyToolbar == null) return;
            bool oldLoading = _loadingUi;
            _loadingUi = true;
            try
            {

            // 検索プレースホルダー
            var placeholder = SR.T("History.Detail.Search", "Search files or OCR");
            SetCueBanner(_txtSearch, placeholder, showWhenFocused: true);

            // ソートキー（順番は固定、表示だけ差し替え）
            var itemsSort = new[]
            {
                SR.T("History.Toolbar.SortByDate",   "Captured Time"),
                SR.T("History.Toolbar.SortByName",   "File Name"),
                SR.T("History.Toolbar.SortByWidth",  "Width"),
                SR.T("History.Toolbar.SortByHeight", "Height")
            };
            if (_cboSort != null)
            {
                int keep = _cboSort.SelectedIndex;
                _cboSort.BeginUpdate();
                _cboSort.Items.Clear();
                _cboSort.Items.AddRange(itemsSort);
                _cboSort.EndUpdate();
                _cboSort.SelectedIndex = (keep >= 0 && keep < _cboSort.Items.Count) ? keep : 0;
            }

            // 昇順/降順
            if (_cboOrder != null)
            {
                int keep = _cboOrder.SelectedIndex;
                _cboOrder.BeginUpdate();
                _cboOrder.Items.Clear();
                _cboOrder.Items.AddRange(new object[] {
                    SR.T("History.Toolbar.OrderDesc", "Descending"),
                    SR.T("History.Toolbar.OrderAsc",  "Ascending")
                });
                _cboOrder.EndUpdate();
                _cboOrder.SelectedIndex = (keep == 0 || keep == 1) ? keep : 0;
            }

            if (_btnClearHistory != null)
                _btnClearHistory.Text = SR.T("History.Toolbar.Clear", "Clear search");

            if (_btnDelete != null)
                _btnDelete.Text = SR.T("History.Toolbar.DeleteSelected", "Delete Selected");
            UpdateHistoryViewButtons();
            FitHistoryToolbarWidths();
            }
            finally { _loadingUi = oldLoading; }
        }

        private int _historyHotIndex = -1;

        private void LvHistory_MouseMove(object sender, MouseEventArgs e)
        {
            var it = _lvHistory.GetItemAt(e.X, e.Y);
            int idx = (it != null) ? it.Index : -1;
            if (idx != _historyHotIndex)
            {
                int previous = _historyHotIndex;
                _historyHotIndex = idx;
                if (previous >= 0 && previous < _lvHistory.Items.Count) _lvHistory.Invalidate(_lvHistory.Items[previous].Bounds);
                if (idx >= 0 && idx < _lvHistory.Items.Count) _lvHistory.Invalidate(_lvHistory.Items[idx].Bounds);
            }
        }

        private void LvHistory_MouseUp(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _lvHistory == null) return;

            var item = _lvHistory.GetItemAt(e.X, e.Y);
            if (item == null) return;
            var he = item.Tag as HistoryEntry;
            if (he == null) return;

            if (!_historyGridMode)
            {
                if (GetHistoryListMenuRect(item.Bounds).Contains(e.Location))
                {
                    if (!item.Selected) { item.Selected = true; item.Focused = true; }
                    _ctxHistory?.Show(_lvHistory, e.Location);
                }
                return;
            }
            var cardRect = GetHistoryCardRect(item.Bounds);
            if (GetHistoryOpenButtonRect(cardRect).Contains(e.Location))
            {
                OpenHistoryEntry(he);
                return;
            }

            if (GetHistoryCopyButtonRect(cardRect).Contains(e.Location))
            {
                CopyImageEntry(he);
            }
        }

        private void LvHistory_DrawItem(object sender, DrawListViewItemEventArgs e)
        {
            if (!_historyGridMode) { DrawHistoryListRow(e); return; }
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;

            Rectangle r = e.Bounds;
            int gap = 10;
            bool selected = e.Item.Selected;
            bool hot = !selected && e.ItemIndex == _historyHotIndex;

            using (var backBrush = new SolidBrush(_lvHistory.BackColor))
                e.Graphics.FillRectangle(backBrush, r);

            var cardRect = GetHistoryCardRect(r);
            int radius = 12;

            using (var shadowPath = CreateRoundRect(new Rectangle(cardRect.X, cardRect.Y + 1, cardRect.Width, cardRect.Height), radius))
            using (var shadowBrush = new SolidBrush(SystemInformation.HighContrast ? Color.Transparent : Color.FromArgb(selected ? 22 : 14, 36, 52, 71)))
            using (var cardPath = CreateRoundRect(cardRect, radius))
            using (var cardBrush = new SolidBrush(selected ? _historyCardSelectedColor : _historyCardBackColor))
            using (var borderPen = new Pen(selected ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.FromArgb(78, 135, 241)) : (hot ? _historyCardHoverBorderColor : _historyCardBorderColor)))
            {
                e.Graphics.FillPath(shadowBrush, shadowPath);
                e.Graphics.FillPath(cardBrush, cardPath);
                e.Graphics.DrawPath(borderPen, cardPath);
            }

            var thumbRect = new Rectangle(cardRect.Left + 10, cardRect.Top + 10, THUMB_W, THUMB_H);
            using (var thumbPath = CreateRoundRect(thumbRect, 6))
            {
                var clipState = e.Graphics.Save();
                try
                {
                    e.Graphics.SetClip(thumbPath, System.Drawing.Drawing2D.CombineMode.Intersect);
                    DrawHistoryThumbnail(e.Graphics, e.Item, thumbRect);
                }
                finally { e.Graphics.Restore(clipState); }

                using (var thumbPen = new Pen(SystemInformation.HighContrast ? (selected ? SystemColors.HighlightText : SystemColors.WindowText) : selected ? Color.FromArgb(140, 189, 255) : Color.FromArgb(220, 227, 235)))
                    e.Graphics.DrawPath(thumbPen, thumbPath);
            }

            int textX = thumbRect.Right + gap;
            int textW = cardRect.Right - textX - 10;
            int y = cardRect.Top + 11;

            Color cMain = selected ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White) : ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(27, 34, 44), SettingsPalette.Text);
            Color cSub = selected ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.FromArgb(219, 229, 245)) : _historyMutedTextColor;
            Color cMetaFill = selected ? (SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(54, 122, 239)) : _historyMetaFillColor;
            Color cMetaText = selected ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White) : _historyMetaTextColor;

            var he = e.Item.Tag as HistoryEntry;
            string date = (he != null) ? he.LoadedAt.ToString("yyyy/MM/dd HH:mm") : string.Empty;
            string res = (he != null) ? (he.Resolution.Width + "×" + he.Resolution.Height) : string.Empty;

            using (var fDate = UiFont.Create(9f, FontStyle.Bold))
            using (var f = UiFont.Create(8.5f))
            {
                var rDate = new Rectangle(textX, y, textW, 20);
                TextRenderer.DrawText(e.Graphics, date, fDate, rDate, cMain, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                y += rDate.Height + 4;

                if (!string.IsNullOrEmpty(res))
                {
                    var badgeSize = TextRenderer.MeasureText(e.Graphics, res, f, new Size(textW, 18), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                    var badgeRect = new Rectangle(textX, y, Math.Min(textW, badgeSize.Width + 16), 20);
                    DrawBadge(e.Graphics, badgeRect, res, f, cMetaFill, cMetaText);
                    y += badgeRect.Height + 6;
                }


            }

            if (hot)
            {
                DrawActionButton(e.Graphics, GetHistoryOpenButtonRect(cardRect), SR.T("History.Action.Open", "Open"), selected);
                DrawActionButton(e.Graphics, GetHistoryCopyButtonRect(cardRect), SR.T("Text.Copy", "Copy"), selected);
            }

            if (e.Item.Focused)
            {
                var focusRect = Rectangle.Inflate(cardRect, -3, -3);
                ControlPaint.DrawFocusRectangle(
                    e.Graphics,
                    focusRect,
                    selected ? SystemColors.HighlightText : SettingsPalette.Text,
                    selected ? _historyCardSelectedColor : _historyCardBackColor
                );
            }
        }

        private Rectangle GetHistoryCardRect(Rectangle bounds)
        {
            return Rectangle.Inflate(bounds, -6, -6);
        }

        private Rectangle GetHistoryOpenButtonRect(Rectangle cardRect)
        {
            return new Rectangle(cardRect.Right - 104, cardRect.Bottom - 28, 44, 20);
        }

        private Rectangle GetHistoryCopyButtonRect(Rectangle cardRect)
        {
            return new Rectangle(cardRect.Right - 54, cardRect.Bottom - 28, 44, 20);
        }

        private void DrawActionButton(Graphics g, Rectangle rect, string text, bool selected)
        {
            Color fill = selected ? (SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(61, 126, 239)) : _historyActionFillColor;
            Color border = selected ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.FromArgb(142, 189, 255)) : _historyActionBorderColor;
            Color fore = selected ? (SystemInformation.HighContrast ? SystemColors.HighlightText : Color.White) : ThemeColors.Choose(SystemColors.WindowText, Color.FromArgb(57, 72, 89), SettingsPalette.Text);

            using (var path = CreateRoundRect(rect, 6))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border))
            using (var font = UiFont.Create(8f))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
                TextRenderer.DrawText(g, text, font, rect, fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private static System.Drawing.Drawing2D.GraphicsPath CreateRoundRect(Rectangle rect, int radius)
        {
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            int diameter = radius * 2;
            var arc = new Rectangle(rect.Location, new Size(diameter, diameter));

            path.AddArc(arc, 180, 90);
            arc.X = rect.Right - diameter;
            path.AddArc(arc, 270, 90);
            arc.Y = rect.Bottom - diameter;
            path.AddArc(arc, 0, 90);
            arc.X = rect.Left;
            path.AddArc(arc, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void DrawBadge(Graphics g, Rectangle rect, string text, Font font, Color fill, Color fore)
        {
            using (var path = CreateRoundRect(rect, Math.Min(7, rect.Height / 2)))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
            }

            TextRenderer.DrawText(
                g,
                text,
                font,
                rect,
                fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static void DrawMultilineEllipsis(Graphics g, string text, Font font, Rectangle rect, Color color, int maxLines)
        {
            if (string.IsNullOrEmpty(text)) return;

            StringFormat sf = new StringFormat();
            try
            {
                // 文字詰めの見た目を整えたい場合は GenericTypographic でもOK
                sf.Trimming = StringTrimming.EllipsisWord;
                sf.FormatFlags |= StringFormatFlags.LineLimit;

                int lineH = (int)Math.Ceiling(font.GetHeight(g));
                int h = Math.Min(rect.Height, lineH * Math.Max(1, maxLines));
                Rectangle r = new Rectangle(rect.X, rect.Y, rect.Width, h);

                using (var br = new SolidBrush(color))
                {
                    g.DrawString(text, font, br, r, sf);
                }
            }
            finally { sf.Dispose(); }
        }



        private void StartLazyThumbLoad()
        {
            if (!CanPresentHistory || _thumbLoadingActive || _lvHistory == null || _imgThumbs == null) return;
            RefillThumbQueueFromListView();
            if (_thumbQueue.Count == 0) return;
            _thumbLoadingActive = true;
            StartThumbTimer();
        }

        private void StartThumbTimer()
        {
            if (_historyPreviewClosed || IsDisposed || Disposing) return;
            if (_thumbTimer == null)
            {
                _thumbTimer = new System.Windows.Forms.Timer { Interval = 20 };
                _thumbTimer.Tick += OnAppIdle_GenerateThumbs;
            }
            _thumbTimer.Start();
        }

        public static string GetStableKey(HistoryEntry he) =>
            (he.Path ?? "clipboard")
            + "|" + he.LoadedAt.Ticks.ToString()
            + "|" + he.Resolution.Width + "x" + he.Resolution.Height;

        private void StopLazyThumbLoad()
        {
            _thumbLoadingActive = false;
            _thumbGeneration++;
            _thumbDecodeCancellation?.Cancel();
            _thumbQueue?.Clear();
            // If a decode is still in flight, keep polling only for disposal.
            // No new work or painting can occur while the page is hidden.
            if (_thumbDecodeTask == null) _thumbTimer?.Stop();
        }

        private void RefillThumbQueueFromListView()
        {
            var needs = new List<HistoryEntry>(_lvHistory.Items.Count);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (ListViewItem it in _lvHistory.Items)
                if (it.Tag is HistoryEntry he && !IsUsableImage(he.Thumb))
                {
                    string key = GetStableKey(he);
                    if (!_historyThumbCache.ContainsKey(key) && !_historyThumbFailedKeys.Contains(key) && keys.Add(key)) needs.Add(he);
                }
            _thumbQueue = new Queue<HistoryEntry>(needs);
        }

        // A WinForms Timer always runs on the owning UI thread. Do not rely
        // on the ambient SynchronizationContext: host/probe message loops can
        // have only the base context, which resumes await on a pool thread.
        // The worker never touches controls or any mutable cache state.
        private void OnAppIdle_GenerateThumbs(object sender, EventArgs e)
        {
            if (InvokeRequired) return;
            if (_thumbDecodeBusy && _thumbDecodeTask != null)
            {
                if (!_thumbDecodeTask.IsCompleted) return;
                var task = _thumbDecodeTask;
                var cancellation = _thumbDecodeCancellation;
                Bitmap frame = null;
                try
                {
                    frame = task.GetAwaiter().GetResult(); // already complete, no UI waiting
                    if (_thumbDecodeGeneration == _thumbGeneration && _thumbLoadingActive &&
                        CanPresentHistory && _lvHistory != null && !_lvHistory.IsDisposed)
                    {
                        if (frame != null && AssignThumbToCurrentItem(_thumbDecodeKey, frame))
                            frame = null; // transfer ownership to the UI cache
                        else if (frame == null && cancellation != null && !cancellation.IsCancellationRequested &&
                            !_historyThumbCache.ContainsKey(_thumbDecodeKey))
                            MarkHistoryThumbnailUnavailable(_thumbDecodeKey);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Debug("History thumbnail decode failed: " + ex.Message, "History"); }
                finally
                {
                    frame?.Dispose();
                    _thumbDecodeTask = null;
                    _thumbDecodeCancellation = null;
                    _thumbDecodeKey = null;
                    _thumbDecodeBusy = false;
                    cancellation?.Dispose();
                }
            }
            if (!CanPresentHistory || !_thumbLoadingActive || _thumbQueue == null || _thumbQueue.Count == 0)
            {
                StopLazyThumbLoad();
                return;
            }
            if (_historyPreviewBusy || _historyPendingKey != null) return;
            var entry = _thumbQueue.Dequeue();
            _thumbDecodeKey = GetStableKey(entry);
            string path = entry.Path;
            _thumbDecodeGeneration = _thumbGeneration;
            var tokenSource = new CancellationTokenSource();
            _thumbDecodeCancellation = tokenSource;
            _thumbDecodeBusy = true;
            _thumbDecodeTask = Task.Run(() => DecodeHistoryThumbnail(path, tokenSource.Token));
        }

        private void DisposeThumbPipeline()
        {
            StopLazyThumbLoad();
            if (_thumbTimer != null)
            {
                _thumbTimer.Tick -= OnAppIdle_GenerateThumbs;
                _thumbTimer.Dispose();
                _thumbTimer = null;
            }
            // Form disposal must not block on GDI+ or leave a decoded frame
            // stranded in a task when the message pump disappears.
            var task = _thumbDecodeTask;
            var cancellation = _thumbDecodeCancellation;
            _thumbDecodeTask = null;
            _thumbDecodeCancellation = null;
            _thumbDecodeBusy = false;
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

        private static Bitmap DecodeHistoryThumbnail(string path, CancellationToken cancellation)
        {
            using (var source = HistoryPreviewLoader.LoadThumbnail(path, THUMB_W, THUMB_H, cancellation))
            {
                if (source.Status != HistoryPreviewStatus.Ready || source.Frame == null) return null;
                cancellation.ThrowIfCancellationRequested();
                return RenderThumb(source.Frame, THUMB_W, THUMB_H);
            }
        }

        private static Bitmap LoadBitmapNoLock(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var img = Image.FromStream(fs, useEmbeddedColorManagement: false, validateImageData: false))
                return new Bitmap(img);
        }


        private static Bitmap RenderThumb(Image src, int w, int h)
        {
            float sx = (float)w / src.Width;
            float sy = (float)h / src.Height;
            float s = Math.Min(sx, sy);
            int rw = Math.Max(1, (int)(src.Width * s));
            int rh = Math.Max(1, (int)(src.Height * s));

            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                int dx = (w - rw) / 2, dy = (h - rh) / 2;
                g.DrawImage(src, new Rectangle(dx, dy, rw, rh));
                using (var pen = new Pen(Color.Silver))
                    g.DrawRectangle(pen, 0, 0, w - 1, h - 1);
            }
            return bmp;
        }


        private void DrawHistoryThumbnail(Graphics g, ListViewItem item, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            bool unavailable = false;
            if (item?.Tag is HistoryEntry entry)
            {
                string key = GetStableKey(entry);
                if (_historyThumbCache.TryGetValue(key, out var image))
                {
                    g.DrawImage(image, bounds);
                    return;
                }
                unavailable = _historyThumbFailedKeys.Contains(key);
            }

            // Draw the two placeholder states with the current theme. A cached
            // raster made under a prior theme would leave a stale light/dark tile.
            // The background and glyph have contrast even while a decode is pending.
            using (var brush = new SolidBrush(SettingsPalette.Canvas))
                g.FillRectangle(brush, bounds);
            var foreground = ThemeColors.Choose(SystemColors.WindowText,
                Color.FromArgb(102, 112, 133), Color.FromArgb(177, 184, 194));
            int size = Math.Min(HistoryPx(24), Math.Min(bounds.Width, bounds.Height) - 2);
            if (size > 0)
                UiIcon.Draw(g, bounds, unavailable ? UiIconKind.ImageMissing : UiIconKind.Image, foreground, size);
        }

        private string GetHistoryItemToolTip(HistoryEntry entry)
        {
            var tip = entry.Path ?? "(clipboard)";
            if (!string.IsNullOrEmpty(entry.Description)) tip += Environment.NewLine + entry.Description;
            if (_historyThumbFailedKeys.Contains(GetStableKey(entry))) tip += Environment.NewLine + SR.T("History.Thumb.Placeholder", "No preview");
            return tip;
        }

        private void RefreshHistoryItemToolTips()
        {
            if (_lvHistory == null || _lvHistory.IsDisposed) return;
            foreach (ListViewItem item in _lvHistory.Items)
                if (item.Tag is HistoryEntry entry) item.ToolTipText = GetHistoryItemToolTip(entry);
        }

        private void MarkHistoryThumbnailUnavailable(string key)
        {
            if (!_historyThumbFailedKeys.Add(key)) return;
            foreach (ListViewItem item in _lvHistory.Items)
                if (item.Tag is HistoryEntry entry && GetStableKey(entry) == key)
                {
                    item.ToolTipText = GetHistoryItemToolTip(entry);
                    _lvHistory.Invalidate(item.Bounds);
                }
        }

        private bool AssignThumbToCurrentItem(string key, Bitmap bmp)
        {
            if (_historyThumbCache.ContainsKey(key)) return false;
            var matches = _lvHistory.Items.Cast<ListViewItem>()
                .Where(it => it.Tag is HistoryEntry entry && GetStableKey(entry) == key).ToArray();
            if (matches.Length == 0) return false;
            // Owner-draw only: no native ImageList.Add / LV_ITEM.ImageKey change,
            // which previously triggered list-wide relayout and image handle churn.
            _historyThumbCache.Add(key, bmp);
            _historyThumbFailedKeys.Remove(key);
            foreach (var item in matches)
                try { item.ToolTipText = GetHistoryItemToolTip((HistoryEntry)item.Tag); _lvHistory.Invalidate(item.Bounds); } catch (InvalidOperationException) { }
            return true;
        }

        private bool _historyRefreshPending;
        private bool _historySnapshotStale;

        internal void SetupHistoryTabIfNeededAndShow(IEnumerable<HistoryEntry> entries)
        {
            _allHistory = entries == null ? new List<HistoryEntry>() : new List<HistoryEntry>(entries);
            _historyRefreshPending = true;
            _historySnapshotStale = false;
            // MainApplication also supplies a snapshot when preferences opens.
            // Keep it ready without constructing or redrawing the hidden tab.
            if (CanPresentHistory && _historyUiInitialized && _historyActivated)
                ShowPendingHistory();
        }

        private void ShowPendingHistory()
        {
            if (!CanPresentHistory) return;
            EnsureHistoryTabUi();
            if (_historySnapshotStale)
            {
                _allHistory = HistoryBridge.GetSnapshot()?.ToList() ?? new List<HistoryEntry>();
                _historySnapshotStale = false;
                _historyRefreshPending = true;
            }
            if (_historyRefreshPending)
            {
                ApplyFilterAndSort();
                // OCR typically changes only Description. Replacing every
                // native row would reset selection/scroll and can re-enter
                // ListView while its items are still being committed.
                if (!TryRefreshUnchangedHistoryRows()) RebuildListView(_viewHistory);
                UpdateHistoryEmptyState();
                _historyRefreshPending = false;
            }
            StartLazyThumbLoad();
            UpdateHistoryDetailSelection();
        }

        private static string BuildHistorySearchCorpus(HistoryEntry he)
        {
            if (he == null) return string.Empty;

            var parts = new[]
            {
                Path.GetFileName(he.Path ?? string.Empty) ?? string.Empty,
                he.Path ?? string.Empty,
                he.Description ?? string.Empty,
                he.LoadedAt.ToString("yyyy/MM/dd HH:mm:ss"),
                he.LoadedAt.ToString("yyyyMMdd HHmmss"),
                he.Resolution.Width + "x" + he.Resolution.Height,
                he.Resolution.Width + "×" + he.Resolution.Height,
            };

            return HistorySearchIndex.NormalizeHistorySearchText(string.Join(" ", parts));
        }

        private void ApplyFilterAndSort()
        {
            string q = (_txtSearch != null ? _txtSearch.Text : null);
            q = string.IsNullOrWhiteSpace(q) ? "" : q.Trim();

            IEnumerable<HistoryEntry> filtered = _allHistory;

            var tokens = HistorySearchIndex.TokenizeHistorySearchQuery(q);
            if (tokens.Count > 0)
                filtered = filtered.Where(he => HistorySearchIndex.Matches(
                    _historySearchIndex.Corpus(GetStableKey(he), he.Description, () => BuildHistorySearchCorpus(he)), tokens));

            IEnumerable<HistoryEntry> sorted;
            switch (_sortKey)
            {
                case SortKey.FileName:
                    sorted = _sortAsc
                        ? filtered.OrderBy(he => Path.GetFileName(he.Path ?? ""), StringComparer.OrdinalIgnoreCase)
                        : filtered.OrderByDescending(he => Path.GetFileName(he.Path ?? ""), StringComparer.OrdinalIgnoreCase);
                    break;
                case SortKey.Width:
                    sorted = _sortAsc
                        ? filtered.OrderBy(he => he.Resolution.Width)
                        : filtered.OrderByDescending(he => he.Resolution.Width);
                    break;
                case SortKey.Height:
                    sorted = _sortAsc
                        ? filtered.OrderBy(he => he.Resolution.Height)
                        : filtered.OrderByDescending(he => he.Resolution.Height);
                    break;
                default: // LoadedAt
                    sorted = _sortAsc
                        ? filtered.OrderBy(he => he.LoadedAt)
                        : filtered.OrderByDescending(he => he.LoadedAt);
                    break;
            }

            _viewHistory = sorted.ToList();
        }



        private void ApplyFilterAndRefresh()
        {
            if (_loadingUi) return;
            if (!CanPresentHistory) { _historyRefreshPending = true; return; }
            ApplyFilterAndSort();
            RebuildListView(_viewHistory);
            StartLazyThumbLoad();
            UpdateHistoryEmptyState();
        }

        internal void RefreshAllHistory(IEnumerable<HistoryEntry> fresh)
        {
            SetupHistoryTabIfNeededAndShow(fresh);
        }

        private void ApplySortAndRefresh()
        {
            if (_loadingUi) return;
            if (!CanPresentHistory) { _historyRefreshPending = true; return; }
            ApplyFilterAndSort();
            RebuildListView(_viewHistory);
            StartLazyThumbLoad();
            UpdateHistoryEmptyState();
        }
        private void CacheBorrowedHistoryThumb(string key, Image img)
        {
            if (_historyThumbCache.ContainsKey(key) || !IsUsableImage(img)) return;
            Bitmap copy = null;
            try
            {
                // HistoryEntry owns the original thumbnail. Cache our own
                // bounded copy, never dispose or share the borrowed image.
                copy = RenderThumb(img, THUMB_W, THUMB_H);
                _historyThumbCache.Add(key, copy);
                _historyThumbFailedKeys.Remove(key);
                copy = null;
            }
            catch { /* shared placeholder remains visible */ }
            finally { copy?.Dispose(); }
        }

        private bool TryRefreshUnchangedHistoryRows()
        {
            if (_historyRebuilding || _lvHistory == null || _lvHistory.IsDisposed ||
                _lvHistory.Items.Count != _viewHistory.Count) return false;
            for (int i = 0; i < _viewHistory.Count; i++)
            {
                var item = _lvHistory.Items[i];
                var entry = _viewHistory[i];
                if (item == null || !ReferenceEquals(item.Tag, entry) ||
                    item.Text != (Path.GetFileName(entry.Path) ?? "(clipboard)") ||
                    item.SubItems.Count < 3 ||
                    item.SubItems[1].Text != entry.LoadedAt.ToString("yyyy/MM/dd HH:mm") ||
                    item.SubItems[2].Text != entry.Resolution.Width + "×" + entry.Resolution.Height)
                    return false;
            }

            var liveKeys = new HashSet<string>(_allHistory.Select(GetStableKey), StringComparer.Ordinal);
            _historySearchIndex.Prune(liveKeys);
            PruneThumbImages(liveKeys);
            foreach (ListViewItem item in _lvHistory.Items)
            {
                var entry = (HistoryEntry)item.Tag;
                var tip = GetHistoryItemToolTip(entry);
                if (item.ToolTipText != tip) item.ToolTipText = tip;
            }
            return true;
        }

        private void RebuildListView(IEnumerable<HistoryEntry> entries)
        {
            // Invalidate queued/in-flight work before replacing the native rows.
            StopLazyThumbLoad();
            var selectedBefore = new HashSet<string>(GetSelectedEntries().Select(GetStableKey), StringComparer.Ordinal);
            // Filtering is a view: retain cached thumbnails for the bounded underlying history.
            var liveKeys = new HashSet<string>(_allHistory.Select(GetStableKey), StringComparer.Ordinal);
            _historySearchIndex.Prune(liveKeys);
            var items = new List<ListViewItem>();
            var groups = new Dictionary<DateTime, ListViewGroup>();
            var orderedGroups = new List<ListViewGroup>();
            bool groupByDay = !_historyGridMode && _sortKey == SortKey.LoadedAt;
            foreach (var he in entries)
            {
                string key = GetStableKey(he);
                liveKeys.Add(key);
                if (!_historyThumbCache.ContainsKey(key) && IsUsableImage(he.Thumb))
                    CacheBorrowedHistoryThumb(key, he.Thumb);
                string name = Path.GetFileName(he.Path) ?? "(clipboard)";
                var item = new ListViewItem(name) { Tag = he, ImageKey = "__placeholder__" };
                item.SubItems.Add(he.LoadedAt.ToString("yyyy/MM/dd HH:mm"));
                item.SubItems.Add(he.Resolution.Width + "×" + he.Resolution.Height);
                item.ToolTipText = GetHistoryItemToolTip(he);
                if (groupByDay)
                {
                    DateTime day = he.LoadedAt.Date;
                    if (!groups.TryGetValue(day, out var group))
                    {
                        group = new ListViewGroup(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), FormatHistoryGroup(day));
                        groups.Add(day, group); orderedGroups.Add(group);
                    }
                    item.Group = group;
                }
                items.Add(item);
            }
            _historyRebuilding = true;
            try
            {
                _lvHistory.BeginUpdate();
                try
                {
                    _lvHistory.Items.Clear();
                    _lvHistory.Groups.Clear();
                    _lvHistory.ShowGroups = groupByDay;
                    if (groupByDay) _lvHistory.Groups.AddRange(orderedGroups.ToArray());
                    _lvHistory.Items.AddRange(items.ToArray());
                }
                finally { _lvHistory.EndUpdate(); }

                // WinForms may delay AddRange's native insertion until EndUpdate.
                // Restore selection and query SelectedItems only after committing.
                RefreshHistoryGroupHeaders();
                PruneThumbImages(liveKeys);
                foreach (var item in items)
                    if (selectedBefore.Contains(GetStableKey((HistoryEntry)item.Tag))) item.Selected = true;
                if (_lvHistory.SelectedItems.Count == 0 && items.Count > 0 && !_historyGridMode)
                    items[0].Selected = true;
                if (_lvHistory.SelectedItems.Count > 0)
                {
                    var first = _lvHistory.SelectedItems[0];
                    first.Focused = true;
                    first.EnsureVisible();
                }
            }
            finally { _historyRebuilding = false; }
            UpdateHistoryDetailSelection();
        }

        private void PruneThumbImages(HashSet<string> liveKeys)
        {
            _historyThumbFailedKeys.RemoveWhere(key => liveKeys == null || !liveKeys.Contains(key));
            foreach (var key in _historyThumbCache.Keys.Where(k => liveKeys == null || !liveKeys.Contains(k)).ToArray())
            {
                _historyThumbCache[key].Dispose();
                _historyThumbCache.Remove(key);
            }
        }

        private void DisposeHistoryTabResources()
        {
            // The history menu is created independently of the controls'
            // component container. Its native menu/event state can keep the
            // entire closed preferences window alive unless explicitly retired.
            var historyMenu = _ctxHistory;
            _ctxHistory = null;
            if (_lvHistory != null && !_lvHistory.IsDisposed)
            {
                _lvHistory.HandleCreated -= LvHistory_HandleCreated_AttachCtx;
                if (ReferenceEquals(_lvHistory.ContextMenuStrip, historyMenu))
                    _lvHistory.ContextMenuStrip = null;
            }
            historyMenu?.Dispose();

            DisposeHistoryDetail();
            _historySearchIndex.Clear();
            DisposeThumbPipeline();
            PruneThumbImages(null);

            if (_subscribedToHistory && _historyChangedHandler != null)
            {
                try { Kiritori.Services.History.HistoryBridge.HistoryChanged -= _historyChangedHandler; } catch { }
                _historyChangedHandler = null;
                _subscribedToHistory = false;
            }

            if (_historyCultureChangedHandler != null)
            {
                try { SR.CultureChanged -= _historyCultureChangedHandler; } catch { }
                _historyCultureChangedHandler = null;
            }

            _thumbQueue?.Clear();
            _thumbQueue = null;
            _allHistory.Clear();
            _viewHistory.Clear();

            if (_imgThumbs != null)
            {
                try { _imgThumbs.Images.Clear(); } catch { }
                try { _imgThumbs.Dispose(); } catch { }
                _imgThumbs = null;
            }

            if (_placeholder != null)
            {
                try { _placeholder.Dispose(); } catch { }
                _placeholder = null;
            }
        }

        private static string GetHistoryFileToRecycle(HistoryEntry entry, HashSet<string> retainedPaths)
        {
            if (MainApplication.TryGetOwnedHistoryImagePath(entry.Path, entry.Method, out var path)
                && !retainedPaths.Contains(path) && File.Exists(path))
                return path;

            return null;
        }

        private void DeleteSelected()
        {
            Log.Debug("History: DeleteSelected invoked", "History");
            if (_lvHistory.SelectedItems.Count == 0) return;

            var list = _lvHistory.SelectedItems
                .Cast<ListViewItem>()
                .Select(it => it.Tag as HistoryEntry)
                .Where(he => he != null)
                .ToList();
            if (list.Count == 0) return;

            var names = list
                .Take(5)
                .Select(he => System.IO.Path.GetFileName(he.Path) ?? "(clipboard)");
            var selected = new HashSet<HistoryEntry>(list);
            var retainedPaths = new HashSet<string>(_allHistory.Where(he => !selected.Contains(he))
                .Select(he => MainApplication.NormalizeHistoryPath(he.Path)), StringComparer.OrdinalIgnoreCase);
            ResolveMain()?.AddUnresolvedHistoryPaths(retainedPaths);
            var selectedPaths = list.Select(he => GetHistoryFileToRecycle(he, retainedPaths)).ToList();
            var filesToRecycle = selectedPaths.Where(path => path != null)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            int historyOnlyCount = selectedPaths.Count(path => path == null);

            var title = SR.T("History.Dialog.DeleteTitle", "Delete History");
            string msg;
            if (list.Count <= 5)
            {
                // e.g. "Delete these 3 item(s)?"
                msg = SR.F("History.Dialog.DeleteConfirmFew",
                        "Delete these {0} item(s)?", list.Count)
                    + "\n\n- " + string.Join("\n- ", names);
            }
            else
            {
                // e.g. "Delete the selected 12 item(s)?"
                msg = SR.F("History.Dialog.DeleteConfirmMany",
                        "Delete the selected {0} item(s)?", list.Count);
            }
            if (filesToRecycle.Count > 0)
            {
                msg += "\n\n" + SR.F("History.Dialog.DeleteFilesWarning",
                    "{0} stored history image(s) will be moved to the Recycle Bin.", filesToRecycle.Count);
            }
            if (historyOnlyCount > 0)
            {
                msg += "\n" + SR.F("History.Dialog.DeleteHistoryOnlyNotice",
                    "{0} item(s) will only be removed from history.", historyOnlyCount);
            }

            if (MessageBox.Show(this, msg, title,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            try
            {
                Log.Debug("Pref->RequestDelete: " + string.Join(", ",
                    list.Select(h => (h.Path ?? "clipboard") + "|" + h.LoadedAt.Ticks + "|" + h.Resolution.Width + "x" + h.Resolution.Height)), "History");
                var failedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // The confirmation dialog can pump messages. Re-evaluate current
                // references and the owned-file boundary before each recycle.
                var liveRetainedPaths = new HashSet<string>(HistoryBridge.GetSnapshot()
                    .Where(entry => !selected.Contains(entry))
                    .Select(entry => MainApplication.NormalizeHistoryPath(entry.Path)), StringComparer.OrdinalIgnoreCase);
                ResolveMain()?.AddUnresolvedHistoryPaths(liveRetainedPaths);
                foreach (var path in filesToRecycle)
                {
                    try
                    {
                        if (liveRetainedPaths.Contains(path)) continue;
                        var matchingEntry = list.FirstOrDefault(entry =>
                            string.Equals(MainApplication.NormalizeHistoryPath(entry.Path), path, StringComparison.OrdinalIgnoreCase));
                        if (matchingEntry == null || !MainApplication.TryGetOwnedHistoryImagePath(matchingEntry.Path, matchingEntry.Method, out var verified)
                            || !string.Equals(verified, path, StringComparison.OrdinalIgnoreCase))
                        {
                            failedPaths.Add(path);
                            continue;
                        }
                        FileSystem.DeleteFile(
                            path,
                            UIOption.OnlyErrorDialogs,
                            RecycleOption.SendToRecycleBin);
                        if (File.Exists(path)) failedPaths.Add(path);
                        else Log.Debug($"History: Recycled stored image '{path}'", "History");
                    }
                    catch
                    {
                        failedPaths.Add(path);
                        Log.Debug($"History: Failed to recycle stored image '{path}'", "History");
                    }
                }


                // Keep failed file removals in the authoritative index and visible list.
                if (failedPaths.Count > 0)
                {
                    list = list.Where(entry => !failedPaths.Contains(MainApplication.NormalizeHistoryPath(entry.Path))).ToList();
                    selected = new HashSet<HistoryEntry>(list);
                }
                if (list.Count > 0)
                {
                    _allHistory = _allHistory.Where(h => !selected.Contains(h)).ToList();
                    ApplyFilterAndRefresh();
                    // Main raises the change once it has applied the deletion.
                    HistoryBridge.RequestDelete(list);
                }
                if (failedPaths.Count > 0)
                    MessageBox.Show(this, SR.F("History.Dialog.DeleteFilesFailed", "{0} image(s) could not be deleted. They remain in history.", failedPaths.Count),
                        title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,
                    SR.T("History.Dialog.DeleteFailed", "Failed to delete history.")
                    + "\n" + ex.Message,
                    title,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BuildHistoryContextMenu()
        {
            // ListView がまだ無ければ何もしない（後で EnsureHistoryTabUi から再呼びされる）
            if (_lvHistory == null || _lvHistory.IsDisposed) return;

            // すでに作ってあればテキストだけ更新して終了
            if (_ctxHistory != null)
            {
                UpdateHistoryContextMenuTexts(); // 多言語化ヘルパ（なければ削除可）
                // 念のため再アタッチ（ListView を作り直したケース）
                _lvHistory.ContextMenuStrip = _ctxHistory;
                return;
            }

            _ctxHistory = new ContextMenuStrip();
            UiFont.Bind(_ctxHistory, 9f);

            _miOpen       = new ToolStripMenuItem("Open");
            _miOpenFolder = new ToolStripMenuItem("Open Containing Folder");
            _miCopyPath   = new ToolStripMenuItem("Copy Path");
            _miCopyOcr    = new ToolStripMenuItem("Copy OCR Text");
            _miCopyImage  = new ToolStripMenuItem("Copy Image to Clipboard");
            _miRunOcr     = new ToolStripMenuItem("Run OCR");
            _miDelete     = new ToolStripMenuItem("Delete");

            _miOpen.Click       += (s, e) => OpenSelected();
            _miOpenFolder.Click += (s, e) => RevealInExplorerSelected();
            _miCopyPath.Click   += (s, e) => CopyPathSelected();
            _miCopyOcr.Click    += (s, e) => CopyOcrSelected();
            _miCopyImage.Click  += (s, e) => CopyImageSelected();
            _miRunOcr.Click     += async (s, e) => await RunOcrForSelectedAsync();
            var runUsing = new ToolStripMenuItem();
            var enhancedOcr = new ToolStripMenuItem();
            enhancedOcr.Click += async (_, __) => await RunOcrForSelectedCoreAsync(false, null, HistoryOcrEngine.Paddle);
            var glmOcr = new ToolStripMenuItem();
            var glmGpu = new ToolStripMenuItem();
            var glmCpu = new ToolStripMenuItem();
            glmGpu.Click += async (_, __) => await RunOcrForSelectedCoreAsync(false, null, HistoryOcrEngine.GlmGpu);
            glmCpu.Click += async (_, __) => await RunOcrForSelectedCoreAsync(false, null, HistoryOcrEngine.GlmCpu);
            glmOcr.DropDownItems.AddRange(new ToolStripItem[] { glmGpu, glmCpu });
            runUsing.DropDownItems.Add(new ToolStripMenuItem());
            runUsing.DropDownOpening += (s, e) =>
            {
                foreach (var old in runUsing.DropDownItems.Cast<ToolStripItem>().ToArray()) old.Dispose();
                runUsing.DropDownItems.Clear();
                foreach (var tag in new[] { "auto" }.Concat(WindowsOcrHelper.GetAvailableLanguageTags()))
                {
                    var item = new ToolStripMenuItem(tag == "auto"
                        ? SR.T("Nav.OcrAuto", "Auto (Windows preferred language)")
                        : WindowsOcrHelper.ToDisplay(tag));
                    item.Click += async (_, __) => await RunOcrForSelectedAsync(false, tag);
                    runUsing.DropDownItems.Add(item);
                }
            };
            _miDelete.Click     += (s, e) => DeleteSelected();

            _ctxHistory.Items.AddRange(new ToolStripItem[]
            {
                _miOpen,
                _miOpenFolder,
                new ToolStripSeparator(),
                _miCopyPath,
                _miCopyOcr,
                _miCopyImage,
                new ToolStripSeparator(),
                _miRunOcr,
                runUsing,
                enhancedOcr,
                glmOcr,
                new ToolStripSeparator(),
                _miDelete
            });

            _ctxHistory.Opening += (s, e) =>
            {
                // _lvHistory が null でないことを再確認（保険）
                if (_lvHistory == null || _lvHistory.IsDisposed) { e.Cancel = true; return; }

                var sel = GetSelectedEntries();
                bool single  = sel.Count == 1;
                bool has     = sel.Count > 0;
                bool hasPath = single && !string.IsNullOrEmpty(sel[0].Path) && File.Exists(sel[0].Path);
                bool canRunOcr = hasPath && single && !_historyOcrBusy;
                runUsing.Text = SR.T("History.Menu.RunOcrUsing", "Run OCR using...");
                runUsing.Enabled = canRunOcr;
                enhancedOcr.Text = SR.T("OcrEnhanced.Run", "Run with PaddleOCR");
                bool enhancedInstalled = EnhancedOcrModule.IsPresent;
                enhancedOcr.Available = enhancedInstalled;
                enhancedOcr.Enabled = canRunOcr && enhancedInstalled;
                glmOcr.Text = SR.T("OcrGlm.Run", "Run with GLM-OCR (preview)");
                glmGpu.Text = SR.T("OcrGlm.Gpu", "GPU (recommended)");
                glmCpu.Text = SR.T("OcrGlm.Cpu", "CPU (slow)");
                glmOcr.Available = GlmOcrModule.IsPresent;
                glmOcr.Enabled = canRunOcr && glmOcr.Available;
                _miRunOcr.Text = single && !string.IsNullOrWhiteSpace(sel[0].Description)
                    ? SR.T("History.Menu.RetryOcr", "Run OCR again")
                    : SR.T("History.Menu.RunOcr", "Run OCR");

                _miOpen.Enabled       = hasPath;
                _miOpenFolder.Enabled = hasPath;
                _miCopyPath.Enabled   = has;
                _miCopyOcr.Enabled    = has;
                _miCopyImage.Enabled  = hasPath && single;
                _miRunOcr.Enabled     = canRunOcr;
                _miDelete.Enabled     = has;
            };

            // 多言語化（SR がある場合）
            try { UpdateHistoryContextMenuTexts(); } catch { /* SR 未用意なら無視 */ }
            _lvHistory.ContextMenuStrip = _ctxHistory;

            // ListView のハンドル再作成時にもメニューが外れないように保険
            _lvHistory.HandleCreated -= LvHistory_HandleCreated_AttachCtx;
            _lvHistory.HandleCreated += LvHistory_HandleCreated_AttachCtx;
        }

        private void LvHistory_HandleCreated_AttachCtx(object sender, EventArgs e)
        {
            if (_lvHistory != null && !_lvHistory.IsDisposed && _ctxHistory != null)
                _lvHistory.ContextMenuStrip = _ctxHistory;
        }

        private void UpdateHistoryContextMenuTexts()
        {
            if (_ctxHistory == null) return;

            _miOpen.Text       = SR.T("History.Menu.Open",        "Open");
            _miOpenFolder.Text = SR.T("History.Menu.OpenFolder",  "Open Containing Folder");
            _miCopyPath.Text   = SR.T("History.Menu.CopyPath",    "Copy Path");
            _miCopyOcr.Text    = SR.T("History.Menu.CopyOcr",     "Copy OCR Text");
            _miCopyImage.Text  = SR.T("History.Menu.CopyImage",   "Copy Image to Clipboard");
            _miRunOcr.Text     = SR.T("History.Menu.RunOcr",      "Run OCR");
            _miDelete.Text     = SR.T("History.Menu.Delete",      "Delete");
        }

        private enum HistoryOcrEngine { Windows, Paddle, GlmGpu, GlmCpu }

        private Task RunOcrForSelectedAsync(bool copyToClipboard = true, string languageOverride = null)
            => RunOcrForSelectedCoreAsync(copyToClipboard, languageOverride, HistoryOcrEngine.Windows);

        private async Task RunOcrForSelectedCoreAsync(bool copyToClipboard, string languageOverride, HistoryOcrEngine engine)
        {
            if (_historyOcrBusy || IsDisposed || Disposing || !IsHandleCreated) return;
            var sel = GetSelectedEntries();
            if (sel.Count != 1) return;
            var entry = sel[0];
            string path = entry.Path;
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;

            // Snapshot UI-owned state before dispatch. Do not rely on an ambient
            // SynchronizationContext: native context menus can invoke handlers
            // without one, including while the preferences window is closing.
            var main = ResolveMain();
            string language = languageOverride ?? Properties.Settings.Default.OcrLanguage ?? "auto";
            Cursor previous = Cursor.Current;
            _historyOcrBusy = true;
            UpdateHistoryDetailSelection();
            Cursor.Current = Cursors.WaitCursor;
            string text = null;
            Exception failure = null;
            try
            {
                text = await Task.Run(async () =>
                {
                    using (var bitmap = LoadBitmapNoLock(path))
                    {
                        if (bitmap == null) return string.Empty;
                        if (engine == HistoryOcrEngine.Paddle)
                            return (await new EnhancedOcrProvider().RecognizeAsync(bitmap, new OcrOptions()).ConfigureAwait(false)).Text;
                        if (engine == HistoryOcrEngine.GlmGpu || engine == HistoryOcrEngine.GlmCpu)
                            return (await GlmOcrModule.RecognizeAsync(bitmap, engine == HistoryOcrEngine.GlmCpu).ConfigureAwait(false)).Text;
                        return await OcrFacade.RunAsync(bitmap, false, true, language).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { failure = ex; }

            // The owner can accept a valid result even after this view closes;
            // otherwise use the still-live view. Queue *all* completion work
            // (clipboard, history, cursor and controls) back onto WinForms.
            Control dispatcher = main != null && !main.IsDisposed && !main.Disposing && main.IsHandleCreated
                ? (Control)main : this;
            try
            {
                if (!dispatcher.IsDisposed && !dispatcher.Disposing && dispatcher.IsHandleCreated)
                    dispatcher.BeginInvoke((Action)(() =>
                        CompleteHistoryOcr(entry, main, text, failure, previous, copyToClipboard, engine)));
            }
            catch (InvalidOperationException) { /* closed before delivery */ }
        }

        private void CompleteHistoryOcr(HistoryEntry entry, MainApplication main, string text, Exception failure,
            Cursor previous, bool copyToClipboard, HistoryOcrEngine engine)
        {
            bool CanUpdateView() => !IsDisposed && !Disposing && IsHandleCreated &&
                !_historyPreviewClosed && _lvHistory != null && !_lvHistory.IsDisposed;
            bool IsCurrentSelection()
            {
                if (!CanUpdateView()) return false;
                var selected = GetSelectedEntries();
                return selected.Count == 1 && ReferenceEquals(selected[0], entry);
            }
            try
            {
                if (failure != null) throw failure;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (engine == HistoryOcrEngine.GlmGpu || engine == HistoryOcrEngine.GlmCpu)
                    {
                        // The generative transcript is not a replacement until the user previews and chooses it.
                        Cursor.Current = previous;
                        if (!IsCurrentSelection() || !ShowGlmOcrResult(text) || !IsCurrentSelection()) return;
                    }
                    if (main != null && !main.IsDisposed && !main.Disposing)
                        main.TryApplyManualHistoryOcrResult(entry, text);
                    else if (CanUpdateView() && _allHistory.Any(item => ReferenceEquals(item, entry)) &&
                        File.Exists(entry.Path))
                    {
                        entry.Description = text;
                        HistoryBridge.RaiseChanged(this);
                    }
                    // Do not let an old job replace the clipboard after the
                    // user has moved to another row or closed the window.
                    if (copyToClipboard && IsCurrentSelection()) Clipboard.SetText(text);
                }
                else if (IsCurrentSelection())
                    MessageBox.Show(this, SR.T("Overlay.OcrNotDetected", "No text detected"),
                        "OCR", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                bool glm = engine == HistoryOcrEngine.GlmGpu || engine == HistoryOcrEngine.GlmCpu;
                Log.Debug(glm ? "GLM-OCR failed: " + ex.GetType().Name : "History OCR completion failed: " + ex.Message, "History");
                if (CanUpdateView())
                    MessageBox.Show(this, glm ? SR.T("OcrGlm.Failed", "GLM-OCR could not complete recognition. Check the installed module, image size, or GPU support. Try CPU mode if necessary.") :
                        SR.T("History.Dialog.OcrFailed", "Failed to run OCR.") + "\n" + ex.Message,
                        "OCR", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                Cursor.Current = previous;
                _historyOcrBusy = false;
                if (CanUpdateView()) UpdateHistoryDetailSelection();
            }
        }

        private List<HistoryEntry> GetSelectedEntries()
        {
            var list = new List<HistoryEntry>(_lvHistory.SelectedItems.Count);
            foreach (ListViewItem it in _lvHistory.SelectedItems)
                if (it?.Tag is HistoryEntry he) list.Add(he);
            return list;
        }

        private void OpenSelected()
        {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;
            OpenHistoryEntry(sel[0]);
        }

        private void OpenHistoryEntry(HistoryEntry he)
        {
            if (he == null || string.IsNullOrEmpty(he.Path) || !File.Exists(he.Path)) return;

            var sw = new SnapWindow(Application.OpenForms.OfType<MainApplication>().FirstOrDefault())
            {
                StartPosition = FormStartPosition.CenterScreen,
                SuppressHistory = true
            };
            sw.setImageFromPath(he.Path);
            sw.Show();
        }

        private void RevealInExplorerSelected()
        {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;
            var he = sel[0];
            if (string.IsNullOrEmpty(he.Path) || !File.Exists(he.Path)) return;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + he.Path + "\"",
                    UseShellExecute = true
                });
            }
            catch { /* noop */ }
        }

        private void CopyPathSelected()
        {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;

            try
            {
                var sb = new StringBuilder();
                foreach (var he in sel)
                {
                    if (!string.IsNullOrEmpty(he.Path)) sb.AppendLine(he.Path);
                }
                var text = sb.ToString();
                if (text.Length > 0) Clipboard.SetText(text);
            }
            catch { /* noop */ }
        }

        private void CopyOcrSelected()
        {
            var sel = GetSelectedEntries();
            if (sel.Count == 0) return;

            try
            {
                var sb = new StringBuilder();
                foreach (var he in sel)
                {
                    var t = he.Description ?? "";
                    if (t.Length > 0) sb.AppendLine(t);
                }
                var text = sb.ToString();
                if (text.Length > 0) Clipboard.SetText(text);
            }
            catch { /* noop */ }
        }

        private void CopyImageSelected()
        {
            var sel = GetSelectedEntries();
            if (sel.Count != 1) return;
            CopyImageEntry(sel[0]);
        }

        private void CopyImageEntry(HistoryEntry he)
        {
            if (he == null || string.IsNullOrEmpty(he.Path) || !File.Exists(he.Path)) return;

            try
            {
                using (var bmp = LoadBitmapNoLock(he.Path))
                {
                    if (bmp == null) return;
                    Clipboard.SetImage(bmp);
                }
            }
            catch
            {
                /* noop */
            }
        }

    }
    
}
