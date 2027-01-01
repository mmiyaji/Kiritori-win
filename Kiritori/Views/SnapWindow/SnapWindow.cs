using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using CommunityToolkit.WinUI.Notifications;
using Kiritori.Helpers;
using Kiritori.Services.Notifications;
using Kiritori.Services.Ocr;
using Windows.UI.Notifications;

namespace Kiritori
{
    public partial class SnapWindow : Form
    {
        #region ===== フィールド/定数 =====
        public DateTime date;

        // 基本フラグ
        private bool WindowShadowEnabled = true;
        private bool AlwaysOnTop = true;
        private bool OverlayEnabled = true;
        private bool isHighlightOnHover = true;

        // 親参照
        private MainApplication ma;

        // マウスドラッグ関連
        private Point mousePoint;
        private bool _isDragging = false;
        private bool _isResizing = false;
        private Point _dragStartScreen;
        private Size _startSize;
        private float? _imgAspect = null;

        // 透明度関連
        private double WindowOpacityPercent;
        private const double DRAG_ALPHA = 0.3;
        private const double MIN_ALPHA = 0.1;

        // 移動関連
        private const int MOVE_STEP = 3;
        private const int SHIFT_MOVE_STEP = MOVE_STEP * 10;

        // オーバーレイ
        private string _overlayText = null;
        private SnapNoticeKind _overlayKind = SnapNoticeKind.Info;
        private readonly Timer _overlayTimer;
        private Font _overlayFont;
        private readonly ToolTip _noticeTip;
        private Control _noticeFallbackOwner;
        private bool _overlayForced;
        private bool _noticeFallbackPending;
        private int _noticeGeneration;
        // private int _dpi = 96;

        // 画像・ズーム関連
        private Image _originalImage;
        private Point _originalLocation;
        private float _scale = 1f;
        private bool _hasCompletedInitialShow;
        private int _zoomStep = 0;
        private const float STEP_LINEAR = 0.10f;
        private const float MIN_SCALE = 0.10f;
        private const float MAX_SCALE = 8.00f;
        // ---- Smooth Zoom（短時間アニメーション）用 ----
        private bool _smoothZoomEnabled = true;
        private System.Windows.Forms.Timer _zoomAnimTimer;
        private bool _isZoomAnimating;
        private float _animToScale;
        private readonly SnapZoomMotion _zoomMotion = new SnapZoomMotion();
        private const int INPUT_BURST_MS = 180; // この時間内の連打は同一バースト扱い
        private const int MAX_PENDING_STEPS = 6;   // 現在表示位置から“先行できる”最大ステップ
        private const int MIN_ANIM_MS = 80;  // どんなに短くてもこの時間
        private const int MAX_ANIM_MS = 220; // どんなに長くてもこの時間
        private double _lastZoomInputMs = double.NegativeInfinity; // monotonic


        // サムネイル
        private const int THUMB_WIDTH = 250;
        public Bitmap main_image;
        public Bitmap thumbnail_image;

        // クローズボタン
        private bool _hoverWindow = false;
        private HoverAction _hoverAction;
        private HoverAction _pressedHoverAction;
        private ToolTip _hoverActionTip;

        // ドロップシャドウ
        private const int CS_DROPSHADOW = 0x00020000;

        // 設定関連
        private Color _hoverColor;
        private int _hoverAlphaPercent;
        private int _hoverThicknessPx;
        private PropertyChangedEventHandler _settingsHandler;
        private Action _cultureChangedHandler;
        private bool _isApplyingSettings = false;
        private bool _runtimeResourcesDisposed = false;

        // リサイズ用
        private const int GRIP_PX = 18;
        private ResizeAnchor _anchor = ResizeAnchor.None;
        private Point _startLocation; // フォームの開始位置
        private bool _isResizeInteractive;
        private bool _resizeHooksSet;

        // PictureBox に渡す「非アニメ・静止」複製（ImageAnimator回避用）
        private Bitmap _originalStill;
        private string _imageSourcePath;

        // MSPaint 編集
        //private string _paintEditPath;
        public bool SuppressHistory { get; set; } = false;

        // OCR
        private bool _ocrBusy = false;
        internal LoadMethod CurrentLoadMethod { get; private set; } = LoadMethod.Path;

        #endregion

