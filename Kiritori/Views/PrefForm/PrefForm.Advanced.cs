using Kiritori.Helpers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Kiritori.Services.Logging; 

namespace Kiritori
{
    public partial class PrefForm
    {
        // Advanced タブ用 UI
        private DataGridView _gridSettings;
        private BindingList<SettingRow> _rows;
        private Button _btnResetSel, _btnExport;
        private Font _valueFontBold;
        private System.Drawing.Color _dirtyBg;
        private bool _suppressExternalSync;
        // Settings の 1 行を表現（ValueString を編集対象にする）
        private sealed class SettingRow
        {
            public string Name { get; set; }
            public string Scope { get; set; }          // User / Application
            public string TypeName { get; set; }       // System.String など
            public string TypeDisplay { get; set; }
            public string Description { get; set; }    // (空でも可)
            public bool ReadOnly { get; set; }       // Application-scope 等
            public object DefaultValue { get; set; }   // 既定（型そのもの）
            public object RawValue { get; set; }       // 現在値（型そのもの）
            public object OriginalValue { get; set; }   // ロード直後の値（型そのもの）

            // DataGridView では string として編集 → 変換
            public string ValueString
            {
                get
                {
                    if (RawValue == null) return "";
                    var conv = System.ComponentModel.TypeDescriptor.GetConverter(RawValue.GetType());
                    return conv != null && conv.CanConvertTo(typeof(string))
                        ? (string)conv.ConvertTo(RawValue, typeof(string))
                        : RawValue.ToString();
                }
                set
                {
                    // 文字列を型へ変換
                    Type t;
                    try { t = Type.GetType(TypeName, throwOnError: false); }
                    catch { t = null; }
                    if (t == null) { RawValue = value; return; }

                    var conv = System.ComponentModel.TypeDescriptor.GetConverter(t);
                    if (conv != null && conv.CanConvertFrom(typeof(string)))
                    {
                        try { RawValue = conv.ConvertFromString(value); }
                        catch { /* 無効値はとりあえず文字列として保持 */ RawValue = value; }
                    }
                    else
                    {
                        RawValue = value;
                    }
                }
            }
        }

        /// <summary>Advanced タブに表を構築</summary>
        private TextBox _advancedSearch;
        private RadioButton _advancedAll, _advancedUnsaved, _advancedNonDefault;
        private Label _advancedCount, _advancedDetailTitle;
        private TextBox _advancedDetail;
        private BindingSource _advancedView;
        private bool _advancedRebinding, _advancedRefreshQueued;
        private ContextMenuStrip _advancedBulkMenu;

        private static RadioButton AdvancedFilterButton(string key, string fallback)
            => new RadioButton { Text = SR.T(key, fallback), Tag = "loc:" + key, AutoSize = true,
                Margin = new Padding(0, 4, 12, 4) };

        private static Button AdvancedAction(string key, string fallback)
            => new SettingsActionButton { Text = SR.T(key, fallback), Tag = "loc:" + key, AutoSize = true,
                Margin = new Padding(0, 0, 8, 0) };

        private void RefreshAdvancedUiFont()
        {
            if (_valueFontBold == null || _gridSettings == null || _gridSettings.IsDisposed) return;
            var next = UiFont.Create(10f, FontStyle.Bold);
            var old = _valueFontBold;
            _valueFontBold = next;
            _gridSettings.Invalidate();
            old.Dispose();
        }

