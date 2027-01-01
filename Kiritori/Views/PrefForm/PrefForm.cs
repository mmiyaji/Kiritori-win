using Kiritori.Helpers;
using Kiritori.Startup;
using Kiritori.Views.Controls;
using Kiritori.Services.Settings;
using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Configuration;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Linq;
using Windows.ApplicationModel;

namespace Kiritori
{
    public partial class PrefForm : Form
    {
        // =========================================================
        // ================ Fields / Properties ====================
        // =========================================================
        private static PrefForm _instance;
        /// <summary>
        /// シングルトンインスタンスを取得
        /// </summary>
        public static PrefForm Instance => _instance;

        /// <summary>
        /// 開いていれば返す。閉じていれば null。
        /// </summary>
        public static PrefForm InstanceIfOpen
            => (_instance != null && !_instance.IsDisposed) ? _instance : null;
        private MainApplication _mainApp { get; set; } = null;
        private bool _initStartupToggle = false;
        private bool _startupActualState;
        private static readonly SemaphoreSlim StartupChangeGate = new SemaphoreSlim(1, 1);
        private bool _initLang = false;
        // private bool _loadingUi = false;
        private bool _isDirty = false;          // 何か設定が変わった
        private int _suppressDirty = 0;        // 内部処理中は Dirty を抑制（Save/Reload 中など）
        private string _baselineHash = "";      // 保存済み（またはロード直後）の基準ハッシュ
        private System.Collections.Generic.Dictionary<string, string> _baselineMap =
                    new System.Collections.Generic.Dictionary<string, string>();

