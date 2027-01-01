using Kiritori.Helpers;
using Kiritori.Views.Controls;
using Kiritori.Services.Ocr;
using Kiritori.Services.History;
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Kiritori.Services.Logging;
using System.IO;
using System.Globalization;

namespace Kiritori
{
    partial class PrefForm
    {
        private bool _advancedBuilt;
        private bool _extensionsBuilt;
        private bool _shortcutsBuilt;
        private bool _historyBuilt;
        private bool _appearanceBuilt;
        private bool _captureBuilt;
        private bool _recordingBuilt;
        private System.ComponentModel.IContainer components = null;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DisposePreferencesSubscriptions();
                DisposeSettingsIcons();
                UnhookSettingsEvents();
                DisposeHistoryTabResources();
                DisposeLogTab();
                if (components != null) components.Dispose();
            }
            base.Dispose(disposing);
        }

        // ==== Presets for Background / Hover ====
        private readonly (string Name, Color Color, int Alpha)[] _bgPresets = new[]
        {
            ("Transparent (0%)", Color.Black, 0),
            ("Dark (30%)",       Color.Black, 30),
            ("Dark (60%)",       Color.Black, 60),
            ("Light (30%)",      Color.White, 30),
            ("Light (60%)",      Color.White, 60),
        };

        private readonly (string Name, Color Color, int Alpha)[] _hoverPresets = new[]
        {
            ("Red",     Color.Red,     100),
            ("Cyan",    Color.Cyan,    100),
            ("Green",   Color.Lime,    100),
            ("Yellow",  Color.Yellow,  100),
            ("Magenta", Color.Magenta, 100),
            ("Blue",    Color.Blue,    100),
            ("Orange",  Color.Orange,  100),
            ("Black",   Color.Black,   100),
            ("White",   Color.White,   100),
        };
        // ロード中ガード
        private bool _loadingUi = false;

        // 末尾に付ける「カスタム」表示名（お好みで変更可）
        private static string CustomPresetName => SR.T("ColorPreset.Custom", "(Custom)");

        private string[] BackgroundPresetLabels() => _bgPresets.Select(p =>
            p.Alpha == 0 ? SR.T("ColorPreset.Transparent", "Transparent (0%)") :
            p.Color.ToArgb() == Color.Black.ToArgb()
                ? SR.F("ColorPreset.Dark", "Dark ({0}%)", p.Alpha)
                : SR.F("ColorPreset.Light", "Light ({0}%)", p.Alpha)).ToArray();

        private string[] HoverPresetLabels() => _hoverPresets.Select(p =>
            SR.T("Annotation.Color." + p.Name, p.Name)).ToArray();

        private void RefreshAppearancePresetTexts()
        {
            if (cmbBgPreset != null && !cmbBgPreset.IsDisposed)
                PopulateOnePresetCombo(cmbBgPreset, BackgroundPresetLabels());
            if (cmbHoverPreset != null && !cmbHoverPreset.IsDisposed)
                PopulateOnePresetCombo(cmbHoverPreset, HoverPresetLabels());
            SelectPresetComboFromSettings();
        }


        // ========= Common ==========
        private TabControl tabControl;
        private ToolTip toolTip1;

        // ========= General ==========
        private TabPage tabGeneral;

        // Application Settings
        private GroupBox grpAppSettings;
        private Label labelLanguage;
        private ComboBox cmbLanguage;
        private Label labelOCRLanguage;
        private ComboBox cmbOCRLanguage;
        private Label labelStartup;
        private CheckBox chkRunAtStartup;
        private Button btnOpenStartupSettings;
        // private Label labelStartupInfo;
        private Label labelHistory;
        private NumericUpDown textBoxHistory;

        // Hotkeys
        private GroupBox grpHotkey;
        private Label labelHotkeyCapture;
        private TextBox textBoxKiritori;            // Capture (existing)
        private Label labelHotkeyCaptureOCR;
        private TextBox textBoxHotkeyCaptureOCR;
        private Label labelHotkeyLivePreview;       // Live Preview
        private TextBox textBoxHotkeyLivePreview;
        private Label labelHotkeyCaptureFixed;       // Capture at fixed size
        private TextBox textBoxHotkeyCaptureFixed;
        private Label labelHotkeyCapturePrev;       // Capture at previous region
        private TextBox textBoxCapturePrev;

        // ========= Appearance ==========
        private TabPage tabAppearance;
        private TabPage tabCapture;
        private TabPage tabRecording;

        // Capture settings（簡素化）
        private GroupBox grpCaptureSettings;
        private CheckBox chkScreenGuide;   // show guide lines
        private CheckBox chkTrayNotify;    // notify on capture
        private CheckBox chkTrayNotifyOCR;    // notify on capture
        // private CheckBox chkPlaySound;     // play sound on capture
        private Label labelBgPreset;
        private ComboBox cmbBgPreset;
        private AlphaPreviewPanel previewBg;

        // Window settings（プリセット＋不透明度統合）
        private GroupBox grpWindowSettings;
        private CheckBox chkWindowShadow;
        private CheckBox chkAfloat;
        private CheckBox chkHighlightOnHover;
        private CheckBox chkShowOverlay;
        private Label labelHoverPreset;
        private ComboBox cmbHoverPreset;
        private Label labelHoverThickness;
        private NumericUpDown numHoverThickness;
        private AlphaPreviewPanel previewHover; // 透過は 100% 固定
        private Label labelDefaultOpacity;
        private TrackBar trackbarDefaultOpacity;
        private Label labelDefaultOpacityVal;
        private GroupBox grpLivePreview;
        private CheckBox chkLiveShowStats;
        private Label lblLiveCaptureBackend;
        private ComboBox cmbLiveCaptureBackend;
        private Label lblSaveFolder, lblGifMax;
        private TextBox txtSaveFolder;
        private Button btnBrowseSaveFolder, btnClearSaveFolder;
        private NumericUpDown numGifMax;
        private ToolTip tips;
        private Label lblGifFps, lblGifOptimize, lblGifWidth;
        private NumericUpDown numGifFps;
        private NumericUpDown numGifWidth;
        private CheckBox chkGifOptimize;

        // ========= Shortcuts ==========
        private TabPage tabShortcuts;


        // ========= Advanced ==========
        private TabPage tabAdvanced;
        // ========= Logs ==========
        private TabPage tabLogs;
        // ========= Extensions ==========
        private TabPage tabExtensions;

        // ========= History ==========
        private TabPage tabHistory;

        // ========= Info ==========
        private TabPage tabUpdates;
        private TableLayoutPanel tlpInfoHeader;
        private GroupBox grpOnAppLaunch;
        private PictureBox picAppIcon;
        private Label labelAppName;
        private Label labelVersion;
        private Label labelBuildDate;
        private Button btnCheckForUpdates;
        private CheckBox chkIncludePrereleases;
        private Label labelUpdateStatus;
        private Label labelSign;
        private Label labelCopyRight;
        private SettingsExternalLinkButton labelLinkWebsite;
        private LinkLabel labelLinkLicenses;
        private CheckBox chkOpenMenuOnAppStart;


        // ========= Bottom Buttons ==========
        private TableLayoutPanel bottomBar;
        private FlowLayoutPanel leftButtons;
        private FlowLayoutPanel rightButtons;
        private Button btnCancelSettings;
        private Button btnSaveSettings;
        private SettingsSidebarActionButton btnExitAppLeft;

        // ========= Initialize =========
        private void InitializeComponent()
        {
            this.components = new System.ComponentModel.Container();

            this.toolTip1 = new ToolTip(this.components);

            // ---- Form basics ----
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            this.AutoScaleMode = AutoScaleMode.Dpi;
            UiFont.Bind(this, 10f);
            this.ClientSize = new Size(940, 700);
            this.MinimumSize = new Size(680, 500);
            this.StartPosition = FormStartPosition.CenterScreen;
            this.Text = "Kiritori - Preferences";
            try { _settingsWindowIcon = (Icon)Properties.Resources.AppIcon.Clone(); this.Icon = _settingsWindowIcon; } catch { /* ignore if missing */ }

            // =========================================================
            // ① TabControl（先に作る）
            // =========================================================
            this.tabControl = new SidebarPageHost { Dock = DockStyle.Fill, TabStop = false };
            this.tabGeneral = NewPreferencePage("General", "Tab.General");
            this.tabCapture = NewPreferencePage("Capture", "Nav.Capture");
            this.tabAppearance = NewPreferencePage("Window & display", "Nav.Window");
            this.tabRecording = NewPreferencePage("Recording & GIF", "Nav.Recording");
            this.tabShortcuts = NewPreferencePage("Shortcuts", "Tab.Shortcut");
            this.tabHistory = NewPreferencePage("History", "Tab.History");
            this.tabExtensions = NewPreferencePage("Additional modules", "Nav.Modules");
            this.tabUpdates = NewPreferencePage("Updates", "Tab.Updates");
            this.tabAdvanced = NewPreferencePage("Advanced", "Nav.Advanced");
            this.tabLogs = NewPreferencePage("Logs", "Tab.Logs");
            this.tabControl.TabPages.AddRange(new TabPage[]
            {
                this.tabGeneral, this.tabCapture, this.tabAppearance, this.tabRecording,
                this.tabShortcuts, this.tabHistory, this.tabExtensions, this.tabUpdates,
                this.tabAdvanced, this.tabLogs
            });
            InitializeTabActivation();

            // =========================================================
            // ② Bottom bar（Exit 左 / Cancel & Save 右）
            // =========================================================
            this.bottomBar = new TableLayoutPanel
            {
                Height = 38,
                Padding = new Padding(6),
                ColumnCount = 3,
                Dock = DockStyle.Top,
                AutoSize = false
            };
            this.bottomBar.Margin = new Padding(0);
            this.bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            this.bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            this.bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            // this.bottomBar.Paint += (s, e) =>
            // {
            //     e.Graphics.DrawLine(SystemPens.ControlLight, 0, 0, this.bottomBar.Width, 0);
            // };
            this.leftButtons = new FlowLayoutPanel
            {
                // FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0),
                Margin = new Padding(0),
            };

            this.btnExitAppLeft = new SettingsSidebarActionButton
            {
                Text = "Exit app",
                Icon = UiIconKind.Exit,
                Height = 36,
                Width = 184,
                Tag = "loc:Nav.ExitApp"
            };
            this.btnExitAppLeft.Click += new EventHandler(this.btnExitApp_Click);
            this.leftButtons.Controls.Add(this.btnExitAppLeft);

            this.rightButtons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0),
                Margin = new Padding(0),
            };
            this.btnCancelSettings = new SettingsActionButton
            {
                Text = "Cancel",
                AutoSize = true,
                Margin = new Padding(6, 0, 0, 0),
                Tag = "loc:Text.BtnCancel"
            };
            this.btnCancelSettings.Click += new EventHandler(this.btnCancelSettings_Click);

            this.btnSaveSettings = new SettingsActionButton
            {
                PrimaryAction = true,
                Text = "Save",
                AutoSize = true,
                Margin = new Padding(0),
                Tag = "loc:Text.BtnSave"
            };
            this.btnSaveSettings.Click += new EventHandler(this.btnSaveSettings_Click);

            this.rightButtons.Controls.Add(this.btnSaveSettings);
            this.rightButtons.Controls.Add(this.btnCancelSettings);

            var spacer = new Panel { Dock = DockStyle.Fill };

            this.bottomBar.Controls.Add(this.leftButtons, 0, 0);
            this.bottomBar.Controls.Add(spacer, 1, 0);
            this.bottomBar.Controls.Add(this.rightButtons, 2, 0);

            // =========================================================
            // ③ ルートの shell（フォーム余白はここで持つ）
            // =========================================================
            // =========================================================
            // General タブ（縦積みレイアウト）
            // =========================================================
            this.tabGeneral.SuspendLayout();
            var stackGeneral = NewStack();
            stackGeneral.Dock = DockStyle.Top;
            stackGeneral.AutoSize = true;
            stackGeneral.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            stackGeneral.SuspendLayout();
            this.tabGeneral.Controls.Add(stackGeneral);

            // Application Settings
            this.grpAppSettings = NewGroup("Application Settings");
            this.grpAppSettings.Tag = "loc:Text.AppSetting";
            var tlpApp = NewGrid(3, 3);
            tlpApp.SuspendLayout();

            this.labelLanguage = NewSettingLabel("Language");
            this.labelLanguage.Tag = "loc:Text.Language";
            this.cmbLanguage = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
            this.cmbLanguage.Items.AddRange(new object[] { "English (en)", "日本語 (ja)" });
            this.cmbLanguage.SelectedIndex = 0;

            this.labelOCRLanguage = NewSettingLabel("OCR Language");
            this.labelOCRLanguage.Tag = "loc:Setting.Display.OcrLanguage";
            this.cmbOCRLanguage = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill};

            PopulateOcrLanguageCombo();
            RestoreOcrLanguageSelection();
            this.cmbOCRLanguage.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingUi) return;          // 初期化中は無視
                SaveOcrLanguageSelection();
            };

            this.labelStartup = NewSettingLabel("Startup");
            this.labelStartup.Tag = "loc:Text.Startup";
            var flowStartup = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
            this.chkRunAtStartup = new SettingsToggle { Text = "Run at startup", AutoSize = true, Enabled = false, Tag = "loc:Text.Runatstartup" };
            this.btnOpenStartupSettings = new SettingsActionButton { Text = "Open Startup", AutoSize = true, Tag = "loc:Text.BtnStartupFolder" };
            this.btnOpenStartupSettings.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            this.btnOpenStartupSettings.Click += new EventHandler(this.btnOpenStartupSettings_Click);
            // this.labelStartupInfo = new Label { AutoSize = true, ForeColor = SettingsPalette.Muted, Text = "Startup is managed by Windows.", Dock = DockStyle.Fill };
            // this.toolTip1.SetToolTip(this.labelStartupInfo, "Settings > Apps > Startup");
            flowStartup.Controls.Add(this.chkRunAtStartup);
            flowStartup.Controls.Add(this.btnOpenStartupSettings);

            this.labelHistory = NewSettingLabel("History limit");
            this.labelHistory.Tag = "loc:Text.HistoryLimit";
            this.textBoxHistory = new NumericUpDown
            {
                Minimum = 0,
                Maximum = 100,
                Value = 20,
                Anchor = AnchorStyles.Left,
                Dock = DockStyle.Fill
            };
            this.textBoxHistory.AutoSize = true;
            this.textBoxHistory.MaximumSize = new Size(120, 0);

            tlpApp.Controls.Add(this.labelLanguage, 0, 0);
            tlpApp.Controls.Add(this.cmbLanguage, 1, 0);

            tlpApp.Controls.Add(this.labelOCRLanguage, 0, 1);
            tlpApp.Controls.Add(this.cmbOCRLanguage, 1, 1);

            tlpApp.Controls.Add(this.labelStartup, 0, 2);
            var flowStack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            flowStack.Controls.Add(flowStartup);
            tlpApp.Controls.Add(flowStack, 1, 2);

            tlpApp.Controls.Add(this.labelHistory, 0, 3);
            tlpApp.Controls.Add(this.textBoxHistory, 1, 3);

            tlpApp.ResumeLayout(false);
            this.grpAppSettings.Controls.Add(tlpApp);

            // Hotkeys（上マージンで間隔）
            this.grpHotkey = NewGroup("Hotkeys");
            this.grpHotkey.Tag = "loc:Text.Hotkeys";
            SetQuietSection(this.grpHotkey);
            LimitShortcutSectionWidth(this.grpHotkey);


            var tlpHot = NewShortcutGrid(5);
            tlpHot.SuspendLayout();
            AddShortcutTableHeader(tlpHot);
            this.labelHotkeyCapture = NewSettingLabel("Image capture");
            this.labelHotkeyCapture.Tag = "loc:Text.ImageCapture";
            // this.textBoxKiritori = new TextBox
            // {
            //     Enabled = false,
            //     Width = 160,
            //     Text = "Ctrl + Shift + 5",
            //     Dock = DockStyle.Fill
            // };
            this.labelHotkeyCaptureOCR = NewSettingLabel("OCR capture");
            this.labelHotkeyCaptureOCR.Tag = "loc:Text.OCRCapture";

            this.labelHotkeyLivePreview = NewSettingLabel("Live preview");
            this.labelHotkeyLivePreview.Tag = "loc:Text.LivePreview";

            this.labelHotkeyCaptureFixed = NewSettingLabel("Capture at fixed size");
            this.labelHotkeyCaptureFixed.Tag = "loc:Text.CaptureFixed";

            this.textBoxKiritori = new HotkeyPicker { ReadOnly = true, Width = 160 };
            ((HotkeyPicker)this.textBoxKiritori).SetFromText(
                Properties.Settings.Default.HotkeyCapture, DEF_HOTKEY_CAP);
            ((HotkeyPicker)this.textBoxKiritori).HotkeyPicked += (s, e) =>
            {
                SaveHotkeyFromPicker(CaptureMode.image, (HotkeyPicker)this.textBoxKiritori);
            };

            this.textBoxHotkeyCaptureOCR = new HotkeyPicker { ReadOnly = true, Width = 160 };
            ((HotkeyPicker)this.textBoxHotkeyCaptureOCR).SetFromText(
                Properties.Settings.Default.HotkeyOcr, DEF_HOTKEY_OCR);
            ((HotkeyPicker)this.textBoxHotkeyCaptureOCR).HotkeyPicked += (s, e) =>
            {
                SaveHotkeyFromPicker(CaptureMode.ocr, (HotkeyPicker)this.textBoxHotkeyCaptureOCR);
            };

            this.textBoxHotkeyLivePreview = new HotkeyPicker { ReadOnly = true, Width = 160 };
            ((HotkeyPicker)this.textBoxHotkeyLivePreview).SetFromText(
                Properties.Settings.Default.HotkeyLive, DEF_HOTKEY_LIVE);
            ((HotkeyPicker)this.textBoxHotkeyLivePreview).HotkeyPicked += (s, e) =>
            {
                SaveHotkeyFromPicker(CaptureMode.live, (HotkeyPicker)this.textBoxHotkeyLivePreview);
            };

            this.textBoxHotkeyCaptureFixed = new HotkeyPicker { ReadOnly = true, Width = 160 };
            ((HotkeyPicker)this.textBoxHotkeyCaptureFixed).SetFromText(
                Properties.Settings.Default.HotkeyCaptureFixed, DEF_HOTKEY_FIXED);
            ((HotkeyPicker)this.textBoxHotkeyCaptureFixed).HotkeyPicked += (s, e) =>
            {
                SaveHotkeyFromPicker(CaptureMode.fix, (HotkeyPicker)this.textBoxHotkeyCaptureFixed);
            };

            var btnResetCap = new SettingsActionButton { Text = "Reset", AutoSize = true };
            btnResetCap.Tag = "loc:Text.ResetDefault";
            btnResetCap.Click += (s, e) => ResetCaptureHotkeyToDefault();

            var btnResetOcr = new SettingsActionButton { Text = "Reset", AutoSize = true };
            btnResetOcr.Tag = "loc:Text.ResetDefault";
            btnResetOcr.Click += (s, e) => ResetOcrHotkeyToDefault();

            var btnResetLive = new SettingsActionButton { Text = "Reset", AutoSize = true };
            btnResetLive.Tag = "loc:Text.ResetDefault";
            btnResetLive.Click += (s, e) => ResetLiveHotkeyToDefault();

            var btnResetFixed = new SettingsActionButton { Text = "Reset", AutoSize = true };
            btnResetFixed.Tag = "loc:Text.ResetDefault";
            btnResetFixed.Click += (s, e) => ResetFixedHotkeyToDefault();

            var btnExecCap = new SettingsActionButton { Text = "Exec", AutoSize = true };
            btnExecCap.Tag = "loc:Text.ExecDefault";
            btnExecCap.Click += (s, e) => ExecCaptureHotkey();

            var btnExecOcr = new SettingsActionButton { Text = "Exec", AutoSize = true };
            btnExecOcr.Tag = "loc:Text.ExecDefault";
            btnExecOcr.Click += (s, e) => ExecOcrHotkey();

            var btnExecLive = new SettingsActionButton { Text = "Exec", AutoSize = true };
            btnExecLive.Tag = "loc:Text.ExecDefault";
            btnExecLive.Click += (s, e) => ExecLiveHotkey();

            var btnExecFixed = new SettingsActionButton { Text = "Exec", AutoSize = true };
            btnExecFixed.Tag = "loc:Text.ExecDefault";
            btnExecFixed.Click += (s, e) => ExecFixedHotkey();

            this.labelHotkeyCapturePrev = NewSettingLabel("Capture at previous region");
            this.labelHotkeyCapturePrev.Tag = "loc:Text.PreviousCapture";
            this.textBoxCapturePrev = new TextBox { Enabled = false, Width = 160, Text = "(disabled)" };

            AddGlobalShortcutRow(tlpHot, 1, labelHotkeyCapture, (HotkeyPicker)textBoxKiritori, btnResetCap, btnExecCap);
            AddGlobalShortcutRow(tlpHot, 2, labelHotkeyCaptureOCR, (HotkeyPicker)textBoxHotkeyCaptureOCR, btnResetOcr, btnExecOcr);
            AddGlobalShortcutRow(tlpHot, 3, labelHotkeyLivePreview, (HotkeyPicker)textBoxHotkeyLivePreview, btnResetLive, btnExecLive);
            AddGlobalShortcutRow(tlpHot, 4, labelHotkeyCaptureFixed, (HotkeyPicker)textBoxHotkeyCaptureFixed, btnResetFixed, btnExecFixed);
            tlpHot.ResumeLayout(false);
            this.grpHotkey.Controls.Add(tlpHot);

            // stack へ追加
            stackGeneral.Controls.Add(this.grpAppSettings, 0, 1);
            stackGeneral.ResumeLayout(false);
            this.tabGeneral.ResumeLayout(false);

            // =========================================================
            // Appearance タブ（ラジーロード：選択時に BuildAppearanceTab() で構築）
            // =========================================================

            // =========================================================
            // Shortcuts タブ（縦積み）
            // =========================================================

            // =========================================================
            // Advanced タブ（プレースホルダ）
            // =========================================================
            // BuildAdvancedTab();
            // =========================================================
            // Extensions タブ（プレースホルダ）
            // =========================================================
            // BuildExtensionsTab();
            // =========================================================
            // Info タブ
            // =========================================================
            this.tlpInfoHeader = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, 0, 0)
            };
            this.tlpInfoHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104)); // アイコン列
            this.tlpInfoHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));  // 情報列

            // 左：アプリアイコン（初期は120px、幅に応じて後で縮小）
            this.picAppIcon = new PictureBox
            {
                Size = new Size(76, 76),
                SizeMode = PictureBoxSizeMode.Zoom,
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
            };
            try { _settingsAppImage = new Bitmap(Properties.Resources.icon_app_256); this.picAppIcon.Image = _settingsAppImage; } catch { /* ignore */ }

            // 右：テキスト縦積み
            var infoRight = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false
            };

            // 見出し（大きめ太字）
            this.labelAppName = new Label
            {
                Text = "\"Kiritori\" for Windows",
                AutoSize = true,
                Margin = new Padding(0, 10, 0, 5),
                Tag = "loc:App.Name"
            };
            UiFont.Bind(this.labelAppName, 16f, FontStyle.Bold);

            // 作者
            this.labelSign = new Label
            {
                Text = "Developed by mmiyaji",
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 2)
            };

            // 著作権
            this.labelCopyRight = new Label
            {
                Text = "© 2013–2025",
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 5)
            };

            // リンク
            this.labelLinkWebsite = new SettingsExternalLinkButton
            {
                Text = "Homepage - https://kiritori.ruhenheim.org",
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 0)
            };
            this.labelLinkWebsite.Click += new EventHandler(this.linkLabel1_Click);

            this.labelLinkLicenses = new LinkLabel
            {
                Text = "Licenses…",
                AutoSize = true,
                Tag = "loc:Text.LicensesButton",
                Margin = new Padding(0)
            };
            this.labelLinkLicenses.LinkClicked += (s, e) =>
            {
                using (var dlg = new Kiritori.Views.ThirdPartyDialog())
                    dlg.ShowDialog(this);
            };


            // 右側へ追加
            infoRight.Controls.Add(this.labelAppName);
            infoRight.Controls.Add(this.labelSign);
            infoRight.Controls.Add(this.labelCopyRight);
            infoRight.Controls.Add(this.labelLinkWebsite);
            infoRight.Controls.Add(this.labelLinkLicenses);

            // ヘッダに左右を配置
            this.tlpInfoHeader.Controls.Add(this.picAppIcon, 0, 0);
            this.tlpInfoHeader.Controls.Add(infoRight, 1, 0);

            // --- 下段：ショートカット ---
            this.grpOnAppLaunch = new SettingsCard
            {
                Text = "On app launch",
                Tag = "loc:Text.OnAppLaunch",
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                // Margin = new Padding(0, 8, 0, 8)
            };

            // 本文レイアウト
            var tlpOnAppLaunch = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8)
            };

            // チェックボックス
            this.chkOpenMenuOnAppStart = new SettingsToggle
            {
                AutoSize = true,
                Text = "Open this menu on app start",
                Tag = "loc:Text.OpenMenuOnAppStart"
            };

            // 補足ラベル
            var lblDesc = new Label
            {
                AutoSize = true,
                ForeColor = SettingsPalette.Muted,
                Margin = new Padding(0, 4, 0, 0),
                MaximumSize = new Size(1, 0),
                UseMnemonic = false,
                Text = "Automatically shows this settings window when the app starts.\r\nWindows startup (launch at sign-in) is configured in the General tab.",
                Tag = "loc:Text.OpenMenuOnAppStart.Desc"
            };

            tlpOnAppLaunch.Controls.Add(this.chkOpenMenuOnAppStart);
            tlpOnAppLaunch.Controls.Add(lblDesc);
            this.grpOnAppLaunch.Controls.Add(tlpOnAppLaunch);

            // ルートに配置
            ArrangeSettingsPages(stackGeneral, tlpApp, lblDesc);
            BuildUpdatesTab();

            // リサイズでレスポンシブ調整
            this.tabGeneral.Resize += (_, __) => LayoutInfoTabResponsive();
            this.Resize += (_, __) => LayoutInfoTabResponsive();
            BuildSidebarShell();
        }

        // ========= helpers =========
        // Native input and actions share a row, one baseline and flexible width.
        private static TableLayoutPanel PackFieldActions(Control field, params Control[] actions)
        {
            var row = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, ColumnCount = actions.Length + 1, RowCount = 1,
                Padding = new Padding(0), Margin = new Padding(0)
            };
            row.SuspendLayout();
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            field.Dock = DockStyle.Fill;
            field.Margin = new Padding(0, 3, 0, 3);
            row.Controls.Add(field, 0, 0);
            for (int i = 0; i < actions.Length; i++)
            {
                var control = actions[i];
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                control.Anchor = AnchorStyles.Left;
                control.Margin = new Padding(6, 3, 0, 3);
                row.Controls.Add(control, i + 1, 0);
            }
            row.ResumeLayout(false);
            return row;
        }
        private void BuildCaptureTab()
        {
            this.grpCaptureSettings = NewGroup("Capture Settings");
            grpCaptureSettings.SuspendLayout();
            this.grpCaptureSettings.Tag = "loc:Text.CaptureSetting";
            var tlpCap = NewGrid(4, 2);
            tlpCap.SuspendLayout();

            this.chkScreenGuide = new SettingsToggle { Text = "Show guide lines", Checked = true, AutoSize = true, Tag = "loc:Text.ShowGuide" };
            this.chkTrayNotify = new SettingsToggle { Text = "Notify in tray on capture", AutoSize = true, Tag = "loc:Text.NotifyTray" };
            this.chkTrayNotifyOCR = new SettingsToggle { Text = "Notify in tray on OCR capture", AutoSize = true, Tag = "loc:Text.NotifyTrayOCR" };

            this.labelBgPreset = NewSettingLabel("Background");
            this.labelBgPreset.Tag = "loc:Text.Background";
            this.cmbBgPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };


            this.previewBg = new AlphaPreviewPanel { Height = 20, Width = 50, Anchor = AnchorStyles.Left, RgbColor = Color.Black, AlphaPercent = 0 };

            var flowPreset = PackFieldActions(this.cmbBgPreset, this.previewBg);
            AddOptionRow(tlpCap, 0, chkScreenGuide);
            AddOptionRow(tlpCap, 1, chkTrayNotify);
            AddOptionRow(tlpCap, 2, chkTrayNotifyOCR);
            tlpCap.Controls.Add(this.labelBgPreset, 0, 3);
            tlpCap.Controls.Add(flowPreset, 1, 3);
            tlpCap.ResumeLayout(false);

            grpCaptureSettings.Controls.Add(tlpCap);


            StyleSettingsCard(grpCaptureSettings);
            grpCaptureSettings.ResumeLayout(false);
            _captureStack.SuspendLayout();
            _captureStack.Controls.Add(grpCaptureSettings, 0, 0);
            BindCaptureAppearance();
            PopulateOnePresetCombo(cmbBgPreset, BackgroundPresetLabels());
            SelectPresetComboFromSettings(false, true);
            cmbBgPreset.SelectedIndexChanged += CmbBgPreset_SelectedIndexChanged;
            _captureStack.ResumeLayout(false);
        }

        private void BuildAppearanceTab()
        {
            this.grpWindowSettings = NewGroup("Window Settings");
            grpWindowSettings.SuspendLayout();
            this.grpWindowSettings.Tag = "loc:Text.WindowSetting";


            var tlpWin = NewGrid(7, 2);
            tlpWin.SuspendLayout();

            this.chkWindowShadow = new SettingsToggle { Text = "Window shadow", Checked = true, AutoSize = true, Tag = "loc:Text.DropShadow" };
            this.chkAfloat = new SettingsToggle { Text = "Always on top", Checked = true, AutoSize = true, Tag = "loc:Text.AlwaysOnTop" };
            this.chkHighlightOnHover = new SettingsToggle { Text = "Highlight on hover", Checked = true, AutoSize = true, Tag = "loc:Text.HighlightOnHover" };
            this.chkShowOverlay = new SettingsToggle { Text = "Show overlay", Checked = true, AutoSize = true, Tag = "loc:Text.ShowOverlay" };
            this.labelHoverPreset = NewSettingLabel("Highlight color");
            this.labelHoverPreset.Tag = "loc:Text.HighlightColor";
            this.cmbHoverPreset = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };


            this.previewHover = new AlphaPreviewPanel { Height = 20, Width = 50, Anchor = AnchorStyles.Left, RgbColor = Color.Cyan, AlphaPercent = 60 };

            var flowHover = PackFieldActions(this.cmbHoverPreset, this.previewHover);
            AddOptionRow(tlpWin, 0, chkWindowShadow);
            AddOptionRow(tlpWin, 1, chkAfloat);
            AddOptionRow(tlpWin, 2, chkHighlightOnHover);
            AddOptionRow(tlpWin, 3, chkShowOverlay);
            tlpWin.Controls.Add(this.labelHoverPreset, 0, 4);
            tlpWin.Controls.Add(flowHover, 1, 4);

            this.labelHoverThickness = NewSettingLabel("Highlight thickness (px)");
            this.labelHoverThickness.Tag = "loc:Text.HighlightThickness";
            this.numHoverThickness = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 10,
                Value = 2,
                Anchor = AnchorStyles.Left,
                Dock = DockStyle.Fill,
            };
            this.numHoverThickness.AutoSize = true;
            this.numHoverThickness.MaximumSize = new Size(120, 0);
            tlpWin.Controls.Add(this.labelHoverThickness, 0, 5);
            tlpWin.Controls.Add(this.numHoverThickness, 1, 5);

            this.labelDefaultOpacity = NewSettingLabel("Default opacity");
            this.labelDefaultOpacity.Tag = "loc:Text.WindowOpacity";
            this.trackbarDefaultOpacity = new TrackBar
            {
                Minimum = 10,
                Maximum = 100,
                TickFrequency = 10,
                Value = 100,
                Width = 240,
                Anchor = AnchorStyles.Left
            };
            this.trackbarDefaultOpacity.AutoSize = true;
            this.labelDefaultOpacityVal = new Label { AutoSize = true, Text = "100%", Anchor = AnchorStyles.Left };

            var flowOpacity = PackFieldActions(this.trackbarDefaultOpacity, this.labelDefaultOpacityVal);
            tlpWin.Controls.Add(this.labelDefaultOpacity, 0, 6);
            tlpWin.Controls.Add(flowOpacity, 1, 6);
            tlpWin.ResumeLayout(false);

            grpWindowSettings.Controls.Add(tlpWin);


            this.trackbarDefaultOpacity.Scroll += (s, e) =>
            {
                this.labelDefaultOpacityVal.Text = this.trackbarDefaultOpacity.Value + "%";
            };

            var stack = AddPageStack(tabAppearance);
            StyleSettingsCard(grpWindowSettings);
            grpWindowSettings.ResumeLayout(false);
            stack.SuspendLayout();
            stack.Controls.Add(grpWindowSettings, 0, 0);
            BindIntNumeric(numHoverThickness, Properties.Settings.Default, nameof(Properties.Settings.Default.HoverHighlightThickness), 1, 10, 2);
            BindWindowAppearance();
            PopulateOnePresetCombo(cmbHoverPreset, HoverPresetLabels());
            SelectPresetComboFromSettings(true, false);
            cmbHoverPreset.SelectedIndexChanged += CmbHoverPreset_SelectedIndexChanged;
            stack.ResumeLayout(false);
        }

        private void BuildRecordingTab()
        {
            this.grpLivePreview = NewGroup("Recording & Live Preview");
            grpLivePreview.SuspendLayout();
            this.grpLivePreview.Tag = "loc:Recording.Card.Live";


            var tlpLive = NewSettingsRows(2);
            tlpLive.SuspendLayout();

            this.chkLiveShowStats = new SettingsToggle {
                Text = "Show stats (FPS/CPU/MEM)",
                AutoSize = true,
                Tag = "loc:Text.ShowStats",
                Checked = Properties.Settings.Default.LivePreviewShowStats
            };
            this.chkLiveShowStats.CheckedChanged += (s, e) =>
            {
                if (_loadingUi || Properties.Settings.Default.LivePreviewShowStats == this.chkLiveShowStats.Checked) return;
                Properties.Settings.Default.LivePreviewShowStats = this.chkLiveShowStats.Checked;
                PersistSettingsOnly(nameof(Properties.Settings.Default.LivePreviewShowStats));
            };

            lblLiveCaptureBackend = NewSettingLabel("Capture backend");
            lblLiveCaptureBackend.Tag = "loc:Setting.Display.LivePreviewCaptureBackend";
            cmbLiveCaptureBackend = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Dock = DockStyle.Fill,
                Width = 180,
                DropDownWidth = 280,
                DisplayMember = "Value",
                ValueMember = "Key",
            };
            cmbLiveCaptureBackend.Items.Add(new System.Collections.Generic.KeyValuePair<LiveCaptureBackendMode, string>(
                LiveCaptureBackendMode.Auto,
                SR.T("Menu.CaptureBackend.Auto", "Auto (recommended)")));
            cmbLiveCaptureBackend.Items.Add(new System.Collections.Generic.KeyValuePair<LiveCaptureBackendMode, string>(
                LiveCaptureBackendMode.WindowsGraphicsCapture,
                SR.T("Menu.CaptureBackend.Gpu", "GPU (Windows Graphics Capture)")));
            cmbLiveCaptureBackend.Items.Add(new System.Collections.Generic.KeyValuePair<LiveCaptureBackendMode, string>(
                LiveCaptureBackendMode.Gdi,
                SR.T("Menu.CaptureBackend.Gdi", "GDI compatibility mode")));
            var savedBackend = (LiveCaptureBackendMode)CoerceInt(
                Properties.Settings.Default.LivePreviewCaptureBackend,
                (int)LiveCaptureBackendMode.Auto,
                (int)LiveCaptureBackendMode.WindowsGraphicsCapture,
                (int)LiveCaptureBackendMode.Auto);
            for (int i = 0; i < cmbLiveCaptureBackend.Items.Count; i++)
            {
                var choice = (System.Collections.Generic.KeyValuePair<LiveCaptureBackendMode, string>)cmbLiveCaptureBackend.Items[i];
                if (choice.Key == savedBackend) cmbLiveCaptureBackend.SelectedIndex = i;
            }
            if (cmbLiveCaptureBackend.SelectedIndex < 0) cmbLiveCaptureBackend.SelectedIndex = 0;
            cmbLiveCaptureBackend.SelectedIndexChanged += (s, e) =>
            {
                if (_loadingUi || !(cmbLiveCaptureBackend.SelectedItem is System.Collections.Generic.KeyValuePair<LiveCaptureBackendMode, string> choice)) return;
                if (Properties.Settings.Default.LivePreviewCaptureBackend == (int)choice.Key) return;
                Properties.Settings.Default.LivePreviewCaptureBackend = (int)choice.Key;
                PersistSettingsOnly(nameof(Properties.Settings.Default.LivePreviewCaptureBackend));
            };

            tips = new ToolTip(this.components);

            lblSaveFolder = NewSettingLabel("Live Preview Save Folder");
            lblSaveFolder.Tag = "loc:Setting.Display.LivePreviewSaveFolder";

            txtSaveFolder = new TextBox { ReadOnly = true, Dock = DockStyle.Fill };
            btnBrowseSaveFolder = new SettingsActionButton { Tag = "loc:Button.Browse", AutoSize = true };
            btnClearSaveFolder  = new SettingsActionButton { Tag = "loc:Button.Clear",  AutoSize = true };

            var folderActions = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true, Padding = new Padding(0), Margin = new Padding(0)
            };
            folderActions.Controls.AddRange(new Control[] { btnBrowseSaveFolder, btnClearSaveFolder });

            // A read-only status is not a fake path (or a value written to settings).
            var folderUnset = new Label
            {
                Text = "Not set. Recordings use the default temporary folder.",
                Tag = "loc:Recording.Folder.Unset",
                AutoSize = true, Dock = DockStyle.Top, ForeColor = SettingsPalette.Muted,
                MaximumSize = new Size(360, 0), Margin = new Padding(0, 2, 0, 5)
            };
            void UpdateFolderDisplay()
            {
                bool unsetFolder = string.IsNullOrWhiteSpace(txtSaveFolder.Text);
                folderUnset.Visible = unsetFolder;
                btnClearSaveFolder.Enabled = !unsetFolder;
                tips.SetToolTip(txtSaveFolder, unsetFolder
                    ? SR.T("Tip.SaveFolder.Unset", "Unspecified (uses the default location)") : txtSaveFolder.Text);
            }
            txtSaveFolder.TextChanged += (s, e) => UpdateFolderDisplay();

            lblGifMax = NewSettingLabel("Time limit (seconds)");
            lblGifMax.Tag = "loc:Recording.Gif.Duration";

            numGifMax = new NumericUpDown {
                Minimum = 0,
                Maximum = 3600,
                Increment = 1,
                Anchor = AnchorStyles.Left,
                Dock = DockStyle.Fill,
            };
            this.numGifMax.AutoSize = true;
            this.numGifMax.MaximumSize = new Size(120, 0);
            txtSaveFolder.DataBindings.Add(
                new Binding("Text",
                    Properties.Settings.Default,
                    nameof(Properties.Settings.Default.LivePreviewSaveFolder),
                    true, DataSourceUpdateMode.Never));

            btnBrowseSaveFolder.Click += (s, e) =>
            {
                using (var fbd = new FolderBrowserDialog {
                    Description = SR.T("Dialog.SaveFolder.Description",
                        "Choose a folder for Live Preview recordings"),
                    ShowNewFolderButton = true
                })
                {
                    var cur1 = Properties.Settings.Default.LivePreviewSaveFolder;
                    if (!string.IsNullOrWhiteSpace(cur1) && Directory.Exists(cur1))
                        fbd.SelectedPath = cur1;

                    if (fbd.ShowDialog(this) == DialogResult.OK)
                    {
                        Properties.Settings.Default.LivePreviewSaveFolder = fbd.SelectedPath;
                        PersistSettingsOnly(nameof(Properties.Settings.Default.LivePreviewSaveFolder));
                    }
                }
            };

            btnClearSaveFolder.Click += (s, e) =>
            {
                Properties.Settings.Default.LivePreviewSaveFolder = string.Empty;
                PersistSettingsOnly(nameof(Properties.Settings.Default.LivePreviewSaveFolder));
            };

            tips.SetToolTip(numGifMax, SR.T("Tip.GifMax", "0 = Unlimited; otherwise acts as a cap"));
            UpdateFolderDisplay();

            lblGifFps = NewSettingLabel("Frame rate (FPS)");
            lblGifFps.Tag = "loc:Recording.Gif.Fps";
            numGifFps = new NumericUpDown {
                Minimum = 1,
                Maximum = 30,
                Increment = 1,
                Anchor = AnchorStyles.Left,
                Dock = DockStyle.Fill,
            };
            this.numGifFps.AutoSize = true;
            this.numGifFps.MaximumSize = new Size(120, 0);

            lblGifOptimize = NewSettingLabel("Optimize for size");
            lblGifOptimize.Tag = "loc:Setting.Display.GifOptimize";
            chkGifOptimize = new SettingsToggle
            {
                Text = "Limit resolution", AutoSize = true, Dock = DockStyle.Fill,
                Tag = "loc:Recording.Gif.Resize"
            };

            lblGifWidth = NewSettingLabel("Maximum long side (px)");
            lblGifWidth.Tag = "loc:Recording.Gif.LongSide";
            numGifWidth = new NumericUpDown {
                Minimum = 1,
                Maximum = 1920,
                Increment = 1,
                Anchor = AnchorStyles.Left,
                Dock = DockStyle.Fill,
            };
            this.numGifWidth.AutoSize = true;
            this.numGifWidth.MaximumSize = new Size(120, 0);

            chkGifOptimize.DataBindings.Add(new Binding(
                "Checked", Properties.Settings.Default, nameof(Properties.Settings.Default.GifOptimize),
                true, DataSourceUpdateMode.OnPropertyChanged));

            // The long-side cap only affects the size optimization path.
            // The stored value remains intact when the toggle is off.
            void UpdateGifWidthAvailability()
            {
                numGifWidth.Enabled = chkGifOptimize.Checked;
                lblGifWidth.Enabled = chkGifOptimize.Checked;
            }
            chkGifOptimize.CheckedChanged += (s, e) => UpdateGifWidthAvailability();
            UpdateGifWidthAvailability();

            tlpLive.Controls.Add(lblSaveFolder, 0, 0);
            tlpLive.Controls.Add(txtSaveFolder, 1, 0);
            tlpLive.Controls.Add(folderActions, 1, 1);
            tlpLive.Controls.Add(folderUnset, 0, 2);
            tlpLive.SetColumnSpan(folderUnset, 2);
            tlpLive.Controls.Add(lblLiveCaptureBackend, 0, 3);
            tlpLive.Controls.Add(cmbLiveCaptureBackend, 1, 3);
            AddOptionRow(tlpLive, 4, chkLiveShowStats);
            tlpLive.ResumeLayout(false);

            // Separate concerns: these parameters affect the next GIF, not MP4.
            var grpGif = NewGroup("GIF creation");
            grpGif.Tag = "loc:Recording.Card.Gif";
            grpGif.SuspendLayout();
            var tlpGif = NewSettingsRows(2);
            tlpGif.SuspendLayout();

            tlpGif.Controls.Add(lblGifFps, 0, 0);
            tlpGif.Controls.Add(numGifFps, 1, 0);
            tlpGif.Controls.Add(lblGifOptimize, 0, 1);
            tlpGif.Controls.Add(chkGifOptimize, 1, 1);
            tlpGif.Controls.Add(lblGifWidth, 0, 2);
            tlpGif.Controls.Add(numGifWidth, 1, 2);
            tlpGif.Controls.Add(lblGifMax, 0, 3);
            tlpGif.Controls.Add(numGifMax, 1, 3);

            // Explanatory text wraps at a safe logical width even on a narrow
            // settings window. No layout/handle work is required while prewarming.
            var gifQualityHint = new Label
            {
                Text = "Higher FPS and resolution increase file size. Optimization limits resolution; GIF color reduction remains active.",
                Tag = "loc:Recording.Gif.QualityHint",
                AutoSize = true, Dock = DockStyle.Top, ForeColor = SettingsPalette.Muted,
                MaximumSize = new Size(460, 0), Margin = new Padding(0, 8, 0, 3)
            };
            var gifLimitHint = new Label
            {
                Text = "0 seconds = no time limit. Recording still stops at the safety limits (1,800 stored frames or 512 MiB of buffered image data).",
                Tag = "loc:Recording.Gif.LimitHint",
                AutoSize = true, Dock = DockStyle.Top, ForeColor = SettingsPalette.Muted,
                MaximumSize = new Size(460, 0), Margin = new Padding(0, 3, 0, 0)
            };
            tlpGif.Controls.Add(gifQualityHint, 0, 4);
            tlpGif.SetColumnSpan(gifQualityHint, 2);
            tlpGif.Controls.Add(gifLimitHint, 0, 5);
            tlpGif.SetColumnSpan(gifLimitHint, 2);
            tlpGif.ResumeLayout(false);

            grpLivePreview.Controls.Add(tlpLive);
            grpGif.Controls.Add(tlpGif);
            var stack = AddPageStack(tabRecording);
            StyleSettingsCard(grpLivePreview);
            StyleSettingsCard(grpGif);
            grpLivePreview.ResumeLayout(false);
            grpGif.ResumeLayout(false);
            stack.SuspendLayout();
            stack.Controls.Add(grpLivePreview, 0, 0);
            stack.Controls.Add(grpGif, 0, 1);
            var appS = Properties.Settings.Default;
            BindIntNumeric(numGifMax, appS, nameof(appS.GifMaxDurationSec), 0, 3600, 0);
            BindIntNumeric(numGifFps, appS, nameof(appS.GifMaxFps), 1, 30, 10);
            BindIntNumeric(numGifWidth, appS, nameof(appS.GifMaxWidth), 1, 1920, 960);
            stack.ResumeLayout(false);
        }

        private static TableLayoutPanel NewGrid(int rows, int cols)
        {
            var tlp = new TableLayoutPanel
            {
                ColumnCount = cols,
                RowCount = rows,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Padding = new Padding(0), Margin = new Padding(0)
            };
            if (cols == 2) ConfigureSettingsColumns(tlp);
            else for (int c = 0; c < cols; c++)
                tlp.ColumnStyles.Add(new ColumnStyle(c == 0 ? SizeType.AutoSize : SizeType.Percent, c == 0 ? 0 : 100));
            for (int r = 0; r < rows; r++)
                tlp.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tlp.GrowStyle = TableLayoutPanelGrowStyle.AddRows;
            return tlp;
        }

        // ← 縦積み用 1 列レイアウト（Margin を確実に効かせる）
        private static TableLayoutPanel NewStack()
        {
            var tlp = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 0,
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(10)
            };
            tlp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            return tlp;
        }

        // AutoSize の GroupBox を簡単に作る
        private static GroupBox NewGroup(string title)
        {
            return new SettingsCard
            {
                Text = title,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 8),
                Padding = new Padding(12)
            };
        }

        private static Label NewSettingLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 3, 8, 3)
            };
        }

        private void AddShortcutRow(
            TableLayoutPanel tlp,
            int row,
            string labelText,
            out Label label,
            out TextBox textBox,
            string placeholder,
            int colOffset,
            string tagKey = null)
        {
            label = new Label
            {
                Text = labelText,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 3, 8, 3),
                Tag = tagKey != null ? $"loc:{tagKey}" : null
            };
            textBox = new TextBox
            {
                Text = placeholder,
                ReadOnly = true,
                Dock = DockStyle.Fill,
                Margin = new Padding(3, 3, 3, 3),
                Enabled = false,
            };

            tlp.Controls.Add(label, colOffset + 0, row);
            tlp.Controls.Add(textBox, colOffset + 1, row);
        }
        private void SelectPresetComboFromSettings(bool window = true, bool capture = true)
        {
            var S = Properties.Settings.Default;

            // Hover
            if (window && cmbHoverPreset != null)
            {
                RemoveCustomIfExists(cmbHoverPreset, _hoverPresets.Length);
                // int idx = FindHoverPresetIndex(S.HoverHighlightColor, S.HoverHighlightAlphaPercent);
                int idx = FindHoverPresetIndex(S.HoverHighlightColor, 60);
                bool valid = IsAlphaValid(S.HoverHighlightAlphaPercent);
                if (idx >= 0 && valid)
                {
                    cmbHoverPreset.SelectedIndex = idx;
                }
                else
                {
                    AddCustomAndSelect(cmbHoverPreset);
                }
            }

            // Background
            if (capture && cmbBgPreset != null)
            {
                RemoveCustomIfExists(cmbBgPreset, _bgPresets.Length);
                int idx = FindBgPresetIndex(S.CaptureBackgroundColor, S.CaptureBackgroundAlphaPercent);
                bool valid = IsAlphaValid(S.CaptureBackgroundAlphaPercent);
                if (idx >= 0 && valid)
                {
                    cmbBgPreset.SelectedIndex = idx;
                }
                else
                {
                    AddCustomAndSelect(cmbBgPreset);
                }
            }
        }

        private int FindHoverPresetIndex(Color c, int alpha)
        {
            for (int i = 0; i < _hoverPresets.Length; i++)
            {
                // アルファを 0–100 で厳密一致（必要なら±誤差許容に）
                if (_hoverPresets[i].Color.ToArgb() == c.ToArgb())
                    //  && _hoverPresets[i].Alpha == alpha)
                    return i;
            }
            return -1;
        }

        private int FindBgPresetIndex(Color c, int alpha)
        {
            for (int i = 0; i < _bgPresets.Length; i++)
            {
                if (_bgPresets[i].Color.ToArgb() == c.ToArgb() &&
                    _bgPresets[i].Alpha == alpha)
                    return i;
            }
            return -1;
        }


        private void WireUpDataBindings()
        {
            var S = Properties.Settings.Default;

            // --- Appearance controls（ラジーロード済みの場合のみ配線）---


            // --- 履歴数 ---
            var b = new Binding("Value", S, nameof(S.HistoryLimit),
                true, DataSourceUpdateMode.OnPropertyChanged);
            b.Format += (s, e) =>
            {
                if (e.DesiredType == typeof(decimal) && e.Value is int i)
                    e.Value = (decimal)i;
            };
            b.Parse += (s, e) =>
            {
                if (e.Value is decimal d)
                    e.Value = Decimal.ToInt32(d);
            };
            Log.Debug(string.Format("Binding history limit {0}", S.HistoryLimit), "Settings");

            // Run at startup は OS 処理が絡むため表示だけ同期＋既存ハンドラで処理
            this.chkRunAtStartup.Checked = S.RunAtStartup;
            this.chkOpenMenuOnAppStart.DataBindings.Add(
                new Binding("Checked", S, nameof(S.OpenPreferencesOnStartup), true, DataSourceUpdateMode.OnPropertyChanged));
        }

        private void BindCaptureAppearance()
        {
            var S = Properties.Settings.Default;
            this.previewBg.DataBindings.Add(
                new Binding("RgbColor", S, nameof(S.CaptureBackgroundColor),
                    true, DataSourceUpdateMode.OnPropertyChanged));
            this.previewBg.DataBindings.Add(
                new Binding("AlphaPercent", S, nameof(S.CaptureBackgroundAlphaPercent),
                    true, DataSourceUpdateMode.OnPropertyChanged));

            this.chkScreenGuide.DataBindings.Add(
                new Binding("Checked", S, nameof(S.ScreenGuideEnabled), true, DataSourceUpdateMode.OnPropertyChanged));
            this.chkTrayNotify.DataBindings.Add(
                new Binding("Checked", S, nameof(S.ShowNotificationOnCapture), true, DataSourceUpdateMode.OnPropertyChanged));
            this.chkTrayNotifyOCR.DataBindings.Add(
                new Binding("Checked", S, nameof(S.ShowNotificationOnOcr), true, DataSourceUpdateMode.OnPropertyChanged));

        }

        private void BindWindowAppearance()
        {
            var S = Properties.Settings.Default;
            this.previewHover.DataBindings.Add(
                new Binding("RgbColor", S, nameof(S.HoverHighlightColor),
                    true, DataSourceUpdateMode.OnPropertyChanged));
            this.previewHover.DataBindings.Add(
                new Binding("AlphaPercent", S, nameof(S.HoverHighlightAlphaPercent),
                    true, DataSourceUpdateMode.OnPropertyChanged));

            this.chkWindowShadow.DataBindings.Add(
                new Binding("Checked", S, nameof(S.WindowShadowEnabled), true, DataSourceUpdateMode.OnPropertyChanged));
            this.chkAfloat.DataBindings.Add(
                new Binding("Checked", S, nameof(S.AlwaysOnTop), true, DataSourceUpdateMode.OnPropertyChanged));
            this.chkHighlightOnHover.DataBindings.Add(
                new Binding("Checked", S, nameof(S.HoverHighlightEnabled), true, DataSourceUpdateMode.OnPropertyChanged));
            this.chkShowOverlay.DataBindings.Add(
                new Binding("Checked", S, nameof(S.OverlayEnabled), true, DataSourceUpdateMode.OnPropertyChanged));
            if (S.WindowOpacityPercent < this.trackbarDefaultOpacity.Minimum)
                S.WindowOpacityPercent = this.trackbarDefaultOpacity.Minimum;
            if (S.WindowOpacityPercent > this.trackbarDefaultOpacity.Maximum)
                S.WindowOpacityPercent = this.trackbarDefaultOpacity.Maximum;

            this.trackbarDefaultOpacity.DataBindings.Add(
                new Binding("Value", S, nameof(S.WindowOpacityPercent),
                    true, DataSourceUpdateMode.OnPropertyChanged));

            var lblOpacityBinding = new Binding(
                "Text", S, nameof(S.WindowOpacityPercent),
                true, DataSourceUpdateMode.Never);
            lblOpacityBinding.Format += (o, e) =>
            {
                int v;
                if (e.Value is int iv) v = iv;
                else int.TryParse(e.Value?.ToString(), out v);
                e.Value = v + "%";
            };
            this.labelDefaultOpacityVal.DataBindings.Add(lblOpacityBinding);
        }
        private void CmbHoverPreset_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loadingUi) return;
            int index = cmbHoverPreset?.SelectedIndex ?? -1;
            if (index < 0 || index >= _hoverPresets.Length) return;
            var preset = _hoverPresets[index];
            var settings = Properties.Settings.Default;
            settings.HoverHighlightColor = preset.Color;
            settings.HoverHighlightAlphaPercent = preset.Alpha;
        }

        private void CmbBgPreset_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_loadingUi) return;
            int index = cmbBgPreset?.SelectedIndex ?? -1;
            if (index < 0 || index >= _bgPresets.Length) return;
            var preset = _bgPresets[index];
            var settings = Properties.Settings.Default;
            settings.CaptureBackgroundColor = preset.Color;
            settings.CaptureBackgroundAlphaPercent = preset.Alpha;
        }

        private static void AddCustomAndSelect(ComboBox cmb)
        {
            if (cmb == null) return;
            cmb.Items.Add(CustomPresetName);
            cmb.SelectedIndex = cmb.Items.Count - 1;
        }

        private static void RemoveCustomIfExists(ComboBox cmb, int presetCount)
        {
            if (cmb != null && cmb.Items.Count > presetCount)
                cmb.Items.RemoveAt(presetCount);
        }

        private static bool IsAlphaValid(int alpha) => alpha >= 0 && alpha <= 100;
        /// <summary>インストール済み OCR 言語を列挙してコンボに詰める（先頭に "Auto" を入れる）</summary>
        private void PopulateOcrLanguageCombo()
        {
            this.cmbOCRLanguage.Items.Clear();
            // 先頭は自動選択
            this.cmbOCRLanguage.Items.Add(new ComboItem(SR.T("Nav.OcrAuto", "Auto (installed best)"), "auto"));

            var tags = WindowsOcrHelper.GetAvailableLanguageTags();
            foreach (var tag in tags)
            {
                this.cmbOCRLanguage.Items.Add(new ComboItem(WindowsOcrHelper.ToDisplay(tag), tag));
            }

            if (this.cmbOCRLanguage.Items.Count == 0)
            {
                // OCR自体が使えないケース（Windows OCR API 未サポート等）
                this.cmbOCRLanguage.Items.Add(new ComboItem("(no OCR languages found)", "auto"));
            }
            this.cmbOCRLanguage.SelectedIndex = 0;
        }

        /// <summary>保存済みの OCRLanguage を UI に反映（無ければ "auto"）。</summary>
        private void RestoreOcrLanguageSelection()
        {
            var saved = Properties.Settings.Default.OcrLanguage;
            if (string.IsNullOrEmpty(saved)) saved = "auto";

            for (int i = 0; i < this.cmbOCRLanguage.Items.Count; i++)
            {
                var item = this.cmbOCRLanguage.Items[i] as ComboItem;
                if (item != null && string.Equals(item.Value, saved, StringComparison.OrdinalIgnoreCase))
                {
                    this.cmbOCRLanguage.SelectedIndex = i;
                    return;
                }
            }
            // マッチなし → auto
            this.cmbOCRLanguage.SelectedIndex = 0;
        }

        /// <summary>UI の選択を Settings に保存</summary>
        private void SaveOcrLanguageSelection()
        {
            var item = this.cmbOCRLanguage.SelectedItem as ComboItem;
            var val = (item != null) ? item.Value : "auto";
            if (string.IsNullOrEmpty(val)) val = "auto";

            if (!string.Equals(Properties.Settings.Default.OcrLanguage, val, StringComparison.OrdinalIgnoreCase))
            {
                Properties.Settings.Default.OcrLanguage = val;
                PersistSettingsOnly(nameof(Properties.Settings.Default.OcrLanguage));
                // ログ出力など
                // AppLog.Info($"[OCR] Preferred language set: {val}");
            }
        }

        // フォーマット例外/NRE対策のユーティリティ（以前の提案と同じ）
        private int CoerceInt(object raw, int min, int max, int fallback)
        {
            try
            {
                if (raw == null) return fallback;
                if (raw is int i) return Math.Min(max, Math.Max(min, i));
                if (raw is decimal d) return Math.Min(max, Math.Max(min, (int)d));
                if (raw is string s && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    return Math.Min(max, Math.Max(min, v));
                return Math.Min(max, Math.Max(min, Convert.ToInt32(raw, CultureInfo.InvariantCulture)));
            }
            catch { return fallback; }
        }
        private void SanitizeNumericSettings()
        {
            var settings = Properties.Settings.Default;
            var changed = new System.Collections.Generic.List<string>();
            void Sanitize(string key, int min, int max, int fallback)
            {
                var raw = settings[key];
                var value = CoerceInt(raw, min, max, fallback);
                if (raw is int current && current == value) return;
                settings[key] = value;
                changed.Add(key);
            }
            Sanitize(nameof(settings.HoverHighlightThickness), 1, 10, 2);
            Sanitize(nameof(settings.GifMaxDurationSec), 0, 3600, 0);
            Sanitize(nameof(settings.GifMaxFps), 1, 30, 10);
            Sanitize(nameof(settings.GifMaxWidth), 1, 1920, 960);
            if (changed.Count > 0) PersistSettingsOnly(changed.ToArray());
        }
        private bool CoerceBool(object raw, bool fallback)
        {
            try
            {
                if (raw == null) return fallback;
                if (raw is bool b) return b;
                if (raw is string s && bool.TryParse(s, out var bb)) return bb;
                return Convert.ToBoolean(raw, CultureInfo.InvariantCulture);
            }
            catch { return fallback; }
        }
        private void BindIntNumeric(NumericUpDown ctrl, object settings, string propName,
                            int min, int max, int fallback,
                            DataSourceUpdateMode mode = DataSourceUpdateMode.OnPropertyChanged)
        {
            if (ctrl == null) return;
            ctrl.Minimum = min; ctrl.Maximum = max;

            var b = new Binding("Value", settings, propName, true, mode);
            b.Format += (s, e) =>
            {
                e.Value = Convert.ToDecimal(CoerceInt(e.Value, min, max, fallback), CultureInfo.InvariantCulture);
            };
            b.Parse += (s, e) =>
            {
                if (e.Value is decimal d) e.Value = Decimal.ToInt32(d);
                else                      e.Value = CoerceInt(e.Value, min, max, fallback);
            };

            ctrl.DataBindings.Clear(); // 多重バインド防止
            ctrl.DataBindings.Add(b);
        }

        private sealed class ComboItem
        {
            public string Text;
            public string Value;
            public ComboItem(string text, string value) { Text = text; Value = value; }
            public override string ToString() { return Text; }
        }

    }
}