        private void BuildAdvancedTab()
        {
            // Shell only. The first actual visit populates the full inventory.
            _advancedView = new BindingSource { DataSource = new BindingList<SettingRow>() };
            _valueFontBold = UiFont.Create(10f, FontStyle.Bold);
            _dirtyBg = Color.FromArgb(255, 247, 222);
            HookSettingsEvents();

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(16, 6, 16, 12)
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tabAdvanced.Controls.Clear();
            tabAdvanced.Controls.Add(root);

            var toolbar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
                ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 4) };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var searchLabel = new Label { Text = SR.T("Advanced.Search", "Search"), Tag = "loc:Advanced.Search",
                AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) };
            _advancedSearch = new TextBox { Name = "advancedSettingsSearch", Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 6, 0), AccessibleName = searchLabel.Text };
            searchLabel.TextChanged += (s, e) => _advancedSearch.AccessibleName = searchLabel.Text;
            var clear = AdvancedAction("Button.Clear", "Clear");
            clear.Click += (s, e) => { _advancedSearch.Clear(); _advancedSearch.Focus(); };
            _advancedSearch.TextChanged += (s, e) => RefreshAdvancedProjection(true);
            toolbar.Controls.Add(searchLabel, 0, 0);
            toolbar.Controls.Add(_advancedSearch, 1, 0);
            toolbar.Controls.Add(clear, 2, 0);
            root.Controls.Add(toolbar, 0, 0);

            var filters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
                WrapContents = true, Margin = new Padding(0, 0, 0, 5) };
            _advancedAll = AdvancedFilterButton("Advanced.Filter.All", "All");
            _advancedUnsaved = AdvancedFilterButton("Advanced.Filter.Unsaved", "Unsaved changes");
            _advancedNonDefault = AdvancedFilterButton("Advanced.Filter.NonDefault", "Non-default");
            _advancedAll.Checked = true;
            foreach (var radio in new[] { _advancedAll, _advancedUnsaved, _advancedNonDefault })
                radio.CheckedChanged += (s, e) => { if (((RadioButton)s).Checked) RefreshAdvancedProjection(true); };
            _advancedCount = new Label { AutoSize = true, ForeColor = SettingsPalette.Muted,
                Margin = new Padding(0, 5, 0, 4) };
            filters.Controls.AddRange(new Control[] { _advancedAll, _advancedUnsaved, _advancedNonDefault, _advancedCount });
            root.Controls.Add(filters, 0, 1);

            _gridSettings = new DataGridView
            {
                Name = "advancedSettingsGrid", Dock = DockStyle.Fill, Margin = new Padding(0),
                AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                AutoGenerateColumns = false, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                RowHeadersVisible = false, EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
                BackgroundColor = SystemColors.Window, BorderStyle = BorderStyle.FixedSingle,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                GridColor = SystemColors.ControlLight, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None
            };
            _gridSettings.RowTemplate.Height = Math.Max(Font.Height + 12, 26);
            _gridSettings.DefaultCellStyle.Padding = new Padding(5, 2, 5, 2);
            _gridSettings.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            var name = new DataGridViewTextBoxColumn { DataPropertyName = nameof(SettingRow.Name),
                HeaderText = SR.T("Column.Advanced.Key", "Key"), Tag = "loc:Column.Advanced.Key",
                ReadOnly = true, FillWeight = 48, MinimumWidth = 100, SortMode = DataGridViewColumnSortMode.NotSortable };
            var value = new DataGridViewTextBoxColumn { DataPropertyName = nameof(SettingRow.ValueString),
                HeaderText = SR.T("Column.Advanced.Value", "Value"), Tag = "loc:Column.Advanced.Value",
                FillWeight = 36, MinimumWidth = 85, SortMode = DataGridViewColumnSortMode.NotSortable };
            value.HeaderCell.ToolTipText = SR.T("Column.Advanced.Value.Editable", "This is the only editable column");
            var status = new DataGridViewTextBoxColumn { HeaderText = SR.T("Advanced.Status", "Status"),
                Tag = "loc:Advanced.Status", ReadOnly = true, FillWeight = 16, MinimumWidth = 70,
                SortMode = DataGridViewColumnSortMode.NotSortable };
            _gridSettings.Columns.AddRange(name, value, status);
            _gridSettings.DataSource = _advancedView;
            _gridSettings.CellFormatting += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                var row = _gridSettings.Rows[e.RowIndex].DataBoundItem as SettingRow;
                if (row == null) return;
                bool dirty = !row.ReadOnly && IsRowDirty(row);
                if (e.ColumnIndex == status.Index)
                {
                    e.Value = row.ReadOnly ? SR.T("Advanced.ReadOnly", "Read-only") :
                        dirty ? SR.T("Advanced.Unsaved", "Unsaved") :
                        IsRowNonDefault(row) ? SR.T("Advanced.NonDefault", "Custom") : "";
                    e.FormattingApplied = true;
                }
                if (e.ColumnIndex != value.Index) return;
                e.CellStyle.Font = dirty ? _valueFontBold : Font;
                e.CellStyle.BackColor = row.ReadOnly ? SettingsPalette.Disabled :
                    dirty && !SystemInformation.HighContrast ? (ThemeColors.IsDark ? Color.FromArgb(78, 60, 35) : _dirtyBg) : SettingsPalette.Card;
                e.CellStyle.SelectionBackColor = ThemeColors.IsDark ? SettingsPalette.Selection : SystemColors.Highlight;
                e.CellStyle.SelectionForeColor = ThemeColors.IsDark ? SettingsPalette.Text : SystemColors.HighlightText;
                if (row.ReadOnly) e.CellStyle.ForeColor = SettingsPalette.Muted;
            };
            _gridSettings.CellBeginEdit += (s, e) =>
            {
                var row = _gridSettings.Rows[e.RowIndex].DataBoundItem as SettingRow;
                if (row == null || row.ReadOnly || e.ColumnIndex != value.Index) e.Cancel = true;
            };
            _gridSettings.CellEndEdit += (s, e) =>
            {
                if (_advancedRebinding) return;
                if (e.RowIndex >= 0 && e.RowIndex < _gridSettings.Rows.Count) _gridSettings.InvalidateRow(e.RowIndex);
                RecomputeDirtyFromAdvancedRows();
                QueueAdvancedProjection();
            };
            _gridSettings.CellDoubleClick += (s, e) =>
            {
                if (e.RowIndex < 0) return;
                var row = _gridSettings.Rows[e.RowIndex].DataBoundItem as SettingRow;
                if (row == null || row.ReadOnly) return;
                _gridSettings.CurrentCell = _gridSettings.Rows[e.RowIndex].Cells[value.Index];
                _gridSettings.BeginEdit(true);
            };
            _gridSettings.SelectionChanged += (s, e) => { if (!_advancedRebinding) RefreshAdvancedDetail(); };
            _gridSettings.CellToolTipTextNeeded += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                var row = _gridSettings.Rows[e.RowIndex].DataBoundItem as SettingRow;
                if (row != null) e.ToolTipText = e.ColumnIndex == value.Index ? row.ValueString : row.Name;
            };
            root.Controls.Add(_gridSettings, 0, 2);

            var detail = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, RowCount = 2,
                ColumnCount = 1, Margin = new Padding(0, 8, 0, 6) };
            detail.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _advancedDetailTitle = new Label { AutoSize = true,
                Text = SR.T("Advanced.Selection", "Selected setting") };
            UiFont.Bind(_advancedDetailTitle, 10f, FontStyle.Bold);
            _advancedDetail = new TextBox { ReadOnly = true, Multiline = true, WordWrap = true,
                ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Top, Height = Math.Max(58, Font.Height * 4 + 8),
                BorderStyle = BorderStyle.None, BackColor = SystemColors.Control, TabStop = false,
                AccessibleName = SR.T("Advanced.Selection", "Selected setting") };
            detail.Controls.Add(_advancedDetailTitle, 0, 0);
            detail.Controls.Add(_advancedDetail, 0, 1);
            root.Controls.Add(detail, 0, 3);

            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top,
                WrapContents = true, Margin = new Padding(0) };
            _btnResetSel = AdvancedAction("Button.Advanced.ResetSelected", "Reset selected");
            _btnExport = AdvancedAction("Button.Advanced.Export", "Export…");
            var more = AdvancedAction("Advanced.Bulk", "Bulk actions…");
            _btnResetSel.Click += (s, e) => ResetSelectedToDefault();
            _btnExport.Click += (s, e) => ExportToFile();
            _advancedBulkMenu = new ContextMenuStrip();
            UiFont.Bind(_advancedBulkMenu, 9f);
            var import = new ToolStripMenuItem();
            var reload = new ToolStripMenuItem();
            var reset = new ToolStripMenuItem();
            import.Click += (s, e) => ImportFromFile();
            reload.Click += (s, e) => ReloadAdvancedDrafts();
            reset.Click += (s, e) => ResetAllToDefault();
            _advancedBulkMenu.Items.AddRange(new ToolStripItem[] { import, reload, new ToolStripSeparator(), reset });
            _advancedBulkMenu.Opening += (s, e) =>
            {
                ThemeColors.ApplyMenu(_advancedBulkMenu);
                import.Text = SR.T("Button.Advanced.Import", "Import…");
                reload.Text = SR.T("Advanced.ReloadDraft", "Discard Advanced changes");
                reset.Text = SR.T("Button.Advanced.ResetAll", "Reset all");
                e.Cancel = _rows == null;
            };
            more.Click += (s, e) => _advancedBulkMenu.Show(more, new Point(0, more.Height));
            actions.Controls.AddRange(new Control[] { _btnResetSel, _btnExport, more });
            root.Controls.Add(actions, 0, 4);
            _gridSettings.Disposed += (s, e) =>
            {
                UnhookSettingsEvents();
                _advancedBulkMenu?.Dispose();
                _advancedView?.Dispose();
                _valueFontBold?.Dispose();
            };
            RefreshAdvancedDetail();

            // Localizer may update the controls without rebuilding the shell.
            // A radio label change is also a culture change notification.
            _advancedAll.TextChanged += (s, e) => QueueAdvancedProjection();
        }

        private AdvancedSettingsFilterMode CurrentAdvancedMode =>
            _advancedUnsaved.Checked ? AdvancedSettingsFilterMode.Unsaved :
            _advancedNonDefault.Checked ? AdvancedSettingsFilterMode.NonDefault : AdvancedSettingsFilterMode.All;

        private bool IsRowNonDefault(SettingRow row) => !ValueEquals(row.RawValue, row.DefaultValue, row.TypeName);

        private bool CommitAdvancedCell()
        {
            if (_gridSettings == null) return true;
            if (_gridSettings.IsCurrentCellInEditMode && !_gridSettings.EndEdit()) return false;
            _advancedView?.EndEdit();
            return true;
        }

        private void QueueAdvancedProjection()
        {
            if (_rows == null || _advancedRefreshQueued || _gridSettings == null || _gridSettings.IsDisposed ||
                !_gridSettings.IsHandleCreated) return;
            _advancedRefreshQueued = true;
            _gridSettings.BeginInvoke((Action)(() =>
            {
                _advancedRefreshQueued = false;
                if (!_gridSettings.IsDisposed && !_gridSettings.IsCurrentCellInEditMode)
                    RefreshAdvancedProjection(false);
            }));
        }

        private void RefreshAdvancedProjection(bool commit)
        {
            if (_rows == null || _advancedView == null || _advancedRebinding) return;
            if (commit && !CommitAdvancedCell()) return;
            if (_gridSettings.IsCurrentCellInEditMode) return;
            var selected = _gridSettings.CurrentRow?.DataBoundItem as SettingRow;
            int oldIndex = _gridSettings.CurrentCell?.RowIndex ?? 0;
            int oldTop = _gridSettings.FirstDisplayedScrollingRowIndex;
            var mode = CurrentAdvancedMode;
            var visible = AdvancedSettingsFilter.Project(_rows, _advancedSearch.Text, mode,
                row => new[] { row.Name, row.Description, row.TypeDisplay, row.TypeName, row.ValueString },
                row => !row.ReadOnly && IsRowDirty(row), IsRowNonDefault);
            _advancedRebinding = true;
            try
            {
                // Rebind only when membership changes. A filter sees the exact
                // same row objects used by Save, Cancel, Reset, Import and Export.
                var before = _advancedView.List.Cast<object>().OfType<SettingRow>().ToArray();
                if (!before.SequenceEqual(visible))
                {
                    _advancedView.DataSource = new BindingList<SettingRow>(visible);
                    if (visible.Count != 0)
                    {
                        int index = selected != null ? visible.IndexOf(selected) : -1;
                        if (index < 0) index = Math.Min(Math.Max(0, oldIndex), visible.Count - 1);
                        _gridSettings.CurrentCell = _gridSettings.Rows[index].Cells[1];
                        if (oldTop >= 0 && oldTop <= index && oldTop < visible.Count)
                            _gridSettings.FirstDisplayedScrollingRowIndex = oldTop;
                    }
                }
                _advancedCount.Text = SR.F("Advanced.Count", "{0} of {1}", visible.Count, _rows.Count);
                _gridSettings.Invalidate();
            }
            finally { _advancedRebinding = false; }
            RefreshAdvancedDetail();
        }

        private void RefreshAdvancedDetail()
        {
            if (_advancedDetail == null || _btnResetSel == null || _btnExport == null) return;
            var row = _gridSettings.CurrentRow?.DataBoundItem as SettingRow;
            _btnResetSel.Enabled = row != null && !row.ReadOnly;
            _btnExport.Enabled = _rows != null;
            _advancedDetailTitle.Text = row?.Name ?? SR.T("Advanced.Selection", "Selected setting");
            _advancedDetail.AccessibleName = SR.T("Advanced.Selection", "Selected setting");
            _advancedDetail.Text = row == null
                ? SR.T("Advanced.NoSelection", "Select a setting to see its description and default value.")
                : SR.F("Advanced.Detail", "Type: {0}   |   Default: {1}", row.TypeDisplay,
                    FormatAdvancedValue(row.DefaultValue)) + Environment.NewLine +
                    (string.IsNullOrWhiteSpace(row.Description) ? SR.T("Advanced.NoDescription", "No description available.") : row.Description)
                    + (row.ReadOnly ? Environment.NewLine + SR.T("Advanced.ReadOnly", "Read-only") : "");
        }

        private static string FormatAdvancedValue(object value)
        {
            if (value == null) return SR.T("Advanced.Empty", "(empty)");
            string text;
            try
            {
                var converter = TypeDescriptor.GetConverter(value.GetType());
                text = converter.CanConvertTo(typeof(string)) ? converter.ConvertToString(value) : value.ToString();
            }
            catch { text = value.ToString(); }
            return string.IsNullOrEmpty(text) ? SR.T("Advanced.Empty", "(empty)") : text;
        }

        private static bool IsDedicatedLogSetting(string key)
            => key == "LogEnabled" || key == "LogMinLevel" || key == "LogViewLevel" || key == "LogViewAutoScroll";

        private string GetSettingDescription(string key, SettingsProperty p)
        {
            if (IsDedicatedLogSetting(key))
                return SR.T("Advanced.DedicatedLogs", "Change this option in the Logs tab.");
            if (key == "HistoryLimit")
                return SR.T("Advanced.DedicatedHistory", "Change the history limit using the dedicated history setting.");
            // 1) リソース（お好みで順序は調整可）
            string s;
            s = SR.T("Setting.Display." + key, null); if (!string.IsNullOrEmpty(s)) return s;
            // s = SR.T("SettingDesc_" + key, null); if (!string.IsNullOrEmpty(s)) return s;
            // s = SR.T("Setting_Display_" + key, null); if (!string.IsNullOrEmpty(s)) return s;
            // s = SR.T("Text_" + key, null); if (!string.IsNullOrEmpty(s)) return s;

            // 2) Settings の DescriptionAttribute
            var da = p.Attributes[typeof(DescriptionAttribute)] as DescriptionAttribute;
            if (da != null && !string.IsNullOrEmpty(da.Description)) return da.Description;

            return string.Empty;
        }

        private static bool ValueEquals(object a, object b, string typeName)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Equals(b)) return true;

            try
            {
                var t = Type.GetType(typeName, throwOnError: false);
                var conv = (t != null) ? TypeDescriptor.GetConverter(t) : null;
                string sa = (conv != null && conv.CanConvertTo(typeof(string)))
                    ? conv.ConvertToInvariantString(a) : a.ToString();
                string sb = (conv != null && conv.CanConvertTo(typeof(string)))
                    ? conv.ConvertToInvariantString(b) : b.ToString();
                return string.Equals(sa, sb, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        private bool IsRowDirty(SettingRow row) => !ValueEquals(row.RawValue, row.OriginalValue, row.TypeName);

        private static string GetFriendlyTypeName(Type t)
        {
            if (t == null) return "";
            // C# の代表的なエイリアス
            var map = new System.Collections.Generic.Dictionary<Type, string>
            {
                { typeof(void), "void" }, { typeof(bool), "bool" }, { typeof(byte), "byte" },
                { typeof(sbyte), "sbyte" }, { typeof(char), "char" }, { typeof(decimal), "decimal" },
                { typeof(double), "double" }, { typeof(float), "float" }, { typeof(int), "int" },
                { typeof(uint), "uint" }, { typeof(long), "long" }, { typeof(ulong), "ulong" },
                { typeof(short), "short" }, { typeof(ushort), "ushort" }, { typeof(string), "string" },
                { typeof(object), "object" }
            };
            if (map.TryGetValue(t, out var alias)) return alias;

            // Nullable<T> → T?
            if (Nullable.GetUnderlyingType(t) is Type nt) return GetFriendlyTypeName(nt) + "?";

            // 配列
            if (t.IsArray) return GetFriendlyTypeName(t.GetElementType()) + "[]";

            // ジェネリック（List<int> など）
            if (t.IsGenericType)
            {
                var name = t.Name;
                var tick = name.IndexOf('`');
                if (tick >= 0) name = name.Substring(0, tick);
                var args = t.GetGenericArguments().Select(GetFriendlyTypeName);
                return $"{name}<{string.Join(", ", args)}>";
            }

            // System.Drawing.Color → Color / Size など、末尾名を優先
            // 名前空間は隠す（必要なら "Color (System.Drawing)" にしてもOK）
            return t.Name;
        }

        private void ReloadSettingsIntoGrid()
        {
            var S = Properties.Settings.Default;
            var coll = S.Properties;

            var list = new List<SettingRow>();
            foreach (SettingsProperty p in coll)
            {
                // Language is immediately persisted by its dedicated selector.
                if (p.Name == nameof(S.UiTheme) || p.Name == nameof(S.UICulture) || p.Name == nameof(S.WindowOperationShortcuts) || PreferenceHotkeyKeys().Contains(p.Name)) continue;

                // Scope
                var scope = p.Attributes[typeof(System.Configuration.UserScopedSettingAttribute)] != null
                    ? "User" : "Application";

                // Description
                // string desc = "";
                // var descAttr = p.Attributes[typeof(System.ComponentModel.DescriptionAttribute)] as DescriptionAttribute;
                // Log.Debug($"Description for {p.Name}: {descAttr}");
                // if (descAttr != null) desc = descAttr.Description ?? "";
                string desc = GetSettingDescription(p.Name, p);
                // 型が null の場合に備えてフォールバック
                var pt = p.PropertyType ?? typeof(string);

                // 既定値の型変換（安全に）
                object def = p.DefaultValue;
                try
                {
                    if (def is string ds)
                    {
                        var conv = TypeDescriptor.GetConverter(pt);
                        if (conv != null && conv.CanConvertFrom(typeof(string)))
                            def = conv.ConvertFromString(ds);
                    }
                }
                catch { /* 既定値の変換失敗は無視 */ }

                // 現在値（安全に）
                object cur = null;
                try { cur = S[p.Name]; } catch { /* 存在しない/型不一致は null 扱い */ }

                list.Add(new SettingRow
                {
                    Name         = p.Name,
                    Scope        = scope,
                    TypeName     = pt.AssemblyQualifiedName ?? pt.FullName ?? pt.Name, // ← null防止
                    TypeDisplay  = GetFriendlyTypeName(pt),
                    Description  = desc,
                    ReadOnly     = scope != "User" || p.Name == nameof(S.HistoryLimit) || IsDedicatedLogSetting(p.Name),
                    DefaultValue = def,
                    RawValue     = cur,
                    OriginalValue= cur    // 外部同期の基準
                });
            }

            _rows = new BindingList<SettingRow>(list.OrderBy(r => r.Name).ToList());
            Log.Debug($"Loaded {_rows.Count} settings into Advanced tab", "Advanced");
            // foreach (var r in _rows)
            // {
            //     Log.Debug($"  {r.Name} = {r.ValueString} (Default={r.DefaultValue}, Type={r.TypeName}, ReadOnly={r.ReadOnly})");
            // }

            // Grid がまだ未構築のタイミングで呼ばれても落ちないように
            if (_gridSettings != null)
                RefreshAdvancedProjection(false);
        }


        /// <summary>Advanced テーブルの編集結果を Settings に反映（OK 押下時用）</summary>
        private void SaveWithAdvancedDrafts()
        {
            if (_rows == null) { SaveSettingsWithShortcutDrafts(); return; }
            var settings = Properties.Settings.Default;
            // Validate every changed draft before writing any of them. A hidden
            // row remains part of this inventory. Invalid input must not be
            // silently skipped or partially applied.
            var updates = new List<KeyValuePair<string, object>>();
            foreach (var row in _rows)
            {
                if (row.ReadOnly || !IsRowDirty(row)) continue;
                try
                {
                    var property = settings.Properties[row.Name];
                    var value = row.RawValue is string text
                        ? ParseAdvancedValue(text, property.PropertyType)
                        : CoerceToType(row.RawValue, property.PropertyType);
                    updates.Add(new KeyValuePair<string, object>(row.Name, value));
                }
                catch (Exception ex)
                {
                    Log.Warn("Invalid Advanced value for " + row.Name + ": " + ex.Message, "Advanced");
                    throw new ShortcutSaveException(SR.F("Advanced.InvalidValue", "Check the value for {0}.", row.Name));
                }
            }

            // Preserve the ordinary Settings draft and keep Advanced edits
            // isolated if shortcut registration or persistence fails later.
            var before = updates.ToDictionary(update => update.Key, update => settings[update.Key]);
            _suppressExternalSync = true;
            try
            {
                foreach (var update in updates) settings[update.Key] = update.Value;
                SaveSettingsWithShortcutDrafts();
            }
            catch
            {
                foreach (var entry in before) settings[entry.Key] = entry.Value;
                throw;
            }
            finally { _suppressExternalSync = false; }
            _gridSettings?.Invalidate();
        }

        private void UpdateAdvancedOriginalValues()
        {
            if (_rows == null) return;
            foreach (var row in _rows)
                row.OriginalValue = row.RawValue = Properties.Settings.Default[row.Name];
            RefreshAdvancedProjection(false);
        }

        private static object CoerceToType(object src, Type targetType)
        {
            if (src == null) return null;

            // 文字列 → 目標型
            if (src is string s)
            {
                if (targetType == typeof(string)) return s;
                if (targetType == typeof(int))    return int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
                if (targetType == typeof(decimal))return decimal.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
                if (targetType == typeof(bool))   return bool.Parse(s);
                if (targetType.IsEnum)            return Enum.Parse(targetType, s, ignoreCase: true);
                // その他は ChangeType にフォールバック
                return Convert.ChangeType(s, targetType, System.Globalization.CultureInfo.InvariantCulture);
            }

            // NumericUpDown など decimal → 各数値型
            if (src is decimal d)
            {
                if (targetType == typeof(int))     return Decimal.ToInt32(d);
                if (targetType == typeof(long))    return Decimal.ToInt64(d);
                if (targetType == typeof(float))   return (float)d;
                if (targetType == typeof(double))  return (double)d;
                if (targetType == typeof(decimal)) return d;
            }

            // 既に互換ならそのまま
            if (targetType.IsAssignableFrom(src.GetType())) return src;

            // 最後の手段
            return Convert.ChangeType(src, targetType, System.Globalization.CultureInfo.InvariantCulture);
        }
        private void HookSettingsEvents()
        {
            var S = Properties.Settings.Default;
            S.PropertyChanged += Settings_PropertyChanged; // 個別のプロパティ変更
            // SettingsSaving/SettingsLoaded を使う場合は必要に応じて追記
        }
        private void UnhookSettingsEvents()
        {
            var S = Properties.Settings.Default;
            S.PropertyChanged -= Settings_PropertyChanged;
        }

        private void Settings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_suppressExternalSync || _rows == null || string.IsNullOrEmpty(e.PropertyName)) return;
            if (_gridSettings == null || _gridSettings.IsDisposed) return;
            if (_gridSettings.InvokeRequired)
            {
                if (_gridSettings.IsHandleCreated)
                    try { _gridSettings.BeginInvoke((Action)(() => Settings_PropertyChanged(sender, e))); }
                    catch (InvalidOperationException) { }
                return;
            }

            try
            {
                var row = _rows.FirstOrDefault(r => r.Name == e.PropertyName);
                if (row == null) return;

                var persisted = Properties.Settings.Default[e.PropertyName];

                // ユーザーがこの画面で未編集（Raw == Original）なら、外部保存をそのまま取り込む
                if (ValueEquals(row.RawValue, row.OriginalValue, row.TypeName))
                {
                    row.RawValue = persisted;      // 表示値を外部保存に追従
                    row.OriginalValue = persisted; // 基準値も更新
                    InvalidateRowByName(e.PropertyName);
                    QueueAdvancedProjection();
                    if (_suppressDirty == 0 && !_loadingUi) RefreshDirtyState();
                }
            }
            catch
            {
                Log.Debug($"Settings_PropertyChanged: Could not sync changed property {e.PropertyName}", "Advanced");
            }
        }

        private void InvalidateRowByName(string name)
        {
            for (int i = 0; i < _gridSettings.Rows.Count; i++)
            {
                var r = _gridSettings.Rows[i].DataBoundItem as SettingRow;
                if (r != null && r.Name == name)
                {
                    _gridSettings.InvalidateRow(i);
                    break;
                }
            }
        }
        // 画面の行と保存済み Settings を比較して Dirty を再計算
        private bool HasAdvancedDraftChanges()
        {
            if (_rows == null) return false;
            if (_gridSettings?.IsCurrentCellDirty == true) return true;
            return _rows.Any(row => !row.ReadOnly && IsRowDirty(row));
        }

        private void RecomputeDirtyFromAdvancedRows()
        {
            if (_suppressDirty == 0) RefreshDirtyState();
        }

        private void ResetSelectedToDefault()
        {
            var row = _gridSettings.CurrentRow?.DataBoundItem as SettingRow;
            if (row == null || row.ReadOnly || !CommitAdvancedCell()) return;
            row.RawValue = row.DefaultValue;
            RecomputeDirtyFromAdvancedRows();
            RefreshAdvancedProjection(false);
        }

        private bool ConfirmAdvancedBulk(string resource, string fallback)
            => MessageBox.Show(this, SR.T(resource, fallback),
                SR.T("Nav.Advanced", "Advanced settings"), MessageBoxButtons.OKCancel,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;

        private void ResetAllToDefault()
        {
            if (_rows == null || !CommitAdvancedCell() ||
                !ConfirmAdvancedBulk("Advanced.ConfirmReset", "Reset all editable Advanced settings, including hidden rows, to their defaults? Changes are saved only when you save settings.")) return;
            foreach (var row in _rows)
                if (!row.ReadOnly) row.RawValue = row.DefaultValue;
            RecomputeDirtyFromAdvancedRows();
            RefreshAdvancedProjection(false);
        }

        private void ReloadAdvancedDrafts()
        {
            if (_rows == null || !CommitAdvancedCell()) return;
            if (HasAdvancedDraftChanges() &&
                !ConfirmAdvancedBulk("Advanced.ConfirmReload", "Discard all unsaved Advanced edits, including hidden rows? Other settings are unchanged.")) return;
            foreach (var row in _rows)
                row.OriginalValue = row.RawValue = Properties.Settings.Default[row.Name];
            RecomputeDirtyFromAdvancedRows();
            RefreshAdvancedProjection(false);
        }

        private static System.Runtime.Serialization.Json.DataContractJsonSerializer CreateAdvancedJsonSerializer()
            => new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Dictionary<string, string>),
                new System.Runtime.Serialization.Json.DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        private void ExportToFile()
        {
            if (_rows == null || !CommitAdvancedCell()) return;
            using (var dialog = new SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "Kiritori.Settings.Export.json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var entries = _rows.ToDictionary(row => row.Name, row => row.ValueString);
                    using (var output = new System.IO.FileStream(dialog.FileName, System.IO.FileMode.Create))
                        CreateAdvancedJsonSerializer().WriteObject(output, entries);
                }
                catch (Exception ex) { ShowAdvancedFileError(ex); }
            }
        }

        private void ImportFromFile()
        {
            if (_rows == null || !CommitAdvancedCell()) return;
            using (var dialog = new OpenFileDialog { Filter = "JSON (*.json)|*.json" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Dictionary<string, string> entries;
                    using (var input = System.IO.File.OpenRead(dialog.FileName))
                        entries = CreateAdvancedJsonSerializer().ReadObject(input) as Dictionary<string, string>;
                    if (entries == null) throw new InvalidOperationException("Invalid settings JSON");
                    var updates = new List<KeyValuePair<SettingRow, object>>();
                    foreach (var row in _rows)
                    {
                        if (row.ReadOnly || !entries.TryGetValue(row.Name, out var text)) continue;
                        var type = Properties.Settings.Default.Properties[row.Name].PropertyType;
                        updates.Add(new KeyValuePair<SettingRow, object>(row, ParseAdvancedValue(text, type)));
                    }
                    if (updates.Count == 0 || !ConfirmAdvancedBulk("Advanced.ConfirmImport",
                        "Replace matching Advanced draft values, including hidden rows, from the selected file? Changes are saved only when you save settings.")) return;
                    foreach (var update in updates) update.Key.RawValue = update.Value;
                    RecomputeDirtyFromAdvancedRows();
                    RefreshAdvancedProjection(false);
                }
                catch (Exception ex) { ShowAdvancedFileError(ex); }
            }
        }

        private void ShowAdvancedFileError(Exception ex)
        {
            Log.Warn("Advanced settings file error: " + ex.Message, "Advanced");
            MessageBox.Show(this, SR.T("Advanced.FileError", "The settings file could not be read or written. Check that it is valid and try again."),
                SR.T("Nav.Advanced", "Advanced settings"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private static object ParseAdvancedValue(string text, Type type)
        {
            if (type == typeof(string)) return text ?? "";
            var converter = TypeDescriptor.GetConverter(type);
            return converter.CanConvertFrom(typeof(string)) ? converter.ConvertFromString(text) : CoerceToType(text, type);
        }
    }
}