        private HotkeySpec DEF_HOTKEY_CAP = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D5 };
        private HotkeySpec DEF_HOTKEY_OCR = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D4 };
        private HotkeySpec DEF_HOTKEY_LIVE = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D6 };
        private HotkeySpec DEF_HOTKEY_FIXED = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D7 };
        private string _saveButtonDefaultText;
        private System.Windows.Forms.Timer _savedResetTimer;
        private SynchronizationContext _ui;
        private Action _commonCultureChangedHandler;
        private PropertyChangedEventHandler _dirtySettingsHandler;
        private volatile bool _preferencesClosed;
        private Bitmap _settingsAppImage;
        private Icon _settingsWindowIcon;
        // =========================================================
        // ==================== Constructor ========================
        // =========================================================
        private sealed class LangItem
        {
            public string Text { get; set; }
            public string Culture { get; set; }
            public override string ToString() => Text;
        }
        public PrefForm()
        {
            _initStartupToggle = true;
            _initLang = true;

            ThemeColors.Refresh();
            InitializeComponent();
            ConfigurePreferenceHotkeyPickers();
            InitializePortableUpdateChannel();
            _ui = SynchronizationContext.Current;
            _loadingUi = true;

#if DEBUG
                DebugUiDecorator.Apply(this, new DebugUiOptions
                {
                    ShowBanner = true,        // 上部赤バナー
                    PrefixTitle = true,       // タイトルに [DEBUG]
                    PatchIcon = true,         // タスクバー/タイトルのアイコンに赤丸バッジ
                    Watermark = false,        // 透かし (大文字DEBUG) を背景に描画（必要なら true）
                });
#endif

            WireUpDataBindings();

            SanitizeNumericSettings();
            var S = Properties.Settings.Default;
            ConfigureHistoryLimitDraft();
            // Appearance controls are lazy-loaded; BindIntNumeric for them is called in BuildAppearanceTab()

            SelectPresetComboFromSettings();

            // デザイナの勝手なバインディングを解除
            var b = this.chkRunAtStartup.DataBindings["Checked"];
            if (b != null) this.chkRunAtStartup.DataBindings.Remove(b);

            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            this.StartPosition = FormStartPosition.CenterScreen;

            if (!IsInDesignMode())
            {
                this.Load += PrefForm_LoadAsync;

                // ← 共通ハンドラに寄せる
                this.Load += (_, __) => SafeApplyTextsAndLayout();
                _commonCultureChangedHandler = () => SafeApplyTextsAndLayout();
                SR.CultureChanged += _commonCultureChangedHandler;

                // // アプリアイコンのスケーリング
                // var src = Properties.Resources.icon_128x128;
                // picAppIcon.Image?.Dispose();
                // picAppIcon.Image = ScaleBitmap(src, 120, 120);
            }

            // Language コンボの初期化と保存値の復元（SelectedIndexChanged が走ってもガードできるように）
            InitLanguageCombo();
            InitThemeCombo();
            EnsureCapturePostActionUi();
            RestoreCapturePostActionPresetSelection();

            _loadingUi = false;
            WireAdvancedDirtyEvents();
            InitLogTab();
            foreach (var page in new[] { tabGeneral, tabCapture, tabShortcuts, tabUpdates, tabLogs })
                StyleSettingsPage(page);
            ApplyPreferencesTheme();
            SubscribeThemeChanges();
        }
        private MainApplication ResolveMain()
        {
            if (_mainApp != null && !_mainApp.IsDisposed) return _mainApp;

            // 既存の GetMainForm() は型名で探すので流用
            var f = GetMainForm();
            _mainApp = f as MainApplication;
            return _mainApp;
        }

        // =========================================================
        // ===================== Public API ========================
        // =========================================================
        /// <summary>
        /// 設定ウィンドウを常に1つだけ表示する。既にあれば前面化。
        /// </summary>
        /// 
        public static PrefForm ShowSingleton(IWin32Window owner = null)
        {
            if (_instance == null || _instance.IsDisposed)
            {
                _instance = new PrefForm();
                _instance.FormClosed += (s, e) => _instance = null;

                // ★ owner が MainApplication ならその場で流し込む
                var host = owner as MainApplication;
                if (host != null) _instance._mainApp = host;

                if (owner != null) _instance.Show(owner);
                else _instance.Show();
            }
            else
            {
                if (_instance.WindowState == FormWindowState.Minimized)
                    _instance.WindowState = FormWindowState.Normal;

                if (owner is Form f && _instance.Owner != f)
                    _instance.Owner = f;

                _instance.BringToFront();
                _instance.Activate();

                // ★ 既存インスタンスにも後から流し込めるように
                var host = owner as MainApplication;
                if (host != null && _instance._mainApp == null)
                    _instance._mainApp = host;
            }
            return _instance;
        }

        // =========================================================
        // =============== Form Lifecycle / Loads ==================
        // =========================================================
        private async void PrefForm_LoadAsync(object sender, EventArgs e)
        {
            await InitializePreferencesAsync(ReadStartupStateAsync);
        }

        private static async Task<bool> ReadStartupStateAsync()
        {
            await StartupChangeGate.WaitAsync();
            try
            {
                return PackagedHelper.IsPackaged()
                    ? await StartupManager.IsEnabledAsync()
                    : StartupManager.IsEnabled();
            }
            finally { StartupChangeGate.Release(); }
        }

        // Initialize dirty tracking before the first await. StartupTask can
        // take a while in a packaged app; ordinary settings remain editable
        // during that query and must not become the new saved baseline.
        private async Task InitializePreferencesAsync(Func<Task<bool>> readStartupState)
        {
            if (_preferencesClosed || IsDisposed || Disposing) return;
            if (_dirtySettingsHandler == null)
            {
                _baselineMap = SettingsDirtyTracker.BuildSettingsSnapshotMap();
                _baselineHash = SettingsDirtyTracker.ComputeSettingsHash(_baselineMap);
                _dirtySettingsHandler = (_, __) =>
                {
                    if (_preferencesClosed || _suppressDirty > 0 || IsDisposed || Disposing) return;
                    if (IsHandleCreated && InvokeRequired)
                    {
                        try { BeginInvoke((Action)RefreshDirtyState); }
                        catch (InvalidOperationException) { }
                        return;
                    }
                    if (IsHandleCreated) RefreshDirtyState();
                };
                Properties.Settings.Default.PropertyChanged += _dirtySettingsHandler;
            }
            RefreshDirtyState();

            // Only the startup control is unavailable until the OS query
            // resolves. Keep all other preference controls responsive.
            chkRunAtStartup.Enabled = false;
            bool enabled = false;
            try { enabled = await readStartupState(); }
            catch (Exception ex)
            {
                Log.Debug("Could not read startup status: " + ex.Message, "StartupToggle");
            }

            // FormClosed/Dispose may have run while awaiting the OS. Never
            // touch a dead control or re-attach a global event afterwards.
            if (_preferencesClosed || IsDisposed || Disposing) return;
            _startupActualState = enabled;
            chkRunAtStartup.Checked = enabled;
            chkRunAtStartup.Enabled = true;
            _initStartupToggle = false;
            chkRunAtStartup.CheckedChanged -= ChkRunAtStartup_CheckedChanged;
            chkRunAtStartup.CheckedChanged += ChkRunAtStartup_CheckedChanged;
            UpdateVersionLabel();
            RefreshDirtyState();
        }
        private bool EnsureSavedUiInitialized()
        {
            if (IsDisposed) return false;
            if (btnSaveSettings == null || btnSaveSettings.IsDisposed) return false;

            if (_saveButtonDefaultText == null)
                _saveButtonDefaultText = SR.T("Text.BtnSave", "Save");

            if (_savedResetTimer == null)
            {
                _savedResetTimer = new System.Windows.Forms.Timer { Interval = 1500 };
                _savedResetTimer.Tick += (s, e) =>
                {
                    _savedResetTimer.Stop();
                    if (!IsDisposed && btnSaveSettings != null && !btnSaveSettings.IsDisposed)
                    {
                        btnSaveSettings.Text = _saveButtonDefaultText;
                    }
                };
            }
            return true;
        }
        // 値が変わった（確定）→ Dirty ON
        private void OnAdvCellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_suppressDirty > 0) return;
            _isDirty = true;
            UpdateDirtyUI();
        }

        // 編集が終わった（確定）→ Dirty ON（保険）
        private void OnAdvCellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (_suppressDirty > 0) return;
            _isDirty = true;
            UpdateDirtyUI();
        }

        // チェックボックス等：IsCurrentCellDirty の間に Commit して CellValueChanged を発火させる
        private void OnAdvCurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            if (_gridSettings == null) return;
            if (_gridSettings.IsCurrentCellDirty)
            {
                _gridSettings.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        }

        // 入力中のテキストでも“すぐ Save を光らせたい”場合（任意）
        private void OnAdvEditingControlShowing(object sender, DataGridViewEditingControlShowingEventArgs e)
        {
            var tb = e.Control as TextBox;
            if (tb == null) return;

            // 多重登録回避のため、一旦外してから付ける
            tb.TextChanged -= AdvEditingTextChanged;
            tb.TextChanged += AdvEditingTextChanged;
        }

        private void AdvEditingTextChanged(object sender, EventArgs e)
        {
            if (_suppressDirty > 0) return;
            _isDirty = true;
            UpdateDirtyUI();
        }

        private void RefreshDirtyState()
        {
            if (_preferencesClosed || _suppressDirty > 0 || string.IsNullOrEmpty(_baselineHash) || IsDisposed || Disposing) return;
            _isDirty = SettingsDirtyTracker.ComputeSettingsHash() != _baselineHash || HasAdvancedDraftChanges() || HasWindowShortcutDraftChanges() || HasGlobalHotkeyDraftChanges() || HasHistoryLimitDraftChanges();
            UpdateDirtyUI();
        }

        // Some existing controls intentionally persist immediately. Commit just
        // those keys, never an unrelated unsaved setting from another page.
        private bool PersistSettingsOnly(params string[] keys)
        {
            var settings = Properties.Settings.Default;
            try
            {
                foreach (var group in keys.Distinct().Select(key => settings.Properties[key]).GroupBy(p => p.Provider))
                {
                    var values = new SettingsPropertyValueCollection();
                    foreach (var property in group)
                        values.Add(new SettingsPropertyValue(property) { PropertyValue = settings[property.Name], IsDirty = true });
                    group.Key.SetPropertyValues(settings.Context, values);
                    var current = SettingsDirtyTracker.BuildSettingsSnapshotMap();
                    foreach (var property in group)
                    {
                        if (settings.PropertyValues[property.Name] != null)
                            settings.PropertyValues[property.Name].IsDirty = false;
                        if (_baselineMap.ContainsKey(property.Name) && current.TryGetValue(property.Name, out var value))
                            _baselineMap[property.Name] = value;
                    }
                    if (!string.IsNullOrEmpty(_baselineHash))
                        _baselineHash = SettingsDirtyTracker.ComputeSettingsHash(_baselineMap);
                }
                if (keys.Contains(nameof(Properties.Settings.Default.HistoryLimit)))
                {
                    SyncHistoryLimitDraft();
                    ResolveMain()?.ApplyCommittedHistoryLimit();
                }
                RefreshDirtyState();
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save preference: " + ex.Message, "Settings");
                RefreshDirtyState(); // leave it as an ordinary unsaved edit
                return false;
            }
        }

        private void DisposePreferencesSubscriptions()
        {
            _preferencesClosed = true;
            CompleteLanguageChange(restoreUi: false);
            UnsubscribeThemeChanges();
            if (chkRunAtStartup != null) chkRunAtStartup.CheckedChanged -= ChkRunAtStartup_CheckedChanged;
            if (_dirtySettingsHandler != null)
            {
                Properties.Settings.Default.PropertyChanged -= _dirtySettingsHandler;
                _dirtySettingsHandler = null;
            }
            if (_commonCultureChangedHandler != null)
            {
                SR.CultureChanged -= _commonCultureChangedHandler;
                _commonCultureChangedHandler = null;
            }
            if (_savedResetTimer != null)
            {
                _savedResetTimer.Stop();
                _savedResetTimer.Dispose();
                _savedResetTimer = null;
            }
            DisposeTabPreparation();
        }

        private void DisposeSettingsIcons()
        {
            _darkAppImage?.Dispose();
            _darkAppImage = null;
            if (_settingsAppImage != null)
            {
                if (picAppIcon != null && !picAppIcon.IsDisposed) picAppIcon.Image = null;
                _settingsAppImage.Dispose();
                _settingsAppImage = null;
            }
            if (_settingsWindowIcon != null)
            {
                Icon = null;
                _settingsWindowIcon.Dispose();
                _settingsWindowIcon = null;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisposePreferencesSubscriptions();
            base.OnFormClosed(e);
        }

        // =========================================================
        // ================== UI Event Handlers ====================
        // =========================================================
        private bool _handlingStartupToggle = false;

        private bool CanUpdateStartupUi => !_preferencesClosed && !IsDisposed && !Disposing;

        private async void ChkRunAtStartup_CheckedChanged(object sender, EventArgs e)
        {
            if (!CanUpdateStartupUi || _initStartupToggle || _handlingStartupToggle) return;
            await ApplyStartupToggleAsync(chkRunAtStartup.Checked, ChangeStartupStateAsync);
        }

        // The checkbox represents the observed OS state. Do not optimistically
        // mutate Settings before Windows accepts the request.
        private async Task ApplyStartupToggleAsync(bool want, Func<bool, Task<bool>> changeState)
        {
            if (!CanUpdateStartupUi || _initStartupToggle || _handlingStartupToggle) return;
            _handlingStartupToggle = true;
            chkRunAtStartup.Enabled = false;
            UseWaitCursor = true;
            bool gateHeld = false;
            try
            {
                await StartupChangeGate.WaitAsync();
                gateHeld = true;
                if (!CanUpdateStartupUi) return; // closed before an operation started
                bool actual = await changeState(want);
                _startupActualState = actual;

                if (actual == want)
                {
                    // Startup is an immediate OS operation, not an ordinary
                    // Save/discard draft. Commit just its confirmed setting.
                    var settings = Properties.Settings.Default;
                    settings.RunAtStartup = actual;
                    var owner = CanUpdateStartupUi ? this : InstanceIfOpen;
                    if (owner != null && owner.CanUpdateStartupUi)
                    {
                        if (!owner.PersistSettingsOnly(nameof(settings.RunAtStartup)))
                            throw new InvalidOperationException("Could not save the startup setting.");
                    }
                    else
                    {
                        // The user can close the old form while Windows handles
                        // consent. Save the confirmed setting without accessing
                        // dead controls, or persisting any other settings draft.
                        var property = settings.Properties[nameof(settings.RunAtStartup)];
                        var values = new SettingsPropertyValueCollection
                        {
                            new SettingsPropertyValue(property) { PropertyValue = actual, IsDirty = true }
                        };
                        property.Provider.SetPropertyValues(settings.Context, values);
                        if (settings.PropertyValues[property.Name] != null)
                            settings.PropertyValues[property.Name].IsDirty = false;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Could not set startup state: " + ex.Message, "StartupToggle");
                if (CanUpdateStartupUi)
                    MessageBox.Show(this, SR.F("Text.UnableSetStartup", ex.Message),
                        "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (gateHeld) StartupChangeGate.Release();
                _handlingStartupToggle = false;
                if (CanUpdateStartupUi)
                {
                    _initStartupToggle = true;
                    try { chkRunAtStartup.Checked = _startupActualState; }
                    finally { _initStartupToggle = false; }
                    chkRunAtStartup.Enabled = true;
                    UseWaitCursor = false;
                    RefreshDirtyState();
                }
            }
        }

        private async Task<bool> ChangeStartupStateAsync(bool want)
        {
            if (!PackagedHelper.IsPackaged())
            {
                await RunStaAsync(() => StartupManager.SetEnabled(want));
                return StartupManager.IsEnabled();
            }

            var task = await StartupTask.GetAsync("KiritoriStartup");
            Log.Debug("StartupTask pre: " + task.State, "StartupToggle");
            if (want)
            {
                if (task.State == StartupTaskState.Disabled)
                {
                    if (!CanUpdateStartupUi) return false;
                    var state = await task.RequestEnableAsync();
                    return state == StartupTaskState.Enabled || state == StartupTaskState.EnabledByPolicy;
                }
                if (task.State == StartupTaskState.DisabledByUser)
                {
                    if (CanUpdateStartupUi)
                    {
                        UseWaitCursor = false;
                        MessageBox.Show(this, SR.T("Text.StartupDisabledByUserGuide",
                            "Startup was disabled in Windows settings. Enable Kiritori in Startup apps."),
                            "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        if (CanUpdateStartupUi) OpenSettingsStartupApps();
                    }
                    return false;
                }
                return task.State == StartupTaskState.Enabled || task.State == StartupTaskState.EnabledByPolicy;
            }

            if (task.State == StartupTaskState.EnabledByPolicy) return true;
            if (!CanUpdateStartupUi)
                return task.State == StartupTaskState.Enabled;
            task.Disable();
            var current = await StartupTask.GetAsync(task.TaskId);
            return current.State == StartupTaskState.Enabled || current.State == StartupTaskState.EnabledByPolicy;
        }

        private void btnSaveSettings_Click(object sender, EventArgs e)
        {
            using (SuppressDirtyScope())
            {
                if (!TrySaveSettingsAndUpdateBaseline()) return;
                Log.Info("Settings saved by user", "PrefForm");
            }
            // this.Close();
        }

        // The numeric control itself is the draft. A background feature can
        // save ordinary Settings.Default without persisting a dangerous limit
        // reduction the user has not approved via Save.
        private bool _historyLimitEdited, _syncingHistoryLimitDraft;

        private void ConfigureHistoryLimitDraft()
        {
            textBoxHistory.DataBindings.Clear();
            textBoxHistory.Minimum = 0;
            SyncHistoryLimitDraft();
            textBoxHistory.ValueChanged += (s, e) =>
            {
                if (_loadingUi || _syncingHistoryLimitDraft) return;
                _historyLimitEdited = true;
                RefreshDirtyState();
            };
        }

        private void SyncHistoryLimitDraft()
        {
            if (textBoxHistory == null) return;
            _syncingHistoryLimitDraft = true;
            try
            {
                int value = Math.Max(0, Properties.Settings.Default.HistoryLimit);
                // Legacy limits above 100 remain visible without silently
                // reducing/persisting them merely by opening Preferences.
                textBoxHistory.Maximum = Math.Max(100, value);
                textBoxHistory.Value = value;
                _historyLimitEdited = false;
            }
            finally { _syncingHistoryLimitDraft = false; }
        }

        private bool HasHistoryLimitDraftChanges() => textBoxHistory != null && _historyLimitEdited &&
            (Decimal.ToInt32(textBoxHistory.Value) != Properties.Settings.Default.HistoryLimit ||
                (ResolveMain()?.HasProtectedHistory ?? false));

        private void SaveWithHistoryLimitDraft(bool changeLimit)
        {
            var settings = Properties.Settings.Default;
            int previous = settings.HistoryLimit;
            try
            {
                if (changeLimit) settings.HistoryLimit = Decimal.ToInt32(textBoxHistory.Value);
                SaveWithAdvancedDrafts();
            }
            catch
            {
                if (changeLimit) settings.HistoryLimit = previous;
                throw;
            }
        }

        // Testable confirmation loop; a capture may arrive while a modal
        // confirmation is open. Reconfirm if the affected count increases.
        private bool ConfirmHistoryLimitReduction(MainApplication main, int limit, Func<int, int, bool> confirm)
        {
            int count = main.GetHistoryTrimCount(limit);
            while (count > 0)
            {
                if (!confirm(count, limit)) return false;
                int current = main.GetHistoryTrimCount(limit);
                if (current < 0) return false;
                if (current <= count) return true;
                count = current;
            }
            return count == 0;
        }

        private bool SaveSettingsAndUpdateBaseline() => SaveSettingsAndUpdateBaselineCore((count, limit) =>
            MessageBox.Show(this, SR.F("History.Retention.Confirm",
                "With a limit of {1}, {0} older history entries will be removed. App-owned saved images will also be deleted. Continue?",
                count, limit), SR.T("History.Retention.Title"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes);

        private bool SaveSettingsAndUpdateBaselineCore(Func<int, int, bool> confirmTrim)
        {
            if (!CommitAdvancedCell())
                throw new InvalidOperationException("The current Advanced setting could not be committed.");

            bool changeLimit = HasHistoryLimitDraftChanges();
            var main = changeLimit ? ResolveMain() : null;
            if (changeLimit && main != null)
            {
                int next = Decimal.ToInt32(textBoxHistory.Value);
                if (main.GetHistoryTrimCount(next) < 0)
                {
                    MessageBox.Show(this, SR.T("History.Retention.LoadFailed"), SR.T("History.Retention.Title"),
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (!ConfirmHistoryLimitReduction(main, next, confirmTrim))
                    return false;
            }

            SaveWithHistoryLimitDraft(changeLimit);
            if (changeLimit)
            {
                main?.ApplyConfirmedHistoryLimit();
                SyncHistoryLimitDraft();
            }
            UpdateAdvancedOriginalValues();
            _baselineHash = SettingsDirtyTracker.ComputeSettingsHash();
            _baselineMap = SettingsDirtyTracker.BuildSettingsSnapshotMap();
            _isDirty = false;
            _gridSettings?.Invalidate();
            UpdateDirtyUI();
            return true;
        }

        private bool TrySaveSettingsAndUpdateBaseline()
        {
            try
            {
                return SaveSettingsAndUpdateBaseline();
            }
            catch (Exception ex)
            {
                Log.Error("Failed to save settings", "PrefForm", ex);
                MessageBox.Show(this,
                    ex is ShortcutSaveException ? ex.Message : "Your settings could not be saved. The window will stay open so you can try again.",
                    "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private void btnCancelSettings_Click(object sender, EventArgs e)
        {
            using (SuppressDirtyScope())
            {
                Properties.Settings.Default.Reload();
                _baselineHash = SettingsDirtyTracker.ComputeSettingsHash();
                _baselineMap = SettingsDirtyTracker.BuildSettingsSnapshotMap();
                _isDirty = false;
                UpdateDirtyUI();
                Log.Info("Settings canceled by user", "PrefForm");
            }
            this.Close();
        }

        private void btnExitApp_Click(object sender, EventArgs e)
        {
            Log.Info("Exit button clicked", "PrefForm");
            exitApp();

        }
        private void exitApp()
        {
            if (_isDirty)
            {
                int total;
                string diff = SettingsDirtyTracker.FormatSettingsDiff(6, out total, _baselineMap);
                string msg = SR.T("Text.ExitWithUnsavedChanges", "Do you want to save the changes?")
                        + Environment.NewLine + Environment.NewLine
                        + diff + (diff.Length > 0 ? Environment.NewLine : "")
                        + SR.T("Text.ExitWithUnsavedChangesTail",
                                "Yes: Save and Exit / No: Discard and Exit / Cancel: Stay in the app");

                var r = MessageBox.Show(
                    msg,
                    SR.T("Text.UnsavedChangesTitle", "Unsaved Changes"),
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Warning
                );

                if (r == DialogResult.Cancel) return;

                using (SuppressDirtyScope())
                {
                    if (r == DialogResult.Yes)
                    {
                        if (!TrySaveSettingsAndUpdateBaseline()) return;
                    }
                    else if (r == DialogResult.No)
                    {
                        Properties.Settings.Default.Reload();
                    }
                    if (r == DialogResult.No)
                    {
                        _baselineHash = SettingsDirtyTracker.ComputeSettingsHash();
                        _baselineMap = SettingsDirtyTracker.BuildSettingsSnapshotMap();
                        _isDirty = false;
                        UpdateDirtyUI();
                    }
                }
                AppShutdown.ExitConfirmed = true;
                Application.Exit();
                return;
            }

            // 通常の終了確認（1回だけ）
            var result = MessageBox.Show(
                SR.T("Text.ConfirmExit", "Do you want to exit the application?"),
                SR.T("Text.ConfirmExitTitle", "Confirm Exit Kiritori"),
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question
            );
            if (result == DialogResult.Yes)
            {
                AppShutdown.ExitConfirmed = true;
                Application.Exit();
            }

        }

        private void btnOpenStartupSettings_Click(object sender, EventArgs e)
        {
            if (PackagedHelper.IsPackaged())
                OpenSettingsStartupApps();
            else
                OpenStartupFolderOrSelectLink();
        }

        private void linkLabel1_Click(object sender, EventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "https://kiritori.ruhenheim.org",
                    UseShellExecute = true
                });
            }
            catch { /* 失敗時は無視 */ }
        }

        private void btnBgCustomColor_Click(object sender, System.EventArgs e)
        {
            using (var cd = new ColorDialog { Color = this.previewBg.RgbColor, FullOpen = true })
            {
                if (cd.ShowDialog() == DialogResult.OK)
                {
                    this.previewBg.RgbColor = cd.Color;   // バインドで Settings にも入る
                    this.previewBg.Invalidate();
                }
            }
        }

        private string _pendingLanguageCulture;
        private System.Windows.Forms.Timer _languageChangeTimer;
        private LanguageBusyOverlay _languageLoadingOverlay;
        private readonly Stopwatch _languageLoadingClock = new Stopwatch();
        private bool _languageWorkFinished;
        private const int LanguagePaintLeadMs = 165;
        private const int LanguageMinimumVisibleMs = 330;

        // A regular UI control, not an additional window or worker. Painting
        // never pumps input; animation stops and is disposed with the overlay.
        private sealed class LanguageBusyOverlay : Control
        {
            private readonly Stopwatch _clock;
            private const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
            [System.Runtime.InteropServices.DllImport("user32.dll")]
            private static extern bool SystemParametersInfo(uint action, uint param,
                [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] out bool value, uint flags);
            internal bool AnimationEnabled { get; }

            internal LanguageBusyOverlay(Stopwatch clock, string message)
            {
                _clock = clock;
                // Read the OS accessibility preference; do not change it.
                AnimationEnabled = SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out bool enabled, 0) && enabled;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                Name = "LanguageLoadingOverlay";
                Text = message;
                AccessibleName = message;
                AccessibleRole = AccessibleRole.ProgressBar;
                TabStop = false;
                Cursor = Cursors.WaitCursor;
                BackColor = SettingsPalette.Canvas;
                ForeColor = SettingsPalette.Text;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                float scale = DeviceDpi / 96f;
                int diameter = Math.Max(20, (int)Math.Round(26 * scale));
                int gap = (int)Math.Round(12 * scale);
                int textHeight = TextRenderer.MeasureText(e.Graphics, Text, Font).Height;
                if (!AnimationEnabled)
                {
                    TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    base.OnPaint(e);
                    return;
                }
                int y = Math.Max(0, (Height - diameter - gap - textHeight) / 2);
                var ring = new RectangleF((Width - diameter) / 2f, y, diameter, diameter);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var track = new Pen(SettingsPalette.Border, Math.Max(2f, 2.5f * scale)))
                using (var arc = new Pen(SettingsPalette.Accent, Math.Max(2f, 2.5f * scale)))
                {
                    arc.StartCap = arc.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                    e.Graphics.DrawEllipse(track, ring);
                    e.Graphics.DrawArc(arc, ring, (_clock.ElapsedMilliseconds % 800) * 360f / 800f - 90f, 105f);
                }
                TextRenderer.DrawText(e.Graphics, Text, Font,
                    new Rectangle(0, y + diameter + gap, Width, textHeight), ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                base.OnPaint(e);
            }
        }
        private bool _languageLoadingPainted;
        private bool _languageShellWasEnabled;
        private bool _languageChanging => _pendingLanguageCulture != null;

        private void cmbLanguage_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loadingUi || _initLang || _languageChanging || !(cmbLanguage.SelectedItem is LangItem item)) return;

            var settings = Properties.Settings.Default;
            if (string.Equals(settings.UICulture, item.Culture, StringComparison.OrdinalIgnoreCase)) return;

            _pendingLanguageCulture = item.Culture;
            _languageLoadingPainted = false;
            _languageWorkFinished = false;
            _languageLoadingClock.Reset();
            _languageShellWasEnabled = _sidebarShell?.Enabled ?? false;
            try
            {
                // Close the native dropdown before painting an opaque cover.
                // Explicit bounds avoid fill-dock ordering with the sidebar shell.
                cmbLanguage.DroppedDown = false;
                if (_sidebarShell != null) _sidebarShell.Enabled = false;
                _tabPreparationTimer?.Stop();
                _languageLoadingOverlay = new LanguageBusyOverlay(_languageLoadingClock,
                    SR.T("Settings.Loading", "Loading..."))
                {
                    Bounds = ClientRectangle,
                    Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
                };
                UiFont.Bind(_languageLoadingOverlay, 10f);
                _languageLoadingOverlay.Paint += LanguageLoadingOverlayPaint;
                Controls.Add(_languageLoadingOverlay);
                _languageLoadingOverlay.BringToFront();
                _languageLoadingOverlay.Update();
                if (!_languageLoadingClock.IsRunning) _languageLoadingClock.Start();
                _languageChangeTimer = new System.Windows.Forms.Timer { Interval = 33 };
                _languageChangeTimer.Tick += LanguageChangeTick;
                _languageChangeTimer.Start();
            }
            catch (Exception ex)
            {
                Log.Warn("Could not present language change: " + ex.Message, "Localization");
                CompleteLanguageChange(restoreUi: true);
                InitLanguageCombo();
            }
        }

        private void LanguageLoadingOverlayPaint(object sender, PaintEventArgs e)
        {
            if (!_languageLoadingPainted) _languageLoadingClock.Restart();
            _languageLoadingPainted = true;
        }

        private void LanguageChangeTick(object sender, EventArgs e)
        {
            if (_preferencesClosed || IsDisposed || Disposing)
            {
                CompleteLanguageChange(restoreUi: false);
                return;
            }
            if (_languageWorkFinished)
            {
                if (!Visible || _languageLoadingClock.ElapsedMilliseconds >= LanguageMinimumVisibleMs)
                    CompleteLanguageChange(restoreUi: true);
                else if (_languageLoadingOverlay?.AnimationEnabled == true) _languageLoadingOverlay.Invalidate();
                return;
            }
            if (Visible && _languageLoadingClock.ElapsedMilliseconds < LanguagePaintLeadMs)
            {
                if (_languageLoadingOverlay?.AnimationEnabled == true) _languageLoadingOverlay.Invalidate();
                return;
            }
            ApplyPendingLanguageChange(sender, e);
        }

        private void ApplyPendingLanguageChange(object sender, EventArgs e)
        {
            _languageChangeTimer?.Stop();
            string culture = _pendingLanguageCulture;
            if (culture == null || _preferencesClosed || IsDisposed || Disposing)
            {
                CompleteLanguageChange(restoreUi: false);
                return;
            }

            bool saveFailed = false;
            try
            {
                // Visible overlay must have received a paint before work.
                // Refresh is a targeted synchronous paint, never DoEvents.
                if (Visible && !_languageLoadingPainted) _languageLoadingOverlay?.Refresh();

                // Preserve the immediate, UICulture-only save. Do not commit
                // the other preferences/drafts the person is still editing.
                var settings = Properties.Settings.Default;
                try
                {
                    var property = settings.Properties[nameof(settings.UICulture)];
                    var value = new SettingsPropertyValue(property) { PropertyValue = culture, IsDirty = true };
                    var values = new SettingsPropertyValueCollection();
                    values.Add(value);
                    property.Provider.SetPropertyValues(settings.Context, values);
                    settings.UICulture = culture;
                    settings.PropertyValues[property.Name].IsDirty = false;
                }
                catch (Exception ex)
                {
                    saveFailed = true;
                    Log.Warn("Could not save UI language: " + ex.Message, "Localization");
                }
                if (!saveFailed)
                {
                    try { SR.SetCulture(culture); }
                    catch (Exception ex) { Log.Warn("Could not refresh localized controls: " + ex.Message, "Localization"); }
                }
            }
            catch (Exception ex)
            {
                saveFailed = true;
                Log.Warn("Could not complete language change: " + ex.Message, "Localization");
            }
            finally
            {
                // The current culture, including the fallback on failure,
                // controls the displayed selection. Restore input before
                // showing any modal error and resume lazy tab preparation.
                try
                {
                    if (!_preferencesClosed && !IsDisposed && !Disposing) InitLanguageCombo();
                }
                catch (Exception ex) { Log.Warn("Could not restore language selector: " + ex.Message, "Localization"); }
                finally
                {
                    // Keep very fast switches visible for a short, bounded
                    // interval. Slow work is never delayed further.
                    if (!saveFailed && Visible && !_preferencesClosed && !IsDisposed && !Disposing &&
                        _languageLoadingClock.ElapsedMilliseconds < LanguageMinimumVisibleMs &&
                        _languageChangeTimer != null)
                    {
                        _languageWorkFinished = true;
                        _languageLoadingOverlay?.Invalidate();
                        _languageChangeTimer.Start();
                    }
                    else CompleteLanguageChange(restoreUi: true);
                }
            }
            if (saveFailed && !_preferencesClosed && !IsDisposed && !Disposing)
                MessageBox.Show(this, SR.T("Language.SaveFailed"), SR.T("Text.Language"),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void CompleteLanguageChange(bool restoreUi)
        {
            if (_languageChangeTimer != null)
            {
                _languageChangeTimer.Stop();
                _languageChangeTimer.Tick -= LanguageChangeTick;
                _languageChangeTimer.Dispose();
                _languageChangeTimer = null;
            }
            bool active = _languageChanging;
            bool canRestore = restoreUi && !_preferencesClosed && !IsDisposed && !Disposing;
            try
            {
                if (active && canRestore && _sidebarShell != null && !_sidebarShell.IsDisposed)
                    _sidebarShell.Enabled = _languageShellWasEnabled;
            }
            finally
            {
                var overlay = _languageLoadingOverlay;
                _languageLoadingOverlay = null;
                _pendingLanguageCulture = null;
                _languageWorkFinished = false;
                _languageLoadingClock.Stop();
                if (overlay != null && !overlay.IsDisposed)
                {
                    overlay.Paint -= LanguageLoadingOverlayPaint;
                    try { overlay.Parent?.Controls.Remove(overlay); }
                    finally { overlay.Dispose(); }
                }
            }
            if (active && canRestore)
            {
                if (Visible && cmbLanguage != null && cmbLanguage.CanFocus) cmbLanguage.Focus();
                QueueTabActivation();
            }
        }

        private static readonly CaptureMode[] PreferenceHotkeyModes =
            { CaptureMode.image, CaptureMode.ocr, CaptureMode.live, CaptureMode.fix };

        private string[] PreferenceHotkeyKeys() => new[]
        {
            nameof(Properties.Settings.Default.HotkeyCapture),
            nameof(Properties.Settings.Default.HotkeyOcr),
            nameof(Properties.Settings.Default.HotkeyLive),
            nameof(Properties.Settings.Default.HotkeyCaptureFixed)
        };

        private HotkeySpec[] PreferenceHotkeyDefaults() =>
            new[] { DEF_HOTKEY_CAP, DEF_HOTKEY_OCR, DEF_HOTKEY_LIVE, DEF_HOTKEY_FIXED };

        private HotkeyPicker[] PreferenceHotkeyPickers() =>
            new[] { textBoxKiritori as HotkeyPicker, textBoxHotkeyCaptureOCR as HotkeyPicker,
                textBoxHotkeyLivePreview as HotkeyPicker, textBoxHotkeyCaptureFixed as HotkeyPicker };

        private string[] _globalHotkeyDraft;

        private string[] ReadPersistedPreferenceHotkeys()
        {
            var settings = Properties.Settings.Default;
            var defaults = PreferenceHotkeyDefaults();
            return PreferenceHotkeyKeys().Select((key, i) =>
                HotkeyUtil.ToText(HotkeyUtil.ParseOrDefault(settings[key] as string, defaults[i]))).ToArray();
        }

        private string[] ReadPreferenceHotkeys() => _globalHotkeyDraft ?? ReadPersistedPreferenceHotkeys();

        private bool HasGlobalHotkeyDraftChanges() => _globalHotkeyDraft != null &&
            !_globalHotkeyDraft.SequenceEqual(ReadPersistedPreferenceHotkeys(), StringComparer.OrdinalIgnoreCase);

        internal IEnumerable<Keys> PreferenceGlobalDraftKeys() =>
            ReadPreferenceHotkeys().Select((text, i) =>
                WindowShortcutMap.ToKeys(HotkeyUtil.ParseOrDefault(text, PreferenceHotkeyDefaults()[i])));

        private static bool HotkeyEq(string a, string b) =>
            string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

        private void ConfigurePreferenceHotkeyPickers()
        {
            _globalHotkeyDraft = ReadPersistedPreferenceHotkeys();
            var pickers = PreferenceHotkeyPickers();
            for (int i = 0; i < pickers.Length; i++)
            {
                int index = i;
                if (pickers[index] != null)
                    pickers[index].ValidateCandidate = candidate =>
                        ValidatePreferenceHotkeyCandidate(index, candidate);
            }
        }

        private string ValidatePreferenceHotkeyCandidate(int index, HotkeySpec candidate)
        {
            var current = ReadPreferenceHotkeys();
            var picked = HotkeyUtil.ToText(candidate);
            // Preserve existing legacy assignments until explicitly changed.
            if (HotkeyEq(picked, ReadPersistedPreferenceHotkeys()[index]) &&
                HotkeyEq(picked, current[index])) return null;
            if (!GlobalHotkeyPolicy.CanAssign(candidate))
                return SR.T("Hotkey.Capture.Reserved", "Use Ctrl or Alt with a key, or a supported function key. This key is reserved or unsupported.");
            if (current.Where((value, i) => i != index).Any(value => HotkeyEq(value, picked)))
                return SR.T("Hotkey.Capture.Duplicate", "This shortcut is already assigned.");
            var keyData = WindowShortcutMap.ToKeys(candidate);
            var map = _windowShortcutDraft ?? WindowShortcutMap.Current;
            if (keyData == Keys.Escape || WindowShortcutMap.IsFixedAnnotationKey(keyData) ||
                map.TryResolve(keyData, out _))
                return SR.T("Shortcut.WindowConflictGlobal", "This shortcut is used by a capture window operation.");
            return null;
        }

        private void SaveHotkeyFromPicker(CaptureMode mode, HotkeyPicker picker)
        {
            if (_loadingUi || picker?.Value == null || IsDisposed || Disposing) return;
            int index = Array.IndexOf(PreferenceHotkeyModes, mode);
            if (index < 0) return;
            var current = ReadPreferenceHotkeys();
            var picked = HotkeyUtil.ToText(picker.Value);
            if (HotkeyEq(picked, current[index])) return;
            var error = ValidatePreferenceHotkeyCandidate(index, picker.Value);
            if (!string.IsNullOrEmpty(error))
            {
                picker.SetFromText(current[index], PreferenceHotkeyDefaults()[index]);
                MessageBox.Show(this, error, "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _globalHotkeyDraft[index] = picked;
            RefreshDirtyState();
        }

        private static Form GetMainForm()
        {
            // 型名が "MainApplication" の開いているフォームを探す
            // （型に直接依存したくない場合に有効）
            foreach (Form f in Application.OpenForms)
            {
                if (f != null && f.GetType().Name == "MainApplication")
                    return f;
            }
            return null;
        }
        private void ExecCaptureHotkey()
        {

            var host = ResolveMain();
            if (host == null || host.IsDisposed) return;

            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    try { host.openScreen(); } catch { /* ignore */ }
                }));
            }
            catch { /* ignore */ }
        }
        private void ExecLiveHotkey()
        {

            var host = ResolveMain();
            if (host == null || host.IsDisposed) return;

            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    try { host.openScreenLive(); } catch { /* ignore */ }
                }));
            }
            catch { /* ignore */ }
        }
        private void ExecOcrHotkey()
        {

            var host = ResolveMain();
            if (host == null || host.IsDisposed) return;

            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    try { host.openScreenOCR(); } catch { /* ignore */ }
                }));
            }
            catch { /* ignore */ }
        }
        private void ExecFixedHotkey()
        {

            var host = ResolveMain();
            if (host == null || host.IsDisposed) return;

            try
            {
                this.BeginInvoke((Action)(() =>
                {
                    try { host.openScreenFixed(); }
                    catch (Exception ex)
                    {
                        Log.Debug($"Failed to open fixed capture window: {ex.Message}", "PrefForm");
                    }
                }));
            }
            catch { /* ignore */ }
        }
        private void ResetCaptureHotkeyToDefault() => ResetPreferenceHotkey(CaptureMode.image);
        private void ResetOcrHotkeyToDefault() => ResetPreferenceHotkey(CaptureMode.ocr);
        private void ResetLiveHotkeyToDefault() => ResetPreferenceHotkey(CaptureMode.live);
        private void ResetFixedHotkeyToDefault() => ResetPreferenceHotkey(CaptureMode.fix);

        private void ResetPreferenceHotkey(CaptureMode mode)
        {
            int selected = Array.IndexOf(PreferenceHotkeyModes, mode);
            if (selected < 0) return;
            var old = ReadPreferenceHotkeys();
            var values = (string[])old.Clone();
            var defaults = PreferenceHotkeyDefaults();
            var pickers = PreferenceHotkeyPickers();
            var pending = new Queue<int>();
            var visited = new HashSet<int>();
            pending.Enqueue(selected);
            while (pending.Count > 0)
            {
                int index = pending.Dequeue();
                if (!visited.Add(index)) continue;
                values[index] = HotkeyUtil.ToText(defaults[index]);
                for (int other = 0; other < values.Length; other++)
                    if (other != index && !visited.Contains(other) && HotkeyEq(values[index], values[other]))
                        pending.Enqueue(other);
            }
            var map = _windowShortcutDraft ?? WindowShortcutMap.Current;
            foreach (int index in visited)
            {
                if (map.TryResolve(WindowShortcutMap.ToKeys(defaults[index]), out _))
                {
                    MessageBox.Show(this, SR.T("Shortcut.WindowConflictGlobal", "This shortcut is used by a capture window operation."),
                        "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            _globalHotkeyDraft = values;
            foreach (int index in visited)
                pickers[index]?.SetFromText(values[index], defaults[index]);
            RefreshDirtyState();
        }

        private void LayoutInfoTabResponsive()
        {
            if (tlpInfoHeader == null || labelAppName == null || labelAppName.Parent == null) return;
            var columns = tlpInfoHeader.GetColumnWidths();
            var iconWidth = columns.Length > 0 ? columns[0] : picAppIcon.Width;
            var maxWidth = Math.Max(120, tlpInfoHeader.ClientSize.Width - iconWidth - tlpInfoHeader.Padding.Horizontal);
            foreach (Control c in labelAppName.Parent.Controls)
            {
                var limit = new Size(maxWidth, 0);
                if (c.MaximumSize != limit) c.MaximumSize = limit;
            }
        }

        private static void SuspendLanguageLayouts(Control control, List<Control> suspended)
        {
            if (control == null || control.IsDisposed || !control.HasChildren) return;
            control.SuspendLayout();
            suspended.Add(control);
            foreach (Control child in control.Controls) SuspendLanguageLayouts(child, suspended);
        }

        private void SafeApplyTextsAndLayout()
        {
            // 破棄/未作成中は抜ける
            if (this.IsDisposed || !this.IsHandleCreated) return;

            // UI スレッドに移送（CultureChanged は別スレッド発火の可能性がある）
            if (this.InvokeRequired)
            {
                try { this.BeginInvoke((Action)SafeApplyTextsAndLayout); } catch { }
                return;
            }

            try
            {
                // ここまで来れば UI は出来上がっている
                // FontChanged and TextChanged on nested AutoSize panels can
                // cause hundreds of redundant layouts. Suspend every existing
                // container for this transaction, then settle geometry once.
                var suspended = new List<Control>();
                try
                {
                    if (_languageChanging) SuspendLanguageLayouts(this, suspended);
                    UiFont.RefreshTree(this);
                    RefreshAdvancedUiFont();
                    Localizer.Apply(this);
                    ApplyDynamicTextsSafe();
                    SyncSidebarSelection();
                    RefreshOcrAutoLabel();
                    RefreshPreparedPageTexts();
                    RefreshThemeChoices();
                }
                finally
                {
                    for (int i = suspended.Count - 1; i >= 0; --i)
                    {
                        if (suspended[i].IsDisposed) continue;
                        try { suspended[i].ResumeLayout(true); }
                        catch (Exception ex) { Log.Warn("Could not resume localized layout: " + ex.Message, "Localization"); }
                    }
                }
                LayoutInfoTabResponsiveSafe();
            }
            catch { /* ここで握りつぶすよりログに出す方がよければ適宜 */ }
        }

        // =========================================================
        // =================== Helpers (UI) ========================
        // =========================================================
        private void InitLanguageCombo()
        {
            _initLang = true;
            cmbLanguage.SelectedIndexChanged -= cmbLanguage_SelectedIndexChanged;
            cmbLanguage.BeginUpdate();
            try
            {
                cmbLanguage.Items.Clear();
                cmbLanguage.DisplayMember = nameof(LangItem.Text);
                cmbLanguage.Items.Add(new LangItem { Text = "English (en)", Culture = "en" });
                if (SatelliteBootstrapper.JapaneseAvailable)
                    cmbLanguage.Items.Add(new LangItem { Text = "日本語 (ja)", Culture = "ja" });

                // Display the language actually in use, including runtime
                // fallback; don't rewrite the saved language on startup.
                var active = SatelliteBootstrapper.EffectiveCulture(CultureInfo.CurrentUICulture.Name).Name;
                cmbLanguage.SelectedIndex = active == "ja" && cmbLanguage.Items.Count > 1 ? 1 : 0;
            }
            finally
            {
                cmbLanguage.EndUpdate();
                cmbLanguage.SelectedIndexChanged += cmbLanguage_SelectedIndexChanged;
                _initLang = false;
            }
        }

        private void UpdateVersionLabel()
        {
            var asm = Assembly.GetExecutingAssembly();
            if (chkIncludePrereleases != null && toolTip1 != null)
                toolTip1.SetToolTip(chkIncludePrereleases, SR.T("Update.ChannelTip"));
            var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                        ?? Application.ProductVersion;
            var buildDate = GetAssemblyWriteTime(asm);

            if (labelVersion != null && !labelVersion.IsDisposed)
                labelVersion.Text = SR.F("Update.VersionFormat", "Version {0}", infoVer);
            if (labelBuildDate != null && !labelBuildDate.IsDisposed)
                labelBuildDate.Text = SR.F("Update.BuildDateFormat", "Build date: {0:d}", buildDate);
        }

        private static void OpenSettingsStartupApps()
        {
            const string uri = "ms-settings:startupapps";
            try
            {
                Process.Start(new ProcessStartInfo { FileName = uri, UseShellExecute = true });
            }
            catch
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = uri,
                        UseShellExecute = true
                    });
                }
                catch
                {
                    MessageBox.Show(
                        SR.T("Startup.OpenSettingsFailed", "Could not open Windows Settings.\nPlease open 'Settings > Apps > Startup' manually and enable Kiritori."),
                        SR.T("Startup.SettingsTitle", "Startup Settings"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
        }

        private void OpenStartupFolderOrSelectLink()
        {
            try
            {
                string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                string lnk = Path.Combine(startupDir, Application.ProductName + ".lnk");

                if (File.Exists(lnk))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{lnk}\"",
                        UseShellExecute = true
                    });
                }
                else
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = startupDir,
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    SR.T("Startup.OpenFolderFailed", "Could not open Startup folder.") + "\n" + ex.Message,
                    SR.T("Startup.FolderTitle", "Startup Folder"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static void SetStartupShortcut(bool enable)
        {
            string startupDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            string shortcutPath = Path.Combine(startupDir, Application.ProductName + ".lnk");
            if (!enable) { if (File.Exists(shortcutPath)) File.Delete(shortcutPath); return; }

            string targetPath = Application.ExecutablePath;
            Type t = Type.GetTypeFromCLSID(new Guid("72C24DD5-D70A-438B-8A42-98424B88AFB8")); // WScript.Shell
            object shell = Activator.CreateInstance(t);
            object shortcut = t.InvokeMember("CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod, null, shell,
                new object[] { shortcutPath });
            try
            {
                t.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { targetPath });
                t.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(targetPath) });
                t.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { targetPath + ",0" });
                t.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_installingManagedUpdate && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; // Windows uses this HWND for the update consent dialog.
                return;
            }
            // 最初にスキップ判定（ここで終わればダイアログは出ない）
            if (AppShutdown.ExitConfirmed)
            {
                base.OnFormClosing(e);
                return;
            }
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                base.OnFormClosing(e);
                return;
            }

            // The short queued language transaction owns this window until it
            // has either persisted or restored the prior selection.
            if (_languageChanging && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                return;
            }

            if (_isDirty)
            {
                var r = MessageBox.Show(
                    SR.T("Text.ConfirmSaveChanges", "Do you want to save the changes?"),
                    SR.T("Text.ConfirmSaveChangesTitle", "Unsaved Changes"),
                    MessageBoxButtons.YesNoCancel,
                    MessageBoxIcon.Question
                );

                if (r == DialogResult.Cancel)
                {
                    e.Cancel = true;
                    return; // baseは呼ばない
                }

                using (SuppressDirtyScope())
                {
                    if (r == DialogResult.Yes)
                    {
                        if (!TrySaveSettingsAndUpdateBaseline())
                        {
                            e.Cancel = true;
                            return;
                        }
                    }
                    else // No = 破棄
                    {
                        Properties.Settings.Default.Reload();
                        _baselineHash = SettingsDirtyTracker.ComputeSettingsHash();
                        _baselineMap = SettingsDirtyTracker.BuildSettingsSnapshotMap();
                        _isDirty = false;
                        UpdateDirtyUI();
                    }
                }
                // ここまで来たら継続して閉じる
            }

            base.OnFormClosing(e);
        }


        // =========================================================
        // =================== Helpers (General) ===================
        // =========================================================
        private static bool IsInDesignMode()
        {
            if (LicenseManager.UsageMode == LicenseUsageMode.Designtime) return true;
            var exe = Application.ExecutablePath ?? string.Empty;
            return exe.EndsWith("devenv.exe", StringComparison.OrdinalIgnoreCase)
                || exe.EndsWith("Blend.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static Bitmap ScaleBitmap(Image src, int w, int h)
        {
            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return bmp;
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new System.Drawing.Drawing2D.GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void ApplyDynamicTextsSafe()
        {
            // 破棄・ハンドル未作成は何もしない
            if (IsDisposed || !IsHandleCreated) return;

            // 別スレッド発火（CultureChanged など）に備えて UI スレッドへ
            if (InvokeRequired) { try { BeginInvoke((Action)ApplyDynamicTextsSafe); } catch { } return; }

            // タイトル
            Text = string.Format("{0} - {1}", SR.T("App.Name", "Kiritori"), SR.T("PrefForm.Title", "Preferences"));
            if (btnSaveSettings != null && !btnSaveSettings.IsDisposed)
            {
                _saveButtonDefaultText = SR.T("Text.BtnSave", "Save");
            }
            // MSIX/非MSIXで変わるボタン
            if (btnOpenStartupSettings != null && !btnOpenStartupSettings.IsDisposed)
            {
                btnOpenStartupSettings.Text = PackagedHelper.IsPackaged()
                    ? SR.T("Text.BtnStartupSetting", "Startup settings")
                    : SR.T("Text.BtnStartupFolder", "Open Startup folder");
            }

            // // 起動管理の説明＆ツールチップ（あれば）
            // if (labelStartupInfo != null && !labelStartupInfo.IsDisposed && toolTip1 != null)
            // {
            //     if (PackagedHelper.IsPackaged())
            //     {
            //         labelStartupInfo.Text = SR.T("Text.StartupManaged", "Startup is managed by Windows.");
            //         toolTip1.SetToolTip(labelStartupInfo, SR.T("Text.StartupManagedTip", "Settings > Apps > Startup"));
            //     }
            //     // 非 MSIX側の表示は必要ならここに
            // }

            // バージョン/ビルド日（ファイルの更新時刻を採用：再現性◎）
            UpdateVersionLabel();

            if (labelCopyRight != null && !labelCopyRight.IsDisposed)
                labelCopyRight.Text = "© 2013–" + DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);

            // 最後にレイアウト
            LayoutInfoTabResponsiveSafe();
            UpdateDirtyUI();
        }

        // Dirty 設定を抑制するスコープヘルパ
        private IDisposable SuppressDirtyScope()
        {
            _suppressDirty++;
            return new ActionOnDispose(delegate { _suppressDirty--; });
        }

        private sealed class ActionOnDispose : IDisposable
        {
            private readonly Action _a; public ActionOnDispose(Action a) { _a = a; }
            public void Dispose() { if (_a != null) _a(); }
        }
        private void WireAdvancedDirtyEvents()
        {
            if (_gridSettings == null || _gridSettings.IsDisposed) return;

            // 既存ハンドラの二重登録を避けるため一旦外す
            _gridSettings.CellValueChanged -= OnAdvCellValueChanged;
            _gridSettings.CurrentCellDirtyStateChanged -= OnAdvCurrentCellDirtyStateChanged;
            _gridSettings.CellEndEdit -= OnAdvCellEndEdit;
            _gridSettings.EditingControlShowing -= OnAdvEditingControlShowing;

            // 値が変わったら Dirty
            _gridSettings.CellValueChanged += OnAdvCellValueChanged;
            _gridSettings.CellEndEdit += OnAdvCellEndEdit;

            // チェックボックス等は Commit が必要
            _gridSettings.CurrentCellDirtyStateChanged += OnAdvCurrentCellDirtyStateChanged;

            // テキスト編集中にも（確定前に）Dirty表示したい場合
            _gridSettings.EditingControlShowing += OnAdvEditingControlShowing;
        }

        private void UpdateDirtyUI()
        {
            // UIスレッド保証
            if (this.IsHandleCreated && this.InvokeRequired)
            {
                try { BeginInvoke(new Action(UpdateDirtyUI)); } catch { /* フォーム終了中 */ }
                return;
            }

            if (IsDisposed) return;
            if (!EnsureSavedUiInitialized()) return;

            // フォームタイトルの " *" 管理（nullセーフ）
            var title = this.Text ?? string.Empty;
            bool hasMark = title.EndsWith(" *", StringComparison.Ordinal);

            // Saveボタンの有効・無効
            btnSaveSettings.Enabled = _isDirty;

            if (_isDirty)
            {
                if (!hasMark) this.Text = title + " *";

                // Dirtyになったら即「通常表示」に戻す
                btnSaveSettings.Text = _saveButtonDefaultText;
                // 進行中の「Saved ✓」復帰タイマーは止める
                _savedResetTimer.Stop();
            }
            else
            {
                if (hasMark && title.Length >= 2)
                    this.Text = title.Substring(0, title.Length - 2);

                // 保存直後の軽いフィードバック
                btnSaveSettings.Text = _saveButtonDefaultText + " ✓";
                btnSaveSettings.Enabled = false;
                _savedResetTimer.Stop();
                _savedResetTimer.Start();
            }
        }

        private static DateTime GetAssemblyWriteTime(Assembly asm)
        {
            try { return File.GetLastWriteTime(asm.Location); }
            catch { return DateTime.Now; }
        }

        private void LayoutInfoTabResponsiveSafe()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { try { BeginInvoke((Action)LayoutInfoTabResponsiveSafe); } catch { } return; }

            LayoutInfoTabResponsive();
        }
        // === Settings のスナップショット（ハッシュ）を作る ===
        static void DumpControlBindings(Form f)
        {
            Log.Debug("=== Control Bindings to Settings ===", "PrefForm");
            void Walk(Control c)
            {
                foreach (Binding b in c.DataBindings)
                {
                    if (object.ReferenceEquals(b.DataSource, Kiritori.Properties.Settings.Default))
                        Log.Debug($"- {c.Name}.{b.PropertyName} <= {b.BindingMemberInfo.BindingField}", "PrefForm");
                }
                foreach (Control child in c.Controls) Walk(child);
                if (f.MainMenuStrip != null)
                    foreach (ToolStripItem it in f.MainMenuStrip.Items)
                        ; // （メニューに設定バインドしてなければスキップでOK）
            }
            Walk(f);
        }
        private static Task RunStaAsync(Action action)
        {
            var tcs = new TaskCompletionSource<object>();
            var th = new Thread(() =>
            {
                try { action(); tcs.SetResult(null); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
            return tcs.Task;
        }
        private static string HotkeyTextForDisplay(string stored, HotkeySpec fallback, bool addSpaces = true)
        {
            var spec = Kiritori.Helpers.HotkeyUtil.ParseOrDefault(stored, fallback);
            var s = Kiritori.Helpers.HotkeyUtil.ToText(spec);  // 例: "Ctrl+Shift+5"
            return addSpaces ? s.Replace("+", " + ") : s;
        }

        // =========================================================
        // ================== Nested UI Controls ===================
        // =========================================================

        internal static class AppShutdown
        {
            public static bool ExitConfirmed; // 終了確認/未保存処理は済んだ
        }
    }
}