        #region ===== Win32/プロパティ =====
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                if (this.WindowShadowEnabled)
                {
                    cp.ClassStyle |= CS_DROPSHADOW;
                }
                return cp;
            }
        }

        #endregion

        #region ===== コンストラクタ/ライフサイクル =====
        public SnapWindow(MainApplication mainapp)
        {
            this.ma = mainapp;

            ReadSettingsIntoFieldsWithFallback();

            InitializeComponent();
            UiFont.Bind(this, 10f);
            UiFont.Bind(rightContextMenuStrip, 10f);
            _overlayFont = UiFont.Create(10f);
            _noticeTip = new ToolTip(components) { ShowAlways = true };
            _overlayTimer = new Timer(components) { Interval = 2000 };
            _overlayTimer.Tick += (s, e) => ClearNotice();
            // SnapWindow is an image viewport in physical pixels, not a settings
            // dialog. A one-pixel capture must not be expanded to fit its chrome.
            this.AutoScaleMode = AutoScaleMode.None;
            this.MinimumSize = new Size(1, 1);
            Localizer.Apply(this);
            ApplyAllContextMenusLocalization();

            _cultureChangedHandler = () =>
            {
                if (this.IsDisposed || this.Disposing) return;
                UiFont.RefreshTree(this);
                UiFont.RefreshTree(rightContextMenuStrip);
                UiFont.RefreshTree(_textSelectionContextMenu);
                var oldNoticeFont = _overlayFont;
                _overlayFont = UiFont.Create(10f);
                oldNoticeFont?.Dispose();
                ClearNotice();
                Localizer.Apply(this);
                ApplyAllContextMenusLocalization();
                ApplyAnnotationPaletteLocalization();
                ApplyImageEffectMenuLocalization();
                RefreshTextSelectionMenu();
            };
            SR.CultureChanged += _cultureChangedHandler;

            // フォーム
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);

            // SnapViewportPictureBox supplies double buffering and interpolation before image paint.

            ApplyUiFromFields();
            HookSettingsChanged();
            InitializeResizePreviewPipeline();
            InitializeAnnotationFeature();
            InitializeTextSelection();
            InitializeWindowShortcutMenus();
            VisibleChanged += (_, __) => { if (!Visible) SuspendHiddenViewportWork(); };
            Resize += (_, __) => { if (WindowState == FormWindowState.Minimized) SuspendHiddenViewportWork(); };

            this.pictureBox1.Paint += PictureBox1_Paint;

            this.DoubleBuffered = true;
            this.AllowDrop = true;
            this.DragEnter += SnapWindow_DragEnter;
            this.DragDrop += SnapWindow_DragDrop;
            _originalLocation = this.Location;
        }

        // Native WinForms/Win32 can enlarge a very narrow borderless window
        // during its first Show(), even when ClientSize was set beforehand.
        // Reassert only the initial image viewport after that synchronous
        // transition; later hide/show cycles must preserve manual resize.
        protected override void SetVisibleCore(bool value)
        {
            bool firstShow = value && !_hasCompletedInitialShow;
            if (firstShow) _hasCompletedInitialShow = true;

            base.SetVisibleCore(value);

            if (!firstShow) return;
            if (!Visible)
            {
                // A cancelled initial show can be retried.
                _hasCompletedInitialShow = false;
                return;
            }
            if (!CanChangeZoom || WindowState != FormWindowState.Normal) return;
            var source = GetEffectedBaseImage();
            if (source == null) return;
            Size viewport = CalculateZoomViewport(source.Size, _scale);
            if (ClientSize != viewport) ClientSize = viewport;
        }

        private void SnapWindow_Load(object sender, EventArgs e)
        {
            _hoverActionTip = new ToolTip(components) { InitialDelay = 650, ReshowDelay = 300, AutoPopDelay = 5000 };
            this.pictureBox1.MouseEnter += delegate
            {
                _hoverWindow = true;
                EnsureWarningFits();
                pictureBox1.Invalidate();
            };
            this.pictureBox1.MouseLeave += delegate
            {
                _hoverWindow = false;
                ResetHoverAction();
            };
            this.pictureBox1.ClientSizeChanged += (_, __) =>
            {
                ResetHoverAction();
                EnsureWarningFits();
            };
            this.DpiChanged += (_, __) =>
            {
                ReleaseResizePreviewCache(restoreSource: true);
                CancelPendingResizeCommit();
                ResetHoverAction();
                EnsureWarningFits();
            };
            rightContextMenuStrip.Opened += (_, __) => ResetHoverAction();
            rightContextMenuStrip.Closed += (_, __) => ResetHoverAction();

            this.pictureBox1.MouseDown += pictureBox1_MouseDown;
            this.pictureBox1.MouseMove += pictureBox1_MouseMove;
            this.pictureBox1.MouseUp += pictureBox1_MouseUp;
            this.pictureBox1.MouseCaptureChanged += PictureBox1_CaptureChanged;
            this.pictureBox1.MouseLeave += (_, __) => { if (!_isResizing) this.Cursor = Cursors.Default; };
        }

        public Bitmap GetMainImage() => main_image;
        public string GetImageSourcePath() => _imageSourcePath;
        public void SetLoadMethod(LoadMethod m)
        {
            CurrentLoadMethod = m;
        }
        private bool CanOutputAnnotationGesture(bool allowInlineCommit = true)
        {
            if (!_annotationDragging && (allowInlineCommit || _inlineTextEditor == null)) return true;
            // The visible in-progress image is not a committed document. Output
            // must not omit a newly drawn mask or export an uncommitted edit.
            if (!InvokeRequired && !IsDisposed && !Disposing)
                ShowAnnotationFeedback(_annotationDragging
                    ? SR.T("Annotation.FinishGestureFirst", "Finish drawing first.")
                    : SR.T("Annotation.FinishTextFirst", "Finish editing the text first."));
            return false;
        }

        internal Bitmap GetCurrentBitmapClone()
        {
            if (!CanOutputAnnotationGesture()) return null;
            // All explicit bitmap output paths use the same committed composition.
            // Never export a partially composed IME string.
            if (_inlineTextEditor != null && (InvokeRequired || !CommitInlineText())) return null;
            var src = GetEffectedBaseImage();
            if (src == null) return null;
            return CloneCurrentBitmapWithAnnotations(src);
        }


        private void DisposeBitmap(ref Bitmap bitmap)
        {
            if (bitmap == null) return;
            try { bitmap.Dispose(); } catch { }
            bitmap = null;
        }

        private void DisposeImage(ref Image image)
        {
            if (image == null) return;
            try { image.Dispose(); } catch { }
            image = null;
        }

        private void DisposeDisplayImageIfOwned()
        {
            var display = pictureBox1?.Image;
            if (display == null) return;
            if (ReferenceEquals(display, _resizePreviewCache)) { ReleaseResizePreviewCache(false); return; }
            if (ReferenceEquals(display, _originalImage) || ReferenceEquals(display, _originalStill) ||
                ReferenceEquals(display, _processedImageCache)) return;

            try { display.Dispose(); } catch { }
            if (pictureBox1 != null) pictureBox1.Image = null;
        }

        private void ResetImageState()
        {
            CancelPendingResizeCommit();
            if (pictureBox1 is SnapViewportPictureBox viewport)
            {
                ReleaseResizePreviewCache(restoreSource: false);
                if (_isResizeInteractive)
                {
                    _isResizeInteractive = _isResizing = false;
                    _anchor = ResizeAnchor.None;
                    _imgAspect = null;
                    viewport.SetInteractiveScaling(false);
                    if (viewport.Capture) viewport.Capture = false;
                }
            }
            EndTextSelection();
            DisposeDisplayImageIfOwned();
            if (pictureBox1 != null)
                pictureBox1.Image = null;

            DisposeBitmap(ref thumbnail_image);
            main_image = null;
            _wholeImageEffect = Kiritori.Views.LiveCapture.LiveFrameEffect.None;
            _wholeImageMosaicBlockSize = 16;
            DisposeBitmap(ref _originalStill);
            ReleaseProcessedImageCache();
            DisposeImage(ref _originalImage);
            _imageSourcePath = null;
            UpdateImageEffectMenuState();
        }

        private void AssignMainImage(Bitmap bitmap, string sourcePath)
        {
            ResetImageState();

            _originalImage = bitmap;
            main_image = bitmap;
            _imageSourcePath = sourcePath;

            if (_originalImage != null)
                _originalImage.Tag = sourcePath;
            UpdateImageEffectMenuState();
        }

        private void DisposeRuntimeResources()
        {
            if (_runtimeResourcesDisposed) return;
            _runtimeResourcesDisposed = true;
            WindowShortcutMap.CommittedChanged -= RefreshWindowShortcutMenus;

            if (_settingsHandler != null)
            {
                try { Properties.Settings.Default.PropertyChanged -= _settingsHandler; } catch { }
                _settingsHandler = null;
            }

            if (_cultureChangedHandler != null)
            {
                try { SR.CultureChanged -= _cultureChangedHandler; } catch { }
                _cultureChangedHandler = null;
            }

            try { _overlayTimer?.Stop(); } catch { }
            try { _zoomAnimTimer?.Stop(); } catch { }

            DisposeAnnotationPalette();
            DisposeExtendedAnnotationResources();
            ResetImageState();

            _hoverActionTip?.Dispose();
            _hoverActionTip = null;

            try { _overlayFont?.Dispose(); } catch { }
            _overlayFont = null;

            if (this.Icon != null)
            {
                try { this.Icon.Dispose(); } catch { }
                this.Icon = null;
            }
        }
        #endregion
    }
}
