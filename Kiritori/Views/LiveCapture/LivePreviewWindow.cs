using Kiritori.Helpers;
using Kiritori.Services.History;
using Kiritori.Services.Extensions;
using Kiritori.Services.Logging;
using Kiritori.Services.Recording;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Kiritori.Views.LiveCapture
{
    internal class GifRecordOptions
    {
        public int GifFps { get; set; } = 10;
        public bool UseOptimization { get; set; } = true;
        public int MaxWidth { get; set; } = 0; // あれば
    }
    public partial class LivePreviewWindow : Form
    {
        private volatile LiveCaptureBackend _backend;
        private Bitmap _latest;
        private Bitmap _effectFrame;
        private Bitmap _effectSource;
        private LiveFrameEffect _frameEffect;
        private int _mosaicBlockSize = 12;
        private Size _hudRectBasisClient;
        private int _hudRectBasisDpi;
        private bool _tempExcludeUntilFirstFrame = false;
        private readonly object _frameSync = new object();
        private int _frameInvalidatePending;
        public Rectangle CaptureRect { get; set; }   // Physical virtual-desktop pixels.
        public Rectangle SourceRectPhysical { get; set; } = Rectangle.Empty;
        internal CaptureSourceIdentity SelectedCaptureSource { set => _selectedSourceIdentity = value; }
        public bool AutoTopMost { get; set; } = true;
        private ContextMenuStrip _ctx;
        private ToolStripMenuItem
            _miCapture, _miOCR, _miLivePreview,
            //_miFileRoot, _miEditRoot, _miViewRoot, _miWindowRoot, _miZoomRoot,
            _miOriginal, _miZoomIn, _miZoomOut, _miZoomPct,
            _miOpacity, _miPauseResume, _miSaveCurrentFrame, _miOpenPausedFrame, _miRealign, _miTopMost, _miClose,
            _miPref, _miExit, _miTitlebar, _miShowStats, _miHighlight,
            _miPolicyRoot, _miPolicyAlways, _miPolicyHash, _miPolicyLowCopy, _miPolicyAdaptive,
            _miBackendRoot, _miBackendAuto, _miBackendGpu, _miBackendGdi,
            _miRecording, _miPrivacy, _miRecordingGif;

        private float _zoom = 1.0f;     // 表示倍率（1.0=100%）
        private volatile bool _paused = false;
        private int _closing;
        public MainApplication MainApp { get; set; }
        private TitleIconBadger _iconBadge;

        // ---- Win32 定義
        const int GWL_STYLE = -16;
        const int WS_CAPTION = 0x00C00000;
        const int WS_THICKFRAME = 0x00040000;
        const int WS_BORDER = 0x00800000;

        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOZORDER = 0x0004;
        const uint SWP_NOACTIVATE = 0x0010;
        const uint SWP_FRAMECHANGED = 0x0020;

        const int WM_NCLBUTTONDOWN = 0x00A1;
        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_LBUTTONUP = 0x0202;
        const int WM_NCCALCSIZE = 0x0083;
        const int WM_NCHITTEST = 0x0084;

        const int HTCLIENT = 1, HTCAPTION = 2;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        // ---- HUD（Pause/Resume）描画用
        private System.Windows.Forms.Timer _fadeTimer;
        private int _hudAlpha = 0, _hudTargetAlpha = 0; // 0..200
        private Rectangle _hudRect;
        private bool _hudHot = false, _hudDown = false;
        private bool _hudCursorIsHand = false;
        private const int HUD_INTERACTABLE_ALPHA = 80;
        private bool IsHudInteractable() => _hudAlpha >= HUD_INTERACTABLE_ALPHA && !_hudRect.IsEmpty;

        // === SnapWindow互換：ホバー強調設定（外観） ===
        private bool _hoverEnabled = false;
        private Color _hoverColor = Color.DeepSkyBlue;  // SnapWindow同等の鮮やか系を既定に
        private int _hoverAlphaPercent = 60;          // 0-100（SnapWindow互換の%表現）
        private int _hoverThicknessPx = 3;           // 論理px（DPIで実厚算出）

        // 強調枠のフェード（LivePreviewではフェードを活かす）
        private int _hoverAlpha = 0;                 // 実アルファ（0..200程度）
        private int _hoverTargetAlpha = 0;
        private const int HOVER_ALPHA_ON = 160;
        private const int HOVER_ALPHA_OFF = 0;

        // private Stopwatch _fpsWatch = new Stopwatch();
        private volatile int _maxFps = 15; // 0 = unlimited
        private ToolStripMenuItem _miFpsRoot;
        private ToolStripMenuItem[] _miFpsItems;
        private readonly int[] _fpsChoices = new[] { 5, 10, 15, 30, 60, 0 }; // 0=無制限

        // 影トグル・タブバー
        private bool _shadowTabless = true;
        private ToolStripMenuItem _miShadow;
        private int _origStyle = 0;
        private bool _captionHidden = false;
        private bool OverlayEnabled = true;
        private string _overlayText = null;
        private DateTime _overlayStart;
        private readonly int _overlayDurationMs = 2000;
        private readonly int _overlayFadeMs = 300;
        private System.Windows.Forms.Timer _overlayTimer;
        private Font _overlayFont = UiFont.Create(10f);
        private string _paintFontCulture;
        // private int _dpi = 96;


        // クリック→ドラッグ判定用
        private bool _maybeDrag = false;
        private System.Drawing.Point _downClient;
        private bool _inSizingLoop = false;
        private bool _aspectLockOnShift = true;
        private float _aspectRatio = 0f;
        private bool _useImageAspectIfAvailable = false;
        private bool _isDraggingWindow = false;
        private bool _downOnHud = false;
        private System.Drawing.Point _downScreen;
        private int _downTick;
        private const int DRAG_SLOP = 6;   // px
        private const int CLICK_MS = 300; // ms
        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS
        {
            public int cxLeftWidth;
            public int cxRightWidth;
            public int cyTopHeight;
            public int cyBottomHeight;
        }
        private const int MOVE_STEP = 3;
        private const int SHIFT_MOVE_STEP = MOVE_STEP * 10;

        // プロセス表示
        private bool _showStats = true;
        //private int _frameCount = 0;
        private int _fps = 0;
        private System.Threading.Timer _perfTimer;
        private readonly Process _currentProcess = Process.GetCurrentProcess();
        private TimeSpan _lastCpuTime;
        private double _cpuUsage = 0;
        private long _memUsage = 0;

        // 画面ハッシュ（差分検出用）
        //private ulong _lastHash = 0;
        //private int _lastW = 0, _lastH = 0;
        //private int _consecutiveSkips = 0; // (任意) 連続スキップ数の統計
        private int _lastFrameHash = -1;               // 直近に「表示した」フレームのハッシュ
        private Size _lastFrameSize = Size.Empty;      // 直近に「表示した」フレームの元画像サイズ
        private Size _lastPresentedClientSize = Size.Empty; // 直近に「表示した」時点の ClientSize
        private const int GOLDEN_RATIO = unchecked((int)0x9e3779b9);
        private volatile RenderPolicy _policy = RenderPolicy.AlwaysDraw;
        private bool _forceDrawOnResize = true;
        // スキップ用の基準
        private Bitmap _lastPresentedFrame;

        // メトリクス（ログ用 任意）
        private long _hashTimeTicksTotal = 0, _drawTimeTicksTotal = 0;
        private int _hashCount = 0, _drawCount = 0, _skipCount = 0;
        private int _adaptiveSkipStreak = 0;
        private volatile int _effectiveBackendFps = -1;
        private LiveCaptureBackendMode _captureBackendMode = LiveCaptureBackendMode.Auto;
        private string _effectiveCaptureBackend = "GDI";
        private const int AdaptiveThrottleAfterSkips = 8;
        private int _srcCount = 0;   // 1秒窓の“入力(到来)”フレーム数
        private int _dispCount = 0;  // 1秒窓の“描画”フレーム数
        private int _srcFps = 0;     // 表示用：直近1秒の入力FPS
        private int _dispFps = 0;    // 表示用：直近1秒の描画FPS
        // 閉じるボタン
        private Rectangle _lastInlineClosePaint;
        private bool _hoverClose = false;
        private bool _closeDown = false;
        private bool _windowHot = false; // マウスがウィンドウ上にあるか
        // タイトルバーがある時は OS の×があるので自前は非表示にする
        private bool ShouldShowInlineClose() => _captionHidden && _windowHot;
        private CaptureExclusionState _privacyState = CaptureExclusionState.Unknown;
        private volatile bool _privacyFailure;
        private bool _privacyRequired = Properties.Settings.Default.LivePreviewPrivacyMode;
                                                      // private bool _closing = false;
        private bool _deferReveal = true;       // 最初は隠しておく
        private volatile bool _shownOnce = false;        // OnShown を通過したか
        private volatile bool _firstFrameReady = false;  // 初回フレームが用意できたか
        private DateTime _revealStart;
        private System.Windows.Forms.Timer _revealGuard;

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS margins);
        // ライブプレビュー側のフィールド例
        private GifRecordOptions _gifOpt;
        private List<Bitmap> _gifFrames;
        private List<int>    _gifDelaysCs;
        private Stopwatch _gifTick = new Stopwatch();
        private readonly object _gifSync = new object();
        private System.Diagnostics.Stopwatch _gifClock = new System.Diagnostics.Stopwatch();
        private long _gifLastMs = -1;            // 最後にサンプルした時刻(ms)
        private int _gifPendingDelayCs = 0;    // 直近フレームに積む遅延(centiseconds)
        private int _gifStopGate = 0; // 0:未停止, 1:停止中
        private System.Windows.Forms.Timer _gifLimitTimer;
        private CancellationTokenSource _gifStartCts;
        private readonly FrameRateDeadline _gifInputDeadline = new FrameRateDeadline(Stopwatch.Frequency);
        private static bool _gifStartNoticeShownOnce = false;
        private bool _suppressGifCheckedChanged = false; // チェックイベントの一時無効化
        private int _gifIgnoreUntilTick = 0;             // このTickまではフレーム無視
        private const int GIF_UI_GUARD_MS = 220;         // UIが消えるのを待つ時間
        private const int GifQueueCapacity = 120;
        private const int GifMaxBufferedFrames = 1800;
        private const long GifMaxBufferedBytes = 512L * 1024 * 1024;
        private long _gifBufferedBytes;
        private long _gifQueuedBytes; // queued, worker-owned, and one trailing raw sample
        private Bitmap _gifTrailingFrame;
        private LiveFrameEffect _gifTrailingEffect;
        private int _gifTrailingMosaic;
        private LiveCaptureBackend _gifTrailingBackend;
        private int _gifTrailingGeneration;
        private long _gifTrailingCapturedMs;
        private System.Threading.Timer _gifTrailingTimer;
        private int _gifObservedGeneration = -1;
        private long _gifObservedSequence;
        // GIFワーカースレッド（前処理を非同期化）
        private BlockingCollection<(Bitmap bmp, int deltaCs)> _gifQueue;
        private Thread _gifWorkerThread;

        // OnPaint キャッシュリソース（毎フレーム生成コストを削減）
        private Font _statFont;         // 9pt Segoe UI（通常HUD）
        private Font _pausedFont;       // 12pt bold（PAUSEDテキスト）
        private SolidBrush _statFgBrush;          // White
        private SolidBrush _statPausedFgBrush;    // Yellow
        private SolidBrush _statShadowBrush;      // 128,0,0,0
        private SolidBrush _statPausedShadowBrush;// 160,0,0,0
        private SolidBrush _statBgBrush;          // 130,0,0,0
        private PropertyChangedEventHandler _appearanceSettingsChangedHandler;
        private PropertyChangedEventHandler _renderPolicySettingsChangedHandler;
        private PropertyChangedEventHandler _captureBackendSettingsChangedHandler;

        public LivePreviewWindow()
        {
            InitializeComponent();
            UiFont.Bind(this, 9f);
            this.DoubleBuffered = true;
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

            this.KeyPreview = true;
            InitPaintCache();
            LoadHoverAppearanceFromSettings();

            _appearanceSettingsChangedHandler = (s, e) =>
            {
                if (e.PropertyName == nameof(Properties.Settings.Default.HoverHighlightColor) ||
                    e.PropertyName == nameof(Properties.Settings.Default.HoverHighlightAlphaPercent) ||
                    e.PropertyName == nameof(Properties.Settings.Default.HoverHighlightThickness) ||
                    e.PropertyName == nameof(Properties.Settings.Default.HoverHighlightEnabled) ||
                    e.PropertyName == nameof(Properties.Settings.Default.OverlayEnabled))
                {
                    LoadHoverAppearanceFromSettings();
                    Invalidate();
                }
            };
            Properties.Settings.Default.PropertyChanged += _appearanceSettingsChangedHandler;
            try
            {
                var v = Properties.Settings.Default.LivePreviewMaxFps;
                _maxFps = LiveFrameDemand.NormalizePreviewFps(v);
            }
            catch { _maxFps = 15; }
            try
            {
                int v = Properties.Settings.Default.LivePreviewRenderPolicy;
                _policy = ParseRenderPolicy(v);
            }
            catch { _policy = RenderPolicy.AlwaysDraw; }
            try
            {
                int v = Properties.Settings.Default.LivePreviewCaptureBackend;
                _captureBackendMode = Enum.IsDefined(typeof(LiveCaptureBackendMode), v)
                    ? (LiveCaptureBackendMode)v
                    : LiveCaptureBackendMode.Auto;
            }
            catch { _captureBackendMode = LiveCaptureBackendMode.Auto; }
            _renderPolicySettingsChangedHandler = (s, e) =>
            {
                if (e.PropertyName == nameof(Properties.Settings.Default.LivePreviewRenderPolicy))
                {
                    int nv = Properties.Settings.Default.LivePreviewRenderPolicy;
                    _policy = ParseRenderPolicy(nv);
                    if (_policy != RenderPolicy.AlwaysDraw && _directGpuBackend != null)
                        RequestCpuFallback("render policy");
                    ApplyBackendFrameOwnershipMode();
                    Log.Debug($"RenderPolicy changed to: {_policy}", "LivePreview");
                }
            };
            Properties.Settings.Default.PropertyChanged += _renderPolicySettingsChangedHandler;
            _captureBackendSettingsChangedHandler = (s, e) =>
            {
                if (e.PropertyName != nameof(Properties.Settings.Default.LivePreviewCaptureBackend)) return;
                int value = Properties.Settings.Default.LivePreviewCaptureBackend;
                var mode = Enum.IsDefined(typeof(LiveCaptureBackendMode), value)
                    ? (LiveCaptureBackendMode)value
                    : LiveCaptureBackendMode.Auto;
                if (mode == _captureBackendMode) return;

                if (IsHandleCreated && !IsDisposed && !Disposing)
                {
                    try { BeginInvoke((Action)(() => RestartCaptureBackend(mode))); }
                    catch (ObjectDisposedException) { _captureBackendMode = mode; }
                    catch (InvalidOperationException) { _captureBackendMode = mode; }
                }
                else
                    _captureBackendMode = mode;
            };
            Properties.Settings.Default.PropertyChanged += _captureBackendSettingsChangedHandler;

            BuildOverlay();
            WireHoverHandlers();

            BuildContextMenu();
            this.ContextMenuStrip = _ctx;

            this.Opacity = 0.0; // 初回白チラ防止
            this.BackColor = Color.Black;

            // _fpsWatch.Start();

            // 1秒ごとにCPU/メモリ更新
            // _perfTimer = new System.Threading.Timer(UpdatePerf, null, 1000, 1000);
            _lastCpuTime = _currentProcess.TotalProcessorTime;
            Application.ApplicationExit += LivePreviewWindow_ApplicationExit;
        }
        private static string RectStr(Rectangle r) => $"({r.X},{r.Y}) {r.Width}x{r.Height}";
        private static string RectStr(RECT r) => $"({r.Left},{r.Top}) {r.Right - r.Left}x{r.Bottom - r.Top}";
        private static string InsetsStr(NcInsets i) => $"L{i.Left} T{i.Top} R{i.Right} B{i.Bottom}";
        private void EnsureHudRect()
        {
            // ClientSize / DPI が変わっていたら HUD を再計算
            if (_hudRect.IsEmpty ||
                _hudRectBasisDpi != this.DeviceDpi ||
                _hudRectBasisClient != this.ClientSize)
            {
                CenterOverlay();
                _hudRectBasisDpi = this.DeviceDpi;
                _hudRectBasisClient = this.ClientSize;
            }
        }

        // ===========================================================================

        private void RevealIfReady()
        {
            if (_privacyFailure || !_deferReveal) return;
            if (!_shownOnce || !_firstFrameReady) return;

            if (!SetPrivacyCheckedOpacity(1.0)) return;
            _deferReveal = false;
            try { _revealGuard?.Stop(); } catch { }
            Log.Debug("[LivePreview] Revealed (Opacity=1)", "LivePreview");
        }

        private Rectangle PhysicalCaptureRect =>
            DpiUtil.ResolvePhysicalCapture(SourceRectPhysical, CaptureRect);

        private Size GetDesiredClientPhysical() =>
            DpiUtil.ZoomPhysicalSize(PhysicalCaptureRect, _zoom);

        private void SnapClientSizePhysical(Size wantClientPhysical, string tag)
        {
            // 現在のInsetsを使って外形を再計算 → 実測Client差分ぶんだけ詰める
            const int MAX_ITERS = 4;
            for (int i = 0; i < MAX_ITERS; i++)
            {
                if (!GetClientRect(this.Handle, out var crc)) break;
                int curW = crc.Right - crc.Left;
                int curH = crc.Bottom - crc.Top;

                int dW = wantClientPhysical.Width - curW;
                int dH = wantClientPhysical.Height - curH;
                if (dW == 0 && dH == 0) break;

                var ins = GetNcInsets();
                int outerW = wantClientPhysical.Width + ins.Left + ins.Right;
                int outerH = wantClientPhysical.Height + ins.Top + ins.Bottom;

                Log.Debug($"{tag}: SizeSnap#{i} cur={curW}x{curH} -> want={wantClientPhysical.Width}x{wantClientPhysical.Height} outer={outerW}x{outerH}", "LivePreview");

                SetWindowPos(this.Handle, IntPtr.Zero, this.Left, this.Top,
                    outerW, outerH, SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                if (!EnsureRequiredCaptureExclusion()) return;
            }
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch ((int)keyData)
            {
                // ==== 矢印移動（Ctrl不要 / Shiftで加速） ====
                case (int)HOTS.MOVE_LEFT: NudgeWindowBy(-MOVE_STEP, 0); return true;
                case (int)HOTS.MOVE_RIGHT: NudgeWindowBy(+MOVE_STEP, 0); return true;
                case (int)HOTS.MOVE_UP: NudgeWindowBy(0, -MOVE_STEP); return true;
                case (int)HOTS.MOVE_DOWN: NudgeWindowBy(0, +MOVE_STEP); return true;

                case (int)HOTS.SHIFT_MOVE_LEFT: NudgeWindowBy(-SHIFT_MOVE_STEP, 0); return true;
                case (int)HOTS.SHIFT_MOVE_RIGHT: NudgeWindowBy(+SHIFT_MOVE_STEP, 0); return true;
                case (int)HOTS.SHIFT_MOVE_UP: NudgeWindowBy(0, -SHIFT_MOVE_STEP); return true;
                case (int)HOTS.SHIFT_MOVE_DOWN: NudgeWindowBy(0, +SHIFT_MOVE_STEP); return true;

                // ==== 効果/フラグ ====
                // Ctrl + A : 最前面固定 ON/OFF（SnapWindowの FLOAT 相当）
                case (int)HOTS.FLOAT:
                    if (_miTopMost != null) _miTopMost.Checked = !_miTopMost.Checked;
                    else this.TopMost = !this.TopMost;
                    return true;
               // Ctrl + F : ホバー時の強調 ON/OFF相当）
                case (int)HOTS.HOVER:
                    if (_miHighlight != null) _miHighlight.Checked = !_miHighlight.Checked;
                    else _hoverEnabled = !_hoverEnabled;
                    return true;

                // Ctrl + D : ドロップシャドウ（タブレス影）ON/OFF
                case (int)HOTS.SHADOW:
                    if (_miShadow != null) _miShadow.Checked = !_miShadow.Checked;
                    else
                    {
                        _shadowTabless = !_shadowTabless;
                        if (_captionHidden && IsHandleCreated) ApplyTablessShadow(_shadowTabless);
                    }
                    return true;

                // ==== ズーム ====
                case (int)HOTS.ZOOM_ORIGIN_MAIN:
                case (int)HOTS.ZOOM_ORIGIN_NUMPAD:
                    SetZoom(1.0f, false, true); return true;

                case (int)HOTS.ZOOM_IN:
                    SetZoom(_zoom + 0.10f, false, true); return true;

                case (int)HOTS.ZOOM_OUT:
                    SetZoom(_zoom - 0.10f, false, true); return true;

                // ==== 位置 ====
                case (int)HOTS.LOCATE_ORIGIN_MAIN: // Ctrl + 9
                    RealignToKiritori(); return true;

                // ==== ウィンドウ制御 ====
                case (int)HOTS.MINIMIZE: // Ctrl + H
                    this.WindowState = FormWindowState.Minimized; return true;
                case (int)HOTS.TITLEBAR: // Ctrl + T
                    ToggleTitlebar(); return true;

                case (int)HOTS.CLOSE:   // Ctrl + W
                case (int)HOTS.ESCAPE:  // Esc
                    Log.Info("LivePreviewWindow closed by user", "LivePreview");
                    this.Close(); return true;
                case (int)HOTS.SPACE:   // Space
                    TogglePause(); return true;
                case (int)HOTS.INFO:    // Ctrl + I
                    _showStats = !_showStats;
                    // 表示ON：タイマー開始（未作成なら作る）
                    if (_showStats)
                    {
                        if (_perfTimer == null)
                        {
                            _lastCpuTime = _currentProcess.TotalProcessorTime;
                            _perfTimer = new System.Threading.Timer(UpdatePerf, null, 1000, 1000);
                        }
                    }
                    else
                    {
                        // 表示OFF：タイマー停止（必要なら軽量化）
                        try { _perfTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                        // 値は残しておいてOK（次回ON時にすぐ表示される）
                    }

                    Invalidate(); // 画面更新
                    return true;
                case (int)HOTS.RECORD:    // Ctrl + R
                    ToggleRecord(); return true;

                default:
                    return base.ProcessCmdKey(ref msg, keyData);
            }
        }
        private void NudgeWindowBy(int dx, int dy)
        {
            // BeginDragHighlight();       // 動いている間は強調
            // _kbdMoveDimmer.Stop();      // 連打で延長
            this.SetDesktopLocation(this.Location.X + dx, this.Location.Y + dy);
            // _kbdMoveDimmer.Start();     // 入力が止まったら EndDragHighlight()
        }
        private void LoadHoverAppearanceFromSettings()
        {
            try
            {
                _hoverEnabled = Properties.Settings.Default.HoverHighlightEnabled;
                _hoverColor = Properties.Settings.Default.HoverHighlightColor;
                _hoverAlphaPercent = Properties.Settings.Default.HoverHighlightAlphaPercent;   // 0–100 (%)
                _hoverThicknessPx = Properties.Settings.Default.HoverHighlightThickness;    // 論理px
                this.OverlayEnabled = Properties.Settings.Default.OverlayEnabled;
                // あり得る不正値を軽く矯正
                if (_hoverAlphaPercent < 0) _hoverAlphaPercent = 0;
                if (_hoverAlphaPercent > 100) _hoverAlphaPercent = 100;
                if (_hoverThicknessPx < 1) _hoverThicknessPx = 1;
            }
            catch
            {
                // フォールバック（設定未定義時）
                _hoverEnabled = false;
                _hoverColor = Color.DeepSkyBlue;
                _hoverAlphaPercent = 60;
                _hoverThicknessPx = 3;
            }
        }
        private void BeginDragHighlight()
        {
            _isDraggingWindow = true;
            SetHoverInstant(true);     // 即時ON
        }

        private void EndDragHighlight()
        {
            _isDraggingWindow = false;
            var ptClient = PointToClient(Cursor.Position);
            SetHoverInstant(this.ClientRectangle.Contains(ptClient)); // 中ならON/外ならOFF
        }

        // 背景消去しない（_latest を全面に描く & フリッカ抑制）
        protected override void OnPaintBackground(PaintEventArgs e) { /* no-op */ }

        private static RenderPolicy ParseRenderPolicy(int value)
        {
            switch (value)
            {
                case 1: return RenderPolicy.HashSkip;
                case 2: return RenderPolicy.LowCopyGdi;
                case 3: return RenderPolicy.AdaptiveHashThrottle;
                default: return RenderPolicy.AlwaysDraw;
            }
        }

        private bool UsesTransferFrameOwnership()
        {
            // The backend already creates a dedicated Bitmap for each event.
            // Transfer it to the presentation layer for every policy so the
            // normal path never clones the full frame a second time.
            return true;
        }

        private string GetRenderPolicyLabel()
        {
            switch (_policy)
            {
                case RenderPolicy.HashSkip: return "Hash";
                case RenderPolicy.LowCopyGdi: return "LowCopy";
                case RenderPolicy.AdaptiveHashThrottle: return "Adaptive";
                default: return "Always";
            }
        }

        private bool UsesHashComparison()
        {
            return _policy == RenderPolicy.HashSkip || _policy == RenderPolicy.AdaptiveHashThrottle;
        }

        private void ApplyBackendFrameOwnershipMode()
        {
            var gdi = _backend as GdiCaptureBackend;
            if (gdi != null)
                gdi.TransferFrameOwnership = UsesTransferFrameOwnership();
        }

        private bool TryStartGpuBackend(Rectangle physical, out Exception error)
        {
            error = null;
            if (!WindowsGraphicsCaptureBackend.CanCapture(physical, out string reason))
            {
                error = new NotSupportedException(reason);
                return false;
            }
            var backend = new WindowsGraphicsCaptureBackend
            {
                CaptureRect = physical,
                CaptureRectPhysical = physical,
                SourceIdentity = _selectedSourceIdentity,
            };
            TryConfigureDirectPreview(backend);
            if (_privacyFailure) { backend.Dispose(); return false; }
            try { AttachBackend(backend, "GPU/WGC"); return true; }
            catch (Exception ex)
            {
                error = ex;
                RetireDirectUi(backend, "backend initialization");
                try { backend.Dispose(); } catch { }
                return false;
            }
        }

        private void StartGdiBackend(Rectangle physical)
        {
            var backend = new GdiCaptureBackend
            {
                CaptureRect = physical,
                CaptureRectPhysical = physical,
                SourceIdentity = _selectedSourceIdentity,
                TransferFrameOwnership = UsesTransferFrameOwnership(),
                ExcludeWindow = _privacyState == CaptureExclusionState.Excluded ? Handle : IntPtr.Zero,
            };
            try { AttachBackend(backend, "GDI"); }
            catch { try { backend.Dispose(); } catch { } throw; }
        }

        private void StartSelectedCaptureBackend(bool showFallbackOverlay)
        {
            if (_sourceChanged || _privacyFailure) return;
            Rectangle physical = PhysicalCaptureRect;

            bool wantsGpu = _captureBackendMode != LiveCaptureBackendMode.Gdi;
            Exception gpuError = null;
            if (wantsGpu && TryStartGpuBackend(physical, out gpuError))
                return;
            if (_privacyFailure) return;

            if (wantsGpu)
            {
                Log.Warn("GPU capture unavailable; falling back to GDI: " + gpuError?.Message, "LivePreview");
                if (showFallbackOverlay) ShowOverlay(SR.T("Overlay.GpuUnavailable", "GPU UNAVAILABLE - USING GDI"));
            }
            if (gpuError is CaptureSourceChangedException || _selectedSourceIdentity == null ||
                !_selectedSourceIdentity.Matches(physical))
            {
                HandleSourceChanged();
                return;
            }
            try { StartGdiBackend(physical); }
            catch (CaptureSourceChangedException) { HandleSourceChanged(); }
        }

        private async void RestartCaptureBackend(LiveCaptureBackendMode mode)
        {
            if (_sourceChanged || _privacyFailure) return;
            if (_directGpuBackend != null && !await EnsureCpuPreviewAsync("capture backend change")) return;
            if (_sourceChanged || _privacyFailure || IsDisposed || Disposing) return;
            _captureBackendMode = mode;
            if (Properties.Settings.Default.LivePreviewCaptureBackend != (int)mode)
            {
                Properties.Settings.Default.LivePreviewCaptureBackend = (int)mode;
                try { Properties.Settings.Default.Save(); } catch { }
            }

            if (!PrepareCaptureExclusion()) return;
            StopCaptureBackend();
            StartSelectedCaptureBackend(showFallbackOverlay: true);
            if (_sourceChanged) return;
            ShowOverlay(SR.F("Overlay.Backend", "CAPTURE: {0}", _effectiveCaptureBackend));
            ResetFpsWindow();
            SyncBackendMenuChecks();
        }

        private void SyncBackendMenuChecks()
        {
            if (_miBackendAuto == null) return;
            _miBackendAuto.Checked = _captureBackendMode == LiveCaptureBackendMode.Auto;
            _miBackendGpu.Checked = _captureBackendMode == LiveCaptureBackendMode.WindowsGraphicsCapture;
            _miBackendGdi.Checked = _captureBackendMode == LiveCaptureBackendMode.Gdi;
            _miBackendRoot.Text = $"{SR.T("Menu.CaptureBackend", "Capture backend")} ({_effectiveCaptureBackend})";
        }

        // ===== HUD/枠 初期化（タイマーなど） =====
        private void BuildOverlay()
        {
            CenterOverlay();

            _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 }; // ~60fps
            _fadeTimer.Tick += (s, e) =>
            {
                bool anyChanged = false;

                // HUD 補間
                int curHud = _hudAlpha;
                int stepHud = 20;
                if (curHud < _hudTargetAlpha) curHud = Math.Min(_hudTargetAlpha, curHud + stepHud);
                else if (curHud > _hudTargetAlpha) curHud = Math.Max(_hudTargetAlpha, curHud - stepHud);
                if (curHud != _hudAlpha) { _hudAlpha = curHud; anyChanged = true; }

                // 強調枠 補間（SnapWindowは即時だが、LivePreviewはフェードを維持）
                // int curHover = _hoverAlpha;
                // int stepHover = 24;
                // if (curHover < _hoverTargetAlpha) curHover = Math.Min(_hoverTargetAlpha, curHover + stepHover);
                // else if (curHover > _hoverTargetAlpha) curHover = Math.Max(_hoverTargetAlpha, curHover - stepHover);
                // if (curHover != _hoverAlpha) { _hoverAlpha = curHover; anyChanged = true; }
                if (_hoverAlpha != _hoverTargetAlpha) { _hoverAlpha = _hoverTargetAlpha; anyChanged = true; }
                if (anyChanged)
                {
                    var inv = Rectangle.Union(GetHudInvalidateRect(), GetHoverInvalidateRect());
                    if (!inv.IsEmpty) Invalidate(inv);
                }

                if (_hudAlpha == _hudTargetAlpha && _hoverAlpha == _hoverTargetAlpha)
                    _fadeTimer.Stop();
            };
            _overlayTimer = new System.Windows.Forms.Timer { Interval = 33 };
            _overlayTimer.Tick += (s, e) =>
            {
                if (this.IsDisposed || this.Disposing || !this.IsHandleCreated || !this.Visible)
                {
                    _overlayTimer.Stop();
                    return;
                }

                if (_overlayText == null)
                {
                    _overlayTimer.Stop();
                    return;
                }

                if ((DateTime.Now - _overlayStart).TotalMilliseconds > _overlayDurationMs)
                {
                    if (!_overlayLastRect.IsEmpty) Invalidate(_overlayLastRect);
                    _overlayLastRect = Rectangle.Empty;
                    _overlayText = null;
                    _overlayTimer.Stop();
                    return;
                }

                try
                {
                    // Invalidate を使う方式の方が安定する
                    using (var g = this.CreateGraphics())
                    {
                        var curr = ComputeOverlayRect(g, _overlayText ?? "");
                        var inv = _overlayLastRect.IsEmpty ? curr : Rectangle.Union(_overlayLastRect, curr);
                        _overlayLastRect = curr;
                        if (!inv.IsEmpty) Invalidate(inv);
                    }
                }
                catch (ObjectDisposedException) { /* ignore */ }
                catch (InvalidOperationException) { /* ignore */ }
            };
        }
        private Rectangle _overlayLastRect = Rectangle.Empty;
        private Rectangle ComputeOverlayRect(Graphics g, string text)
        {
            EnsureLivePaintFonts();
            if (_overlayFont == null) return Rectangle.Empty;
            float scale = this.DeviceDpi / 96f;
            int padding = (int)Math.Ceiling(10 * scale);
            int margin = (int)Math.Ceiling(12 * scale);

            // パディングの無い厳密な測定
            var flags = TextFormatFlags.NoPadding;
            var ts = TextRenderer.MeasureText(g, text, _overlayFont, new Size(int.MaxValue, int.MaxValue), flags);

            int w = ts.Width + padding * 2;
            int h = ts.Height + padding * 2;

            int x = this.ClientSize.Width - w - margin;
            int y = this.ClientSize.Height - h - margin;

            if (x < 0) x = 0;
            if (y < 0) y = 0;

            return new Rectangle(x, y, w, h);
        }
        public void ShowOverlay(string text)
        {
            if (!this.OverlayEnabled) return;

            const int MIN_W = 100;
            const int MIN_H = 50;
            if (this.ClientSize.Width < MIN_W || this.ClientSize.Height < MIN_H) return;

            _overlayText = text ?? "";
            _overlayStart = DateTime.Now;

            // 初回の無効化（前回も消す）
            using (var g = this.CreateGraphics())
            {
                var curr = ComputeOverlayRect(g, _overlayText);
                var inv = _overlayLastRect.IsEmpty ? curr : Rectangle.Union(_overlayLastRect, curr);
                _overlayLastRect = curr;
                if (!inv.IsEmpty) Invalidate(inv);
            }

            _overlayTimer.Start();
        }

        private int DpiScale(int px) => (int)Math.Round(px * this.DeviceDpi / 96.0);

        private static Rectangle CalculatePlaybackHudRect(Size size, int dpi)
        {
            float scale = Math.Max(1, dpi) / 96f;
            int safePad = Math.Max(1, (int)Math.Round(8 * scale));
            int maxD = Math.Min(size.Width, size.Height) - safePad * 2;
            int d = Math.Min(Math.Max(1, (int)Math.Round(120 * scale)), maxD);
            int minD = Math.Max(1, (int)Math.Round(56 * scale));
            if (d < minD) return Rectangle.Empty;
            return new Rectangle((size.Width - d) / 2, (size.Height - d) / 2, d, d);
        }

        private void CenterOverlay()
        {
            if (_inSizingLoop) return;
            _hudRect = CalculatePlaybackHudRect(ClientSize, DeviceDpi);
        }

        private void WireHoverHandlers()
        {
            this.MouseEnter += (s, e) =>
            {
                SetInlineCloseWindowHot(true);
                ShowPlaybackOverlay(); // ← PAUSE中でも通常どおり点灯
            };

            this.MouseMove += (s, e) =>
            {
                ShowPlaybackOverlay(); // ← PAUSE中でも通常どおり点灯

                var me = (MouseEventArgs)e;
                bool inside = !_hudRect.IsEmpty && _hudRect.Contains(me.Location);
                bool canClick = inside && IsHudInteractable();

                if (inside != _hudHot)
                {
                    _hudHot = inside;
                    Invalidate(GetHudInvalidateRect());
                }
                UpdateCloseHover(me.Location);

                // if (canClick && !_hudCursorIsHand) { Cursor = Cursors.Hand; _hudCursorIsHand = true; }
                // else if (!canClick && _hudCursorIsHand) { Cursor = Cursors.Default; _hudCursorIsHand = false; }
            };

            this.MouseLeave += (s, e) =>
            {
                SetInlineCloseWindowHot(false);

                _hudHot = _hudDown = false;
                _hoverTargetAlpha = HOVER_ALPHA_OFF;
                if (!_fadeTimer.Enabled) _fadeTimer.Start();
                FadeOutOverlay();

                var inv = Rectangle.Union(GetHudInvalidateRect(), GetHoverInvalidateRect());
                if (!inv.IsEmpty) Invalidate(inv);

                // if (_hudCursorIsHand) { Cursor = Cursors.Default; _hudCursorIsHand = false; }
            };
        }
        private void RefreshHoverStateByCursor()
        {
            if (_inSizingLoop) return;
            if (_fadeTimer == null) return;

            try
            {
                // いまのカーソル位置がクライアント内か
                var screen = Cursor.Position;
                var client = this.PointToClient(screen);
                bool inside = this.Visible && this.ClientRectangle.Contains(client);

                SetInlineCloseWindowHot(inside);
                UpdateCloseHover(client);

                // HUDは中にいる時だけ点灯、枠は即時 ON/OFF
                _hudTargetAlpha = (inside && !_hudRect.IsEmpty) ? 140 : 0;
                SetHoverInstant(inside);

                if (!_fadeTimer.Enabled) _fadeTimer.Start();

                var inv = Rectangle.Union(GetHudInvalidateRect(), GetHoverInvalidateRect());
                if (!inv.IsEmpty) Invalidate(inv);
            }
            catch (Exception ex)
            {
                Log.Error($"RefreshHoverStateByCursor failed: {ex.Message}", "LivePreview");
            }
        }

        private void ShowPlaybackOverlay()
        {
            if (_inSizingLoop) return;
            if (_fadeTimer == null) return;
            try
            {
                EnsureHudRect();

                _hudTargetAlpha = _hudRect.IsEmpty ? 0 : 140;  // HUDは従来通りフェード

                SetHoverInstant(_hoverEnabled);   // ON時のみ強調

                if (!_fadeTimer.Enabled) _fadeTimer.Start();   // HUD用
            }
            catch (Exception ex)
            {
                Log.Error($"ShowPlaybackOverlay failed: {ex.Message}", "LivePreview");
            }
        }

        private void HideOverlay()
        {
            try
            {
                if (_fadeTimer == null) return;
                _hudHot = _hudDown = false;
                EnsureHudRect();
                _hudTargetAlpha = 0;       // HUDはフェードアウト
                SetHoverInstant(false);    // ホバーは即時OFF

                if (!_fadeTimer.Enabled) _fadeTimer.Start();   // HUD用
                if (_hudCursorIsHand) { Cursor = Cursors.Default; _hudCursorIsHand = false; }
            }
            catch (Exception ex)
            {
                Log.Error($"HideOverlay failed: {ex.Message}", "LivePreview");
            }
        }

        private void FadeOutOverlay()
        {
            try
            {
                EnsureHudRect();
                _hudTargetAlpha = 0;       // HUDのみフェード
                SetHoverInstant(false);    // ホバーは即時OFF
                if (!_fadeTimer.Enabled) _fadeTimer.Start();
            }
            catch (Exception ex)
            {
                Log.Error($"FadeOutOverlay early exit failed: {ex.Message}", "LivePreview");
            }
        }
        // The painted plate and hit target share the same rectangle. Keep
        // clear of the native resize border, including tiny preview windows.
        private static Rectangle CalculateInlineCloseRect(Size size, int dpi)
        {
            float scale = Math.Max(1, dpi) / 96f;
            int preferred = Math.Max(1, (int)Math.Round(32 * scale));
            int minimum = Math.Max(1, (int)Math.Round(24 * scale));
            int preferredPad = Math.Max(1, (int)Math.Round(16 * scale));
            int safePad = Math.Max(8, dpi * 8 / 96) + 1;
            int shortest = Math.Min(size.Width, size.Height);
            int pad = Math.Min(preferredPad, (shortest - minimum) / 2);
            if (pad < safePad) return Rectangle.Empty;
            int button = Math.Min(preferred, shortest - 2 * pad);
            if (button < minimum) return Rectangle.Empty;
            var hud = CalculatePlaybackHudRect(size, dpi);
            var center = new Point(size.Width / 2, size.Height / 2);
            // Keep center double-click playback available even below the
            // HUD's minimum display size.
            bool CanPlace(Rectangle candidate) =>
                !candidate.IntersectsWith(hud) && !candidate.Contains(center);
            var close = new Rectangle(size.Width - pad - button, pad, button, button);
            if (CanPlace(close)) return close;

            // The HUD's entire rectangle is clickable, not just its circular
            // artwork. Try a compact corner button with equal safe margins;
            // if there is still no room, retain play/pause and use the existing
            // context-menu Close or Alt+F4. Never overlap a destructive target
            // with playback, even while the HUD is fading in/out.
            close = new Rectangle(size.Width - pad - minimum, pad, minimum, minimum);
            if (CanPlace(close)) return close;
            close = new Rectangle(size.Width - safePad - minimum, safePad, minimum, minimum);
            return CanPlace(close) ? close : Rectangle.Empty;
        }

        private Rectangle GetCloseRect() => CalculateInlineCloseRect(ClientSize, DeviceDpi);

        private void SetInlineCloseWindowHot(bool hot)
        {
            if (_windowHot == hot) return;
            _windowHot = hot;
            if (!hot) _hoverClose = false;
            var rect = GetCloseRect();
            if (!rect.IsEmpty) Invalidate(rect);
        }

        private void DrawInlineClose(Graphics g)
        {
            var rect = ShouldShowInlineClose() ? GetCloseRect() : Rectangle.Empty;
            if (_hudAlpha > 0 && rect.IntersectsWith(_hudRect)) rect = Rectangle.Empty;
            _lastInlineClosePaint = rect;
            if (rect.IsEmpty) return;

            bool highContrast = SystemInformation.HighContrast;
            bool pressed = _hoverClose && _closeDown;
            var back = highContrast
                ? (_hoverClose ? SystemColors.Highlight : SystemColors.Window)
                : pressed ? Color.FromArgb(139, 47, 50)
                : _hoverClose ? Color.FromArgb(105, 55, 59)
                : Color.FromArgb(238, 47, 49, 53);
            var edge = highContrast ? (_hoverClose ? SystemColors.HighlightText : SystemColors.WindowText)
                : Color.FromArgb(205, 104, 108, 114);
            var icon = highContrast ? (_hoverClose ? SystemColors.HighlightText : SystemColors.WindowText)
                : Color.WhiteSmoke;

            var state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                var frame = new Rectangle(rect.Left, rect.Top, rect.Width - 1, rect.Height - 1);
                int radius = Math.Min(Math.Max(1, DpiScale(7)), frame.Width / 2);
                using (var path = RoundedRect(frame, radius))
                using (var brush = new SolidBrush(back))
                using (var pen = new Pen(edge, Math.Max(1f, DeviceDpi / 96f)))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }
                UiIcon.Draw(g, rect, UiIconKind.Close, icon, Math.Min(DpiScale(18), rect.Width - 2));
            }
            finally { g.Restore(state); }
        }

        private void InvalidateInlineCloseLayout()
        {
            // During a paused resize/DPI change no frame may arrive to repaint
            // the old position. Invalidate both old and new rectangles.
            if (!_lastInlineClosePaint.IsEmpty) Invalidate(_lastInlineClosePaint);
            if (ShouldShowInlineClose())
            {
                var rect = GetCloseRect();
                if (!rect.IsEmpty) Invalidate(rect);
            }
        }

        private void BeginInlineClosePress()
        {
            _closeDown = true;
            _maybeDrag = _downOnHud = _hudDown = false;
            Capture = true;
            var rect = GetCloseRect();
            if (!rect.IsEmpty) Invalidate(rect);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!_closeDown || Capture) return;
            _closeDown = false;
            var rect = GetCloseRect();
            if (!rect.IsEmpty) Invalidate(rect);
        }

        private void UpdateCloseHover(Point clientPt)
        {
            bool old = _hoverClose;
            _hoverClose = IsPointOverClose(clientPt);

            if (old != _hoverClose)
            {
                var rect = GetCloseRect();
                if (!rect.IsEmpty) Invalidate(rect);
                if (_hoverClose) Cursor = Cursors.Hand;
                else if (_hudCursorIsHand) { /* HUDの手カーソルは既存で戻す */ }
                else Cursor = Cursors.Default;
            }
        }


        private void ApplyTablessShadow(bool enable)
        {
            try
            {
                var m = enable
                    ? new MARGINS { cxLeftWidth = 1, cxRightWidth = 1, cyTopHeight = 1, cyBottomHeight = 1 }
                    : new MARGINS();
                DwmExtendFrameIntoClientArea(this.Handle, ref m);
            }
            catch { /* 非対応OSは無視 */ }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Volatile.Read(ref _closing) != 0) return;
            if (_perfTimer == null)
                _perfTimer = new System.Threading.Timer(UpdatePerf, null, 1000, 1000);
            else
                _perfTimer.Change(1000, 1000);

            // 自ウィンドウをキャプチャ除外に追加
            if ((_privacyRequired || _tempExcludeUntilFirstFrame) && !ApplyCaptureExclusion(true) && _shownOnce && _privacyRequired)
                FailPrivacyClosed();
        }
        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (RecreatingHandle && _directGpuBackend != null) RequestCpuFallback("window handle recreation");
            if (!this.RecreatingHandle && _overlayTimer != null)
            {
                _overlayTimer.Stop();
                _overlayTimer.Dispose();
                _overlayTimer = null;
            }
            // 破棄中にタイマーが走らないよう即停止
            try { _perfTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
            base.OnHandleDestroyed(e);
        }


        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (_privacyFailure || !PrepareCaptureExclusion()) return;
            if (!_miTitlebar.Checked)
                HideCaptionBarTemporarily();
            if (_privacyFailure) return;
            _revealStart = DateTime.Now;
            _revealGuard = new System.Windows.Forms.Timer { Interval = 200 };
            _revealGuard.Tick += (s, _e) =>
            {
                if (!_deferReveal) { _revealGuard.Stop(); return; }
                var elapsed = (DateTime.Now - _revealStart).TotalMilliseconds;
                if (elapsed >= 1200)
                {
                    Log.Debug("[LivePreview] RevealGuard: timeout -> force reveal", "LivePreview");
                    if (!SetPrivacyCheckedOpacity(1.0)) return;
                    _deferReveal = false;
                    _revealGuard.Stop();
                }
            };
            _revealGuard.Start();

            var wantClient = GetDesiredClientPhysical();
            AlignClientTopLeftPhysical("OnLoad", AutoTopMost);
            ResizeToKeepClient(wantClient);
            SnapClientSizePhysical(wantClient, "OnLoad");
            if (_privacyFailure) return;
            AlignClientTopLeftPhysical("OnLoad", AutoTopMost);

            try
            {
                if (_selectedSourceIdentity == null)
                    _selectedSourceIdentity = CaptureSourceIdentity.Capture(PhysicalCaptureRect);
                TrySyncFirstCaptureIntoLatest();
            }
            catch (CaptureSourceChangedException) { HandleSourceChanged(); }
            StartFrameStatsTimer();
            Invalidate();

            try
            {
                Log.Debug($"OnLoad: DeviceDpi={this.DeviceDpi}, CaptionHidden={_captionHidden}, TopMost={this.TopMost}", "LivePreview");
                var ins = GetNcInsets();
                Log.Debug($"OnLoad: Insets {InsetsStr(ins)}", "LivePreview");
                Log.Debug($"OnLoad: Client={this.ClientSize.Width}x{this.ClientSize.Height}, Bounds={RectStr(new Rectangle(this.Left, this.Top, this.Width, this.Height))}", "LivePreview");
            }
            catch { /* no-op */ }

            // プライバシーモードの初期値を先に決める
            StartSelectedCaptureBackend(showFallbackOverlay: true);
            SyncBackendMenuChecks();

            // 初期同期キャプチャ（自分が写らない状態で実施）
            Log.Trace($"[LivePreview][BackendInit] {_effectiveCaptureBackend} backend started", "LivePreview");

            _iconBadge = new TitleIconBadger(this);
            RefreshLiveBadgeState();
            if (!_sourceChanged) ShowOverlay(SR.T("Overlay.LivePreview", "LIVE PREVIEW KIRITORI"));
        }


        private float GetCurrentAspect()
        {
            try
            {
                if (_useImageAspectIfAvailable)
                {
                    lock (_frameSync)
                    {
                        if (_latest != null && _latest.Width > 0 && _latest.Height > 0)
                            return (float)_latest.Width / _latest.Height;
                    }
                }

                var cs = this.ClientSize;
                if (cs.Width > 0 && cs.Height > 0) return (float)cs.Width / cs.Height;
            }
            catch { }
            return 1.0f;
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            var previousHud = GetHudInvalidateRect();
            base.OnDpiChanged(e);
            CenterOverlay();
            var currentHud = GetHudInvalidateRect();
            if (!previousHud.IsEmpty) Invalidate(previousHud);
            if (!currentHud.IsEmpty) Invalidate(currentHud);
            InvalidateInlineCloseLayout();
            UpdateDirectPreviewActivity(_previewActive);
        }

        protected override void OnResizeBegin(EventArgs e)
        {
            base.OnResizeBegin(e);
            _aspectRatio = GetCurrentAspect();
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            _aspectRatio = 0f;
            RefreshHoverStateByCursor();
        }
        private bool _firstFrameShown = false;

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            InvalidateInlineCloseLayout();

            var oldInv = GetHudInvalidateRect();
            CenterOverlay();
            var newInv = GetHudInvalidateRect();
            if (!oldInv.IsEmpty) Invalidate(oldInv);
            if (!newInv.IsEmpty) Invalidate(newInv);

            if (_hudAlpha > 0 && _hudRect.IsEmpty) HideOverlay();
            if (_hoverAlpha > 0) Invalidate(GetHoverInvalidateRect());

            // 表示サイズが変わったら、次の OnFrameArrived では必ず描画させる
            if (_forceDrawOnResize)
                _lastPresentedClientSize = Size.Empty;  // フォース再描画のトリガ

            UpdatePreviewActivity();
        }


        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            EnsureLivePaintFonts();
            var g = e.Graphics;
            if (TryPaintDirectOverlay(g)) return;

            // _latest をロック下で直接描画（クローン不要）
            // 高FPS時またはGIF録画中はNearestNeighborで描画コストを下げる
            lock (_frameSync)
            {
                var displayed = GetDisplayedFrameLocked();
                if (displayed != null)
                {
                    if (displayed.Size == this.ClientSize)
                    {
                        g.DrawImageUnscaled(displayed, 0, 0);
                    }
                    else
                    {
                        bool gifRecording;
                        lock (_gifSync) gifRecording = _gifQueue != null && !_gifQueue.IsAddingCompleted;
                        bool highLoad = gifRecording || _srcFps >= 30;
                        g.InterpolationMode = highLoad ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
                        g.DrawImage(displayed, this.ClientRectangle);
                    }
                    if (_paintedSequence != _frameSequence)
                    {
                        _paintedSequence = _frameSequence;
                        Interlocked.Increment(ref _dispCount);
                    }
                }
            }

            DrawLiveDecorations(g, false);
        }

        private void DrawLiveDecorations(Graphics g, bool directOverlay)
        {
            DrawHud(g);
            DrawHoverFrame(g);

            if (_showStats || _sourceChanged)
            {
                int padX = DpiScale(6);
                int padY = DpiScale(4);

                if (_paused || _sourceChanged)
                {
                    string msg = _sourceChanged
                        ? CaptureStoppedText()
                        : IsRecordingActive()
                            ? SR.T("Overlay.PreviewPausedRecording", "PREVIEW PAUSED · RECORDING")
                            : SR.T("Overlay.Paused", "PAUSED");
                    var loc = new Point(DpiScale(10), DpiScale(10));
                    var sz = g.MeasureString(msg, _pausedFont);
                    var bgRect = new Rectangle(
                        loc.X - padX, loc.Y - padY,
                        (int)Math.Ceiling(sz.Width) + padX * 2,
                        (int)Math.Ceiling(sz.Height) + padY * 2
                    );
                    g.FillRectangle(_statBgBrush, bgRect);
                    g.DrawString(msg, _pausedFont, _statPausedShadowBrush, loc.X + 2, loc.Y + 2);
                    g.DrawString(msg, _pausedFont, _statPausedFgBrush, loc);
                }
                else
                {
                    string info = string.Format("FPS: {0} / {1}  CPU: {2:F1}%  MEM: {3} MB  {4}/{5}",
                        _dispFps, _srcFps, _cpuUsage, _memUsage / 1024 / 1024,
                        DirectGpuPreviewActive ? _effectiveCaptureBackend + " direct" : _effectiveCaptureBackend, GetRenderPolicyLabel());
                    var loc = new Point(DpiScale(10), DpiScale(10));
                    var sz = g.MeasureString(info, _statFont);
                    var bgRect = new Rectangle(
                        loc.X - padX, loc.Y - padY,
                        (int)Math.Ceiling(sz.Width) + padX * 2,
                        (int)Math.Ceiling(sz.Height) + padY * 2
                    );
                    g.FillRectangle(_statBgBrush, bgRect);
                    g.DrawString(info, _statFont, _statShadowBrush, loc.X + 1, loc.Y + 1);
                    g.DrawString(info, _statFont, _statFgBrush, loc);
                }
            }
            if (!string.IsNullOrEmpty(_overlayText))
            {
                double elapsed = (DateTime.Now - _overlayStart).TotalMilliseconds;
                double remain = _overlayDurationMs - elapsed;

                int alpha = 200;
                if (remain < _overlayFadeMs)
                {
                    double t = Math.Max(0.0, remain / _overlayFadeMs);
                    alpha = (int)Math.Round(200 * t);
                }
                if (alpha <= 0)
                {
                    // 見えないなら何も描かない（残像防止）
                }
                else
                {
                    var rect = ComputeOverlayRect(g, _overlayText);

                    int aFill = alpha;                 // 本体
                    int aStroke = (int)(alpha * 0.60); // 枠は本体より薄く
                    int aText = Math.Min(255, (int)(alpha * 0.90));

                    // αがごく小さい時は枠線を描かない（白い縁の残り対策）
                    bool drawStroke = aStroke >= 8;

                    float scale = this.DeviceDpi / 96f;
                    int corner = (int)Math.Ceiling(8 * scale);
                    int padding = (int)Math.Ceiling(10 * scale);

                    using (var path = RoundedRect(rect, corner))
                    using (var bg = new SolidBrush(Color.FromArgb(aFill, 0, 0, 0)))
                    using (var pen = drawStroke ? new Pen(Color.FromArgb(aStroke, 255, 255, 255), 1f) : null)
                    using (var txt = new SolidBrush(Color.FromArgb(aText, 255, 255, 255)))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.FillPath(bg, path);
                        if (drawStroke) g.DrawPath(pen, path);
                        // g.DrawString(_overlayText, _overlayFont, txt, rect.X + padding, rect.Y + padding);
                        var inner = Rectangle.Inflate(rect, -padding, -padding);
                        var tflags = TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
                        if (directOverlay)
                        {
                            // GDI TextRenderer writes RGB without preserving
                            // premultiplied alpha on a transparent bitmap.
                            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                                g.DrawString(_overlayText, _overlayFont, txt, inner, format);
                        }
                        else TextRenderer.DrawText(g, _overlayText, _overlayFont, inner, Color.FromArgb(aText, 255, 255, 255), tflags);
                    }
                }
            }

            DrawInlineClose(g);

        }
        private void SetHoverInstant(bool on)
        {
            if (!_hoverEnabled) return;
            _hoverTargetAlpha = on ? HOVER_ALPHA_ON : HOVER_ALPHA_OFF;
            // ← アニメ禁止：ターゲットに即座に合わせる
            int before = _hoverAlpha;
            _hoverAlpha = _hoverTargetAlpha;
            if (before != _hoverAlpha)
                Invalidate(GetHoverInvalidateRect());
        }

        private void DrawHud(Graphics g)
        {
            var st = g.Save();
            try
            {
                if (_inSizingLoop) return;
                if (_hudAlpha <= 0 || _hudRect.IsEmpty) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.CompositingMode = CompositingMode.SourceOver;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                int d = _hudRect.Width;
                float a = Math.Min(_hudAlpha, 200);

                using (var bg = new SolidBrush(Color.FromArgb((int)a, 0, 0, 0)))
                    g.FillEllipse(bg, _hudRect);

                if (_hudHot)
                {
                    int shrink = (int)Math.Round(d * 0.06);
                    using (var glow = new SolidBrush(Color.FromArgb((int)(a * 0.10f), 255, 255, 255)))
                        g.FillEllipse(glow, Rectangle.Inflate(_hudRect, -shrink, -shrink));
                }

                float penW = Math.Max(1f, d * 0.012f);
                float ringBoost = _hudDown ? 0.70f : (_hudHot ? 0.50f : 0.35f);
                using (var pen = new Pen(Color.FromArgb((int)(a * ringBoost), 255, 255, 255), penW))
                {
                    var rStroke = new RectangleF(_hudRect.X, _hudRect.Y, _hudRect.Width, _hudRect.Height);
                    rStroke.Inflate(-penW / 2f, -penW / 2f);
                    g.DrawEllipse(pen, rStroke);
                }

                double scale = _hudDown ? 0.98 : (_hudHot ? 1.06 : 1.00);
                int marginBase = (int)Math.Round(d * 0.22);
                int margin = (int)Math.Round(marginBase / scale);

                var iconRect = new Rectangle(
                    _hudRect.X + margin, _hudRect.Y + margin,
                    _hudRect.Width - margin * 2, _hudRect.Height - margin * 2);

                float fgBoost = _hudDown ? 1.00f : (_hudHot ? 0.96f : 0.85f);
                int fgA = (int)(255 * fgBoost);

                if (_paused)
                {
                    float W = iconRect.Width;
                    float H = iconRect.Height;

                    float leftPadRatio = 0.30f;
                    float rightPadRatio = Math.Max(0f, 2f * leftPadRatio - 0.5f);

                    float L = iconRect.Left + leftPadRatio * W;
                    float R = iconRect.Right - rightPadRatio * W;

                    float vPad = H * 0.08f;
                    float top = iconRect.Top + vPad;
                    float bottom = iconRect.Bottom - vPad;
                    float cy = iconRect.Top + H / 2f;

                    using (var path = new GraphicsPath())
                    using (var br = new SolidBrush(Color.FromArgb(fgA, 255, 255, 255)))
                    {
                        path.AddPolygon(new[]
                        {
                            new PointF(L, top),
                            new PointF(L, bottom),
                            new PointF(R, cy)
                        });
                        g.FillPath(br, path);
                    }
                }
                else
                {
                    int barW = (int)Math.Round(d * 0.14);
                    int gap = (int)Math.Round(d * 0.12);
                    int barH = (int)Math.Round(d * 0.52);
                    int y = _hudRect.Y + (_hudRect.Height - barH) / 2;
                    int xL = _hudRect.X + (_hudRect.Width - (barW * 2 + gap)) / 2;
                    int xR = xL + barW + gap;
                    int r = Math.Max(2, barW / 2);

                    using (var br = new SolidBrush(Color.FromArgb(fgA, 255, 255, 255)))
                    using (var left = RoundedRect(new Rectangle(xL, y, barW, barH), r))
                    using (var right = RoundedRect(new Rectangle(xR, y, barW, barH), r))
                    {
                        g.FillPath(br, left);
                        g.FillPath(br, right);
                    }
                }
            }
            finally { g.Restore(st); }
        }

        // === SnapWindow風 強調枠（色/太さ/αはフィールドから、Insetで内側） ===
        private void DrawHoverFrame(Graphics g)
        {
            var st = g.Save();
            try
            {
                // if (_inSizingLoop) return;
                if (_hoverAlpha <= 0) return;

                var rc = this.ClientRectangle;
                if (rc.Width <= 0 || rc.Height <= 0) return;

                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                int corner = DpiScale(8);
                int rTL = _captionHidden ? corner : 0;
                int rTR = _captionHidden ? corner : 0;
                int rBR = corner;
                int rBL = corner;
                // 端の切れ防止にわずかに内側へ
                Rectangle inner = Rectangle.Inflate(rc, -1, -1);

                using (var path = RoundedRectEach(inner, rTL, rTR, rBR, rBL))
                using (var pen = MakeHoverPen())
                {
                    // フェード中はアルファを上書き（見た目の滑らかさ用）
                    int fadeA = Math.Min(255, _hoverAlpha);
                    var baseCol = pen.Color;
                    var col = Color.FromArgb(Math.Min(255, Math.Max(baseCol.A, fadeA)), baseCol.R, baseCol.G, baseCol.B);
                    pen.Color = col;

                    g.DrawPath(pen, path);
                }
            }
            finally { g.Restore(st); }
        }

        // SnapWindow互換の太さ（DPI反映）
        private float HoverThicknessDpi()
        {
            float t = _hoverThicknessPx * (this.DeviceDpi / 96f);
            return (t < 1f) ? 1f : t;
        }

        // SnapWindow互換のペン（%→アルファ、Insetで内側描画）
        private Pen MakeHoverPen()
        {
            int a = Math.Max(0, Math.Min(255, (int)Math.Round(_hoverAlphaPercent * 2.55)));
            float w = HoverThicknessDpi();
            Color c = Color.FromArgb(a, _hoverColor);
            var pen = new Pen(c, w) { Alignment = PenAlignment.Center };
            return pen;
        }
        // 共通の角丸矩形
        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = Math.Max(0, radius * 2);
            var p = new GraphicsPath();
            if (d <= 0) { p.AddRectangle(r); return p; }

            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // 角丸矩形（四隅を個別半径で指定できる版）
        private static GraphicsPath RoundedRectEach(Rectangle r, int rTL, int rTR, int rBR, int rBL)
        {
            var p = new GraphicsPath();
            int dTL = Math.Max(0, rTL * 2);
            int dTR = Math.Max(0, rTR * 2);
            int dBR = Math.Max(0, rBR * 2);
            int dBL = Math.Max(0, rBL * 2);

            if (dTL > 0) p.AddArc(r.Left, r.Top, dTL, dTL, 180, 90); else p.AddLine(r.Left, r.Top, r.Left, r.Top);
            if (dTR > 0) p.AddArc(r.Right - dTR, r.Top, dTR, dTR, 270, 90); else p.AddLine(r.Right, r.Top, r.Right, r.Top);
            if (dBR > 0) p.AddArc(r.Right - dBR, r.Bottom - dBR, dBR, dBR, 0, 90); else p.AddLine(r.Right, r.Bottom, r.Right, r.Bottom);
            if (dBL > 0) p.AddArc(r.Left, r.Bottom - dBL, dBL, dBL, 90, 90); else p.AddLine(r.Left, r.Bottom, r.Left, r.Bottom);

            p.CloseFigure();
            return p;
        }

        public int MaxFps
        {
            get => _maxFps;
            set
            {
                _maxFps = LiveFrameDemand.NormalizePreviewFps(value);
                UpdateFpsMenuChecks();
                _previewDeadline.Reset();
                RestoreBackendFps();
            }
        }

        private static int ComputeFastHash(Bitmap bmp, int step = 8)
        {
            // できるだけ軽く
            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                int hash = 17;
                int stride = data.Stride;
                int width = rect.Width;
                int height = rect.Height;
                IntPtr scan0 = data.Scan0;

                // 8px ごとに 1 ピクセル読む（ARGB 4byte）
                for (int y = 0; y < height; y += step)
                {
                    int rowOffset = y * stride;
                    for (int x = 0; x < width; x += step)
                    {
                        // x*4 バイト先の 32bit を読む
                        int pixel = Marshal.ReadInt32(scan0, rowOffset + (x << 2));
                        // 適当に混ぜる（十分軽くて衝突しづらい程度でOK）
                        unchecked
                        {
                            hash = (hash * 31) ^ pixel;
                            // hash ^= (x + 0x9e3779b9) + (hash << 6) + (hash >> 2);
                            hash ^= (x + GOLDEN_RATIO) + (hash << 6) + (hash >> 2);
                        }
                    }
                }
                return hash;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }


        private void UpdateFpsMenuChecks()
        {
            if (_miFpsItems == null) return;
            for (int i = 0; i < _miFpsItems.Length; i++)
            {
                var mi = _miFpsItems[i];
                int fps = (int)mi.Tag;
                mi.Checked = (fps == _maxFps);
            }
        }

        private void OnFpsMenuClick(object sender, EventArgs e)
        {
            if (sender is ToolStripMenuItem mi)
            {
                MaxFps = (int)mi.Tag;
                // Persist as the default for newly opened previews only.
                try
                {
                    Properties.Settings.Default.LivePreviewMaxFps = MaxFps;
                    Properties.Settings.Default.Save();
                }
                catch (Exception ex) { Log.Warn("Could not save preview FPS: " + ex.Message, "LivePreview"); }
                if (MaxFps == 0) ShowOverlay(SR.T("Overlay.MaxFpsUnlimited", "MAX FPS UNLIMITED"));
                else ShowOverlay(SR.F("Overlay.MaxFps", "MAX FPS {0}", MaxFps));
            }
        }

        private bool IsNearResizeEdge(System.Drawing.Point ptClient)
        {
            int grip = Math.Max(8, this.DeviceDpi * 8 / 96);
            int w = this.ClientSize.Width, h = this.ClientSize.Height;
            return (ptClient.X <= grip) || (ptClient.X >= w - grip) ||
                    (ptClient.Y <= grip) || (ptClient.Y >= h - grip);
        }
        // protected override void OnFormClosing(FormClosingEventArgs e)
        // {
        //     _closing = true;
        //     base.OnFormClosing(e);
        // }

        private void LivePreviewWindow_ApplicationExit(object sender, EventArgs e)
        {
            try { StopRecording(); } catch { }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            DisposeLiveResources();
            base.OnFormClosed(e);
        }

        // Direct disposal (including a preview that failed before Show) bypasses
        // FormClosed. Both routes must retire global subscriptions and native resources.
        private void DisposeLiveResources()
        {
            lock (_frameSync)
            {
                if (Interlocked.Exchange(ref _closing, 1) != 0) return;
            }
            // Freeze recording timelines at the close intent, before native
            // capture or encoder teardown can block. Finalization remains async.
            try { StopRecording(); } catch { }
            CloseGifRecording();
            try { _mp4StartCts?.Cancel(); } catch (ObjectDisposedException) { }
            try { Application.ApplicationExit -= LivePreviewWindow_ApplicationExit; } catch { }

            if (_appearanceSettingsChangedHandler != null)
            {
                try { Properties.Settings.Default.PropertyChanged -= _appearanceSettingsChangedHandler; } catch { }
                _appearanceSettingsChangedHandler = null;
            }

            if (_renderPolicySettingsChangedHandler != null)
            {
                try { Properties.Settings.Default.PropertyChanged -= _renderPolicySettingsChangedHandler; } catch { }
                _renderPolicySettingsChangedHandler = null;
            }

            if (_captureBackendSettingsChangedHandler != null)
            {
                try { Properties.Settings.Default.PropertyChanged -= _captureBackendSettingsChangedHandler; } catch { }
                _captureBackendSettingsChangedHandler = null;
            }

            // ---- Timers ----
            var ot = _overlayTimer; _overlayTimer = null;
            if (ot != null)
            {
                try { ot.Stop(); } catch { }
                try { ot.Dispose(); } catch { }
            }

            var ft = _fadeTimer; _fadeTimer = null;
            if (ft != null)
            {
                try { ft.Stop(); } catch { }
                try { ft.Dispose(); } catch { }
            }

            var stats = _frameStatsTimer; _frameStatsTimer = null;
            if (stats != null) { stats.Stop(); stats.Dispose(); }
            var pt = _perfTimer; _perfTimer = null;
            if (pt != null)
            {
                try { pt.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                try { pt.Dispose(); } catch { }
            }

            var rt = _revealGuard; _revealGuard = null;
            if (rt != null)
            {
                try { rt.Stop(); } catch { }
                try { rt.Dispose(); } catch { }
            }

            var glt = _gifLimitTimer; _gifLimitTimer = null;
            if (glt != null)
            {
                try { glt.Stop(); } catch { }
                try { glt.Dispose(); } catch { }
            }

            // ---- Backend / Recording ----
            StopCaptureBackend();

            // ---- Bitmaps ----
            lock (_frameSync)
            {
                _effectFrame?.Dispose(); _effectFrame = null; _effectSource = null;
                if (_latest != null) { try { _latest.Dispose(); } catch { } _latest = null; }
                if (_lastPresentedFrame != null) { try { _lastPresentedFrame.Dispose(); } catch { } _lastPresentedFrame = null; }
            }

            // ---- Misc UI resources ----
            if (_iconBadge != null) { try { _iconBadge.Dispose(); } catch { } _iconBadge = null; }

            if (_overlayFont != null) { try { _overlayFont.Dispose(); } catch { } _overlayFont = null; }

            _liveMenuText.Clear();
            var cm = _ctx; _ctx = null;
            if (cm != null)
            {
                try { cm.Dispose(); } catch { }
            }
            var gt = _gifTick; _gifTick = null;
            if (gt != null)
            {
                try { gt.Stop(); } catch { }
            }

            DisposePaintCache();

            try { _currentProcess.Dispose(); } catch { }
        }

        // 初回同期キャプチャ
        private void TrySyncFirstCaptureIntoLatest()
        {
            var physical = PhysicalCaptureRect;
            if (_selectedSourceIdentity == null || !_selectedSourceIdentity.Matches(physical))
                throw new CaptureSourceChangedException();
            Bitmap bmp = new Bitmap(physical.Width, physical.Height, PixelFormat.Format32bppPArgb);
            try
            {
                bool success = false;
                using (var g = Graphics.FromImage(bmp))
                {
                    IntPtr desktop = NativeMethods.GetDesktopWindow();
                    IntPtr source = NativeMethods.GetWindowDC(desktop);
                    if (source == IntPtr.Zero) return;
                    try
                    {
                        IntPtr target = g.GetHdc();
                        try
                        {
                            success = NativeMethods.BitBlt(target, 0, 0, physical.Width, physical.Height,
                                source, physical.X, physical.Y, NativeMethods.SRCCOPY);
                        }
                        finally { g.ReleaseHdc(target); }
                    }
                    finally { NativeMethods.ReleaseDC(desktop, source); }
                }
                if (!_selectedSourceIdentity.Matches(physical)) throw new CaptureSourceChangedException();
                if (!success) return;
                Bitmap old;
                lock (_frameSync)
                {
                    old = _latest;
                    _latest = bmp;
                    _lastFrameSize = bmp.Size;
                    _frameSequence++;
                    _validatedFrameSequence++;
                    bmp = null;
                }
                old?.Dispose();
                _firstFrameReady = true;
                RevealIfReady();
            }
            finally { bmp?.Dispose(); }
        }

        private void RealignToKiritori()
        {
            bool topMost = _miTopMost?.Checked ?? true;
            AlignClientTopLeftPhysical("Realign", topMost);
            ResizeToKeepClient(GetDesiredClientPhysical());
            SnapClientSizePhysical(GetDesiredClientPhysical(), "Realign");
            AlignClientTopLeftPhysical("Realign", topMost);
            Invalidate();
            ShowOverlay(SR.T("Overlay.PositionReset", "POSITION RESET"));
        }
        private readonly Dictionary<ToolStripMenuItem, Func<string>> _liveMenuText = new Dictionary<ToolStripMenuItem, Func<string>>();

        private ToolStripMenuItem LocalizeMenuItem(ToolStripMenuItem item, string resource, string fallback)
            => LocalizeMenuItem(item, () => SR.T(resource, fallback));

        private ToolStripMenuItem LocalizeMenuItem(ToolStripMenuItem item, Func<string> text)
        {
            item.Text = text();
            _liveMenuText.Add(item, text);
            return item;
        }

        private void RefreshLiveMenuTexts()
        {
            UiFont.RefreshTree(this);
            foreach (var pair in _liveMenuText)
                pair.Key.Text = pair.Value();
            _miPauseResume.Text = _paused ? SR.T("Menu.Resume", "Resume") : SR.T("Menu.Pause", "Pause");
            SyncBackendMenuChecks();
        }

        private void BuildContextMenu()
        {
            // _ctx = new ContextMenuStrip();
            _ctx = new ContextMenuStrip { DropShadowEnabled = false };
            UiFont.Bind(_ctx, 9f);

            _miCapture = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Capture", "Capture");
            _miCapture.Click += (s, e) => startCapture();
            _miCapture.ShortcutKeys = ((System.Windows.Forms.Keys)(((System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Shift)
            | System.Windows.Forms.Keys.D5)));
            _miOCR = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.OCR", "OCR");
            _miOCR.Click += (s, e) => startOCR();
            _miOCR.ShortcutKeys = ((System.Windows.Forms.Keys)(((System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Shift)
            | System.Windows.Forms.Keys.D4)));
            _miLivePreview = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.LivePreview", "Live Preview");
            _miLivePreview.Click += (s, e) => startLivePreview();
            _miLivePreview.ShortcutKeys = ((System.Windows.Forms.Keys)(((System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Shift)
            | System.Windows.Forms.Keys.D6)));


            // ---------- 既存アイテム初期化 ----------
            _miOriginal = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.OriginalSize", "Original Size");
            _miOriginal.Click += (s, e) => SetZoom(1.0f, false, true);
            _miOriginal.ShortcutKeys = (Keys)HOTS.ZOOM_ORIGIN_MAIN;

            _miZoomOut = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.ZoomOut", "Zoom Out(-10%)");
            _miZoomOut.Click += (s, e) => SetZoom(_zoom - 0.10f, false, true);
            _miZoomOut.ShortcutKeys = (Keys)HOTS.ZOOM_OUT;
            _miZoomOut.ShortcutKeyDisplayString = "Ctrl+'-'";

            _miZoomIn = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.ZoomIn", "Zoom In(+10%)");
            _miZoomIn.Click += (s, e) => SetZoom(_zoom + 0.10f, false, true);
            _miZoomIn.ShortcutKeys = (Keys)HOTS.ZOOM_IN;
            _miZoomIn.ShortcutKeyDisplayString = "Ctrl+'+'";

            _miZoomPct = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Zoom", "Zoom(%)");
            foreach (var pct in new[] { 10, 50, 100, 150, 200, 500 })
            {
                var mi = LocalizeMenuItem(new ToolStripMenuItem { Tag = pct }, () => SR.F("Menu.ZoomPercent", "Size {0}%", pct));
                mi.Click += (s, e) => SetZoom(((int)((ToolStripMenuItem)s).Tag) / 100f, true, false);
                _miZoomPct.DropDownItems.Add(mi);
            }

            _miOpacity = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Opacity", "Opacity");
            foreach (var pct in new[] { 100, 90, 80, 70, 60, 50, 30 })
            {
                var mi = LocalizeMenuItem(new ToolStripMenuItem { Tag = pct }, () => SR.F("Menu.OpacityPercent", "Opacity {0}%", pct));
                mi.Click += async (s, e) =>
                {
                    var p = (int)((ToolStripMenuItem)s).Tag;
                    if (p != 100 && _directGpuBackend != null && !await EnsureCpuPreviewAsync("window opacity")) return;
                    if (IsDisposed || Disposing) return;
                    if (!SetPrivacyCheckedOpacity(Math.Max(0.05, Math.Min(1.0, p / 100.0)))) return;
                    ShowOverlay(SR.F("Overlay.Opacity", "OPACITY {0}%", p));
                };
                _miOpacity.DropDownItems.Add(mi);
            }

            _miRecording = LocalizeMenuItem(new ToolStripMenuItem()
            {
                CheckOnClick = true
            }, "Menu.RecordingMp4", "Recording MP4");
            _miRecording.CheckedChanged += async (s, e) =>
            {
                // Hashing and capability probes can take seconds; never freeze the preview UI.
                Interlocked.Increment(ref _mp4UiGeneration);
                _mp4StartCts?.Cancel();
                if (_miRecording.Checked)
                {
                    if (_privacyFailure) { _miRecording.Checked = false; return; }
                    if (Services.Updates.ManagedUpdateGate.Shared.IsActive)
                    {
                        _miRecording.Checked = false;
                        ShowOverlay(SR.T("Update.WorkBlocked", "An application update is in progress. Try again afterwards."));
                        return;
                    }
                    var pending = new CancellationTokenSource();
                    _mp4StartCts = pending;
                    try
                    {
                        ShowOverlay(SR.T("Overlay.PreparingRecording", "PREPARING REC"));
                        if (!await TryStartRecordingMp4Async(pending)) return;
                        if (!CanContinueMp4Start(pending)) return;
                        ShowOverlay(SR.T("Overlay.Recording", "RECORDING"));
                        RefreshLiveBadgeState();
                    }
                    catch (OperationCanceledException)
                    {
                        if (CanContinueMp4Start(pending)) _miRecording.Checked = false;
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("Failed to start recording: " + ex.Message, "LivePreview");
                        if (CanContinueMp4Start(pending))
                        {
                            _miRecording.Checked = false;
                            ShowOverlay(SR.T("Overlay.RecordingFailed", "REC FAILED"));
                        }
                    }
                    finally
                    {
                        if (ReferenceEquals(_mp4StartCts, pending)) _mp4StartCts = null;
                        pending.Dispose();
                    }
                }
                else
                {
                    try
                    {
                        StopRecording();
                        ShowOverlay(SR.T("Overlay.RecordingStopped", "STOP RECORDING"));
                        RefreshLiveBadgeState();
                    }
                    catch (Exception ex) { Log.Warn("Could not stop recording: " + ex.Message, "LivePreview"); }
                }
            };
            _miRecording.ShortcutKeys = (Keys)HOTS.RECORD;


            _miRecordingGif = LocalizeMenuItem(new ToolStripMenuItem()
            {
                CheckOnClick = true
            }, "Menu.RecordingGif", "Recording GIF");
            _miRecordingGif.CheckedChanged -= MiRecordingGif_CheckedChanged;
            _miRecordingGif.CheckedChanged += MiRecordingGif_CheckedChanged;
            // _miRecording.ShortcutKeys = (Keys)HOTS.RECORD;

            _miPauseResume = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Pause", "Pause");
            _miPauseResume.Click += (s, e) => TogglePause();
            _miPauseResume.ShortcutKeyDisplayString = "Space";

            var effectsMenu = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.LiveEffect", "Image effect");
            var mosaicStrengthMenu = LocalizeMenuItem(new ToolStripMenuItem()
            { Enabled = false }, "Menu.LiveEffect.MosaicStrength", "Mosaic strength");
            foreach (var preset in new[] {
                new { Size = 6, Key = "Weak", Fallback = "Weak" },
                new { Size = 12, Key = "Medium", Fallback = "Medium" },
                new { Size = 24, Key = "Strong", Fallback = "Strong" }
            })
            {
                var item = LocalizeMenuItem(new ToolStripMenuItem()
                { Tag = preset.Size, Checked = preset.Size == _mosaicBlockSize }, "Menu.LiveEffect.MosaicStrength." + preset.Key, preset.Fallback);
                item.Click += (s, e) =>
                {
                    lock (_frameSync) _mosaicBlockSize = (int)item.Tag;
                    foreach (ToolStripMenuItem choice in mosaicStrengthMenu.DropDownItems)
                        choice.Checked = Equals(choice.Tag, item.Tag);
                    RefreshEffectFrame();
                };
                mosaicStrengthMenu.DropDownItems.Add(item);
            }
            foreach (LiveFrameEffect effect in Enum.GetValues(typeof(LiveFrameEffect)))
            {
                var item = LocalizeMenuItem(new ToolStripMenuItem { Tag = effect, Checked = effect == LiveFrameEffect.None }, "Menu.LiveEffect." + effect, effect.ToString());
                item.Click += async (s, e) =>
                {
                    if ((LiveFrameEffect)item.Tag != LiveFrameEffect.None && _directGpuBackend != null &&
                        !await EnsureCpuPreviewAsync("image effect")) return;
                    if (IsDisposed || Disposing) return;
                    lock (_frameSync) _frameEffect = (LiveFrameEffect)item.Tag;
                    foreach (ToolStripItem choice in effectsMenu.DropDownItems)
                        if (choice is ToolStripMenuItem effectItem && effectItem.Tag is LiveFrameEffect)
                            effectItem.Checked = Equals(effectItem.Tag, item.Tag);
                    mosaicStrengthMenu.Enabled = _frameEffect == LiveFrameEffect.Mosaic;
                    RefreshEffectFrame();
                };
                effectsMenu.DropDownItems.Add(item);
            }
            effectsMenu.DropDownItems.Add(new ToolStripSeparator());
            effectsMenu.DropDownItems.Add(mosaicStrengthMenu);

            _miSaveCurrentFrame = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.SaveCurrentFrame", "Save current frame");
            _miSaveCurrentFrame.Click += (s, e) => SaveCurrentFrame();

            _miOpenPausedFrame = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.OpenFrameAsSnap", "Open current frame as SnapWindow");
            _miOpenPausedFrame.Click += (s, e) => OpenCurrentFrameAsSnapWindow();

            _miTitlebar = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Titlebar", "Show Title bar");
            _miTitlebar.Click += (s, e) => ToggleTitlebar();
            _miTitlebar.Checked = Properties.Settings.Default.LivePreviewShowTitlebar;
            _miTitlebar.ShortcutKeys = (Keys)HOTS.TITLEBAR;

            _miRealign = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.OriginalLocation", "Move to the initial position");
            _miRealign.Click += (s, e) => RealignToKiritori();
            _miRealign.ShortcutKeys = (Keys)HOTS.LOCATE_ORIGIN_MAIN;

            _miTopMost = LocalizeMenuItem(new ToolStripMenuItem() { Checked = true, CheckOnClick = true }, "Menu.TopMost", "Keep on top");
            _miTopMost.CheckedChanged += (s, e) =>
            {
                this.TopMost = _miTopMost.Checked;
                ShowOverlay(_miTopMost.Checked ? SR.T("Overlay.TopMostOn", "ALWAYS ON TOP") : SR.T("Overlay.TopMostOff", "TOP MOST: OFF"));
            };
            _miTopMost.ShortcutKeys = (Keys)HOTS.FLOAT;

            _miClose = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.CloseWindow", "Close Window");
            _miClose.Click += (s, e) =>
            {
                Log.Info("LivePreviewWindow closed by user (menu)", "LivePreview");
                this.Close();
            };
            _miClose.ShortcutKeys = (Keys)HOTS.CLOSE;

            _miPref = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Preferences", "Preferences");
            _miPref.Click += (s, e) => ShowPreferences();
            _miPref.ShortcutKeys = (Keys)HOTS.SETTING;
            _miPref.ShortcutKeyDisplayString = "Ctrl+,";

            _miExit = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Exit", "Exit Kiritori");
            _miExit.Click += (s, e) => Application.Exit();

            _miHighlight = LocalizeMenuItem(new ToolStripMenuItem()
            {
                Checked = _hoverEnabled,
                CheckOnClick = true
            }, "Text.HighlightOnHover", "Highlight on Hover");
            _miHighlight.CheckedChanged += (s, e) =>
            {
                _hoverEnabled = _miHighlight.Checked;
                ShowOverlay(this._hoverEnabled ? SR.T("Overlay.HoverOn", "HOVER HIGHLIGHT: ON") : SR.T("Overlay.HoverOff", "HOVER HIGHLIGHT: OFF"));
            };
            _miHighlight.ShortcutKeys = (Keys)HOTS.HOVER;

            // DropShadow（タブなしのみ）
            _miShadow = LocalizeMenuItem(new ToolStripMenuItem()
            {
                Checked = _shadowTabless,
                CheckOnClick = true
            }, "Menu.DropShadow", "Drop shadow (tabless)");
            _miShadow.CheckedChanged += (s, e) =>
            {
                _shadowTabless = _miShadow.Checked;
                if (_captionHidden && IsHandleCreated)
                {
                    ApplyTablessShadow(_shadowTabless);
                    ForceRefreshNonClient();
                    ShowOverlay(_shadowTabless ? SR.T("Overlay.ShadowOn", "DROP SHADOW ENABLED") : SR.T("Overlay.ShadowOff", "DROP SHADOW DISABLED"));
                }
            };
            _miShadow.ShortcutKeys = (Keys)HOTS.SHADOW;

            // プライバシー描画設定
            _miPrivacy = LocalizeMenuItem(new ToolStripMenuItem()
            {
                CheckOnClick = false,
                CheckState = CheckState.Indeterminate,
                ToolTipText = SR.T("Desc.HideFromCapture", "Requests Windows screen-capture exclusion. Not guaranteed for every capture method.")
            }, "Menu.Privacy", "Hide from screen capture");
            _miPrivacy.Click += (s, e) =>
            {
                bool wantExclude = ReadPrivacyState() != CaptureExclusionState.Excluded;
                _tempExcludeUntilFirstFrame = false;
                if (!ApplyCaptureExclusion(wantExclude))
                {
                    if (wantExclude || _privacyRequired &&
                        _privacyState != CaptureExclusionState.Excluded)
                    {
                        if (wantExclude)
                        {
                            _privacyRequired = true;
                            Properties.Settings.Default.LivePreviewPrivacyMode = true;
                            try { Properties.Settings.Default.Save(); } catch { NotifyPrivacyChangeFailed(); }
                        }
                        FailPrivacyClosed();
                    }
                    else
                        NotifyPrivacyChangeFailed();
                    return;
                }
                var settings = Properties.Settings.Default;
                _privacyRequired = wantExclude;
                settings.LivePreviewPrivacyMode = wantExclude;
                try { settings.Save(); }
                catch { NotifyPrivacyChangeFailed(); }
            };

            // FPS/Stats
            _miFpsRoot = LocalizeMenuItem(new ToolStripMenuItem() { Tag = "fps-root" }, "Menu.MaxFPS", "MAX FPS");
            _miFpsItems = new ToolStripMenuItem[_fpsChoices.Length];
            for (int i = 0; i < _fpsChoices.Length; i++)
            {
                int fps = _fpsChoices[i];
                var mi = LocalizeMenuItem(new ToolStripMenuItem { Tag = fps }, () => fps == 0 ? SR.T("Menu.FPS.Unlimited", "Unlimited") : (fps.ToString() + " fps"));
                mi.Click += OnFpsMenuClick;
                _miFpsItems[i] = mi;
                _miFpsRoot.DropDownItems.Add(mi);
            }
            try { _showStats = Properties.Settings.Default.LivePreviewShowStats; } catch { }
            _miShowStats = LocalizeMenuItem(new ToolStripMenuItem()
            {
                Checked = _showStats,
                CheckOnClick = true
            }, "Menu.ShowStats", "Show Stats (FPS/CPU/MEM)");
            _miShowStats.CheckedChanged += (s, e) =>
            {
                _showStats = _miShowStats.Checked;
                Properties.Settings.Default.LivePreviewShowStats = _showStats;
                try { Properties.Settings.Default.Save(); } catch { }

                if (_showStats)
                {
                    if (_perfTimer == null)
                    {
                        _lastCpuTime = _currentProcess.TotalProcessorTime;
                        _perfTimer = new System.Threading.Timer(UpdatePerf, null, 1000, 1000);
                    }
                    else
                    {
                        try { _perfTimer.Change(1000, 1000); } catch { }
                    }
                    ShowOverlay(SR.T("Overlay.StatsOn", "STATS ON"));
                }
                else
                {
                    try { _perfTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                    ShowOverlay(SR.T("Overlay.StatsOff", "STATS OFF"));
                }
                Invalidate();
            };
            _miShowStats.ShortcutKeys = (Keys)HOTS.INFO;

            _miBackendRoot = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.CaptureBackend", "Capture backend");
            _miBackendAuto = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.CaptureBackend.Auto", "Auto (recommended)");
            _miBackendGpu = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.CaptureBackend.Gpu", "GPU (Windows Graphics Capture)");
            _miBackendGdi = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.CaptureBackend.Gdi", "GDI compatibility mode");
            _miBackendAuto.Click += (s, e) => RestartCaptureBackend(LiveCaptureBackendMode.Auto);
            _miBackendGpu.Click += (s, e) => RestartCaptureBackend(LiveCaptureBackendMode.WindowsGraphicsCapture);
            _miBackendGdi.Click += (s, e) => RestartCaptureBackend(LiveCaptureBackendMode.Gdi);
            _miBackendRoot.DropDownItems.AddRange(new ToolStripItem[] {
                _miBackendAuto,
                _miBackendGpu,
                _miBackendGdi,
            });
            SyncBackendMenuChecks();

            _miPolicyRoot = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Rendering", "Rendering");
            _miPolicyAlways = LocalizeMenuItem(new ToolStripMenuItem() { CheckOnClick = true }, "Menu.AlwaysDraw", "Always draw");
            _miPolicyHash = LocalizeMenuItem(new ToolStripMenuItem() { CheckOnClick = true }, "Menu.SkipByHash", "Skip by hash");
            _miPolicyLowCopy = LocalizeMenuItem(new ToolStripMenuItem() { CheckOnClick = true }, "Menu.RenderLowCopy", "Low-copy GDI (experimental)");
            _miPolicyAdaptive = LocalizeMenuItem(new ToolStripMenuItem() { CheckOnClick = true }, "Menu.RenderAdaptive", "Adaptive hash throttle (experimental)");
            void SyncPolicyChecks()
            {
                if (_policy == RenderPolicy.AlwaysDraw)
                {
                    _miPolicyAlways.Checked = true;
                    _miPolicyHash.Checked = false;
                    _miPolicyLowCopy.Checked = false;
                    _miPolicyAdaptive.Checked = false;
                    ShowOverlay(SR.T("Overlay.RenderAlways", "RENDERING: ALWAYS DRAW"));
                }
                else if (_policy == RenderPolicy.HashSkip)
                {
                    _miPolicyAlways.Checked = false;
                    _miPolicyHash.Checked = true;
                    _miPolicyLowCopy.Checked = false;
                    _miPolicyAdaptive.Checked = false;
                    ShowOverlay(SR.T("Overlay.RenderHash", "RENDERING: HASH-SKIP"));
                }
                else if (_policy == RenderPolicy.LowCopyGdi)
                {
                    _miPolicyAlways.Checked = false;
                    _miPolicyHash.Checked = false;
                    _miPolicyLowCopy.Checked = true;
                    _miPolicyAdaptive.Checked = false;
                    ShowOverlay(SR.T("Overlay.RenderLowCopy", "RENDERING: LOW-COPY GDI"));
                }
                else if (_policy == RenderPolicy.AdaptiveHashThrottle)
                {
                    _miPolicyAlways.Checked = false;
                    _miPolicyHash.Checked = false;
                    _miPolicyLowCopy.Checked = false;
                    _miPolicyAdaptive.Checked = true;
                    ShowOverlay(SR.T("Overlay.RenderAdaptive", "RENDERING: ADAPTIVE HASH"));
                }
                else
                {
                    _miPolicyAlways.Checked = true;
                    _miPolicyHash.Checked = false;
                    _miPolicyLowCopy.Checked = false;
                    _miPolicyAdaptive.Checked = false;
                    ShowOverlay(SR.T("Overlay.RenderAlways", "RENDERING: ALWAYS DRAW"));
                }
                ApplyBackendFrameOwnershipMode();
                RestoreBackendFps();
            }
            _miPolicyAlways.Click += (s, e) =>
            {
                _policy = RenderPolicy.AlwaysDraw;
                Properties.Settings.Default.LivePreviewRenderPolicy = 0;
                Properties.Settings.Default.Save();
                SyncPolicyChecks();
                ResetFpsWindow();
                Log.Debug("RenderPolicy -> AlwaysDraw", "LivePreview");
            };
            _miPolicyHash.Click += (s, e) =>
            {
                _policy = RenderPolicy.HashSkip;
                Properties.Settings.Default.LivePreviewRenderPolicy = 1;
                Properties.Settings.Default.Save();
                SyncPolicyChecks();
                ResetFpsWindow();
                Log.Debug("RenderPolicy -> HashSkip", "LivePreview");
            };
            _miPolicyLowCopy.Click += (s, e) =>
            {
                _policy = RenderPolicy.LowCopyGdi;
                Properties.Settings.Default.LivePreviewRenderPolicy = 2;
                Properties.Settings.Default.Save();
                SyncPolicyChecks();
                ResetFpsWindow();
                Log.Debug("RenderPolicy -> LowCopyGdi", "LivePreview");
            };
            _miPolicyAdaptive.Click += (s, e) =>
            {
                _policy = RenderPolicy.AdaptiveHashThrottle;
                Properties.Settings.Default.LivePreviewRenderPolicy = 3;
                Properties.Settings.Default.Save();
                SyncPolicyChecks();
                ResetFpsWindow();
                Log.Debug("RenderPolicy -> AdaptiveHashThrottle", "LivePreview");
            };
            _miPolicyRoot.DropDownItems.AddRange(new ToolStripItem[] {
                _miFpsRoot,
                _miPolicyAlways,
                _miPolicyHash,
                _miPolicyLowCopy,
                _miPolicyAdaptive,
            });
            // 既存の _ctx.Items.AddRange(...) に混ぜる場所へ
            SyncPolicyChecks();

            // ---------- サブメニュー（SnapWindow 構成に寄せる） ----------
            var miRecording = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Recording", "Recording");
            miRecording.DropDownItems.AddRange(new ToolStripItem[] {
                _miRecording,
                _miRecordingGif,
            });
            var miNewCapture = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.NewCapture", "New Capture");
            miNewCapture.DropDownItems.AddRange(new ToolStripItem[] {
                _miCapture,
                _miOCR,
                _miLivePreview,
            });

            var miView = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.View", "View");
            miView.DropDownItems.AddRange(new ToolStripItem[] {
                _miOriginal,
                _miZoomOut,
                _miZoomIn,
                _miZoomPct,
                new ToolStripSeparator(),
                _miOpacity,
                new ToolStripSeparator(),
                _miShowStats,
            });

            var miWindow = LocalizeMenuItem(new ToolStripMenuItem(), "Menu.Window", "Window");
            miWindow.DropDownItems.AddRange(new ToolStripItem[] {
                _miTitlebar,
                _miTopMost,
                _miShadow,
                _miPrivacy,
                new ToolStripSeparator(),
                _miRealign,
            });

            // ---------- ルート構成（SnapWindow 風の順序） ----------
            _ctx.Items.AddRange(new ToolStripItem[] {
                // 上段は SnapWindow では 「Image Capture / OCR / Live Preview / Close Window」だが
                // LivePreview ではまず Close のみを同位置に配置（後で統合可能）
                _miClose,
                new ToolStripSeparator(),
                _miPauseResume,
                _miSaveCurrentFrame,
                _miOpenPausedFrame,
                miRecording,
                _miBackendRoot,
                effectsMenu,
                _miPolicyRoot,
                new ToolStripSeparator(),
                miNewCapture,
                new ToolStripSeparator(),
                miView,
                miWindow,
                new ToolStripSeparator(),
                _miPref,
                _miExit
            });

            this.ContextMenuStrip = _ctx;
            UpdateShadowMenuState();
            UpdateFpsMenuChecks();
            // ApplyCaptureExclusion(_miPrivacy.Checked);
            _ctx.Opening += (s, e) =>
            {
                RefreshLiveMenuTexts();
                RefreshPrivacyMenuState();
                if (_privacyFailure || _privacyRequired &&
                    _privacyState != CaptureExclusionState.Excluded && !ApplyCaptureExclusion(true))
                {
                    e.Cancel = true;
                    FailPrivacyClosed();
                }
            };
            _ctx.Opened += (s, e) =>
            {
                if (_privacyRequired)
                {
                    if (_ctx != null && _ctx.Handle != IntPtr.Zero)
                        TryExcludeFromCapture(_ctx.Handle);
                }
                UpdateShadowMenuState();
                HideOverlay();
            };
            _ctx.Closed += (s, e) =>
            {
                RefreshHoverStateByCursor();
            };
            // --- ドロップダウンはキャプチャ除外（LivePreview への線描画対策）
            void MarkDropDownExclusion(ToolStripDropDownItem item)
            {
                if (item == null) return;
                item.DropDownOpened += (ss, ee) =>
                {
                    var dd = item.DropDown;
                    if (dd != null && dd.Handle != IntPtr.Zero)
                        TryExcludeFromCapture(dd.Handle);
                };
            }
            MarkDropDownExclusion(_miZoomPct);
            MarkDropDownExclusion(_miOpacity);
            MarkDropDownExclusion(_miFpsRoot);
            DisableShadowsRecursive(_ctx.Items);
        }
        private bool _gifAutoStopPosted;
        private bool _gifFinalizationActive; // guarded by _gifSync
        private int _gifUiGeneration;
        private void TryAutoStopGifIfCapReached(BlockingCollection<(Bitmap bmp, int deltaCs)> queue)
        {
            if (Volatile.Read(ref _closing) != 0 || !IsHandleCreated) return;
            lock (_gifSync)
            {
                if (!ReferenceEquals(queue, _gifQueue) || _gifAutoStopPosted) return;
                _gifAutoStopPosted = true;
            }
            try
            {
                BeginInvoke((Action)(() =>
                {
                    lock (_gifSync)
                        if (!ReferenceEquals(queue, _gifQueue)) return;
                    if (_miRecordingGif?.Checked == true) _miRecordingGif.Checked = false;
                }));
            }
            catch (InvalidOperationException) { /* closing */ }
        }

        private void CancelPendingGifStart()
        {
            var request = _gifStartCts;
            if (request != null)
                try { request.Cancel(); } catch (ObjectDisposedException) { }
        }

        private bool CanStartGif(CancellationTokenSource request)
            => !Services.Updates.ManagedUpdateGate.Shared.IsActive && !_privacyFailure && !_sourceChanged && !IsDisposed && !Disposing && Volatile.Read(ref _closing) == 0 &&
                ReferenceEquals(_gifStartCts, request) && !request.IsCancellationRequested;

        private async void MiRecordingGif_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressGifCheckedChanged) return;
            if (_miRecordingGif.Checked)
            {
                _suppressGifCheckedChanged = true;
                _miRecordingGif.Checked = false;
                _suppressGifCheckedChanged = false;
                if (_privacyFailure || _sourceChanged || Disposing || IsDisposed || Volatile.Read(ref _closing) != 0) return;
                if (Services.Updates.ManagedUpdateGate.Shared.IsActive)
                {
                    ShowOverlay(SR.T("Update.WorkBlocked", "An application update is in progress. Try again afterwards."));
                    return;
                }
                if (_gifStartCts != null)
                {
                    CancelPendingGifStart();
                    return;
                }
                if (IsGifStopInProgress())
                {
                    ShowOverlay(SR.T("Overlay.SavingGif", "SAVING GIF"));
                    return;
                }

                var request = new CancellationTokenSource();
                _gifStartCts = request;
                try
                {
                    ShowGifStartNoticeIfNeeded();
                    // Let the context menu/dialog disappear before sampling.
                    await Task.Delay(GIF_UI_GUARD_MS, request.Token);
                    if (!CanStartGif(request)) return;
                    if (!await PrepareRecordingFrameAsync(request.Token))
                    {
                        if (CanStartGif(request))
                            ShowOverlay(SR.T("Overlay.RecordingNoCurrentFrame", "No current capture frame. Try again."));
                        return;
                    }
                    if (!CanStartGif(request)) return;
                    _gifIgnoreUntilTick = 0;
                    if (!StartGifRecord())
                    {
                        if (CanStartGif(request)) ShowOverlay(SR.T("Overlay.GifSaveFailed", "GIF SAVE FAILED"));
                        return;
                    }
                    _suppressGifCheckedChanged = true;
                    _miRecordingGif.Checked = true;
                    RefreshLiveBadgeState();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Warn("Failed to start GIF recording: " + ex.Message, "LivePreview");
                    if (CanStartGif(request)) ShowOverlay(SR.T("Overlay.GifSaveFailed", "GIF SAVE FAILED"));
                }
                finally
                {
                    _suppressGifCheckedChanged = false;
                    if (ReferenceEquals(_gifStartCts, request)) _gifStartCts = null;
                    request.Dispose();
                }
            }
            else
            {
                CancelPendingGifStart();
                if (Interlocked.Exchange(ref _gifStopGate, 1) != 0) return;
                try
                {
                    _gifLimitTimer?.Stop(); _gifLimitTimer?.Dispose(); _gifLimitTimer = null;
                    StopGifRecordAndSave(null);
                    RefreshLiveBadgeState();
                }
                catch (Exception ex)
                {
                    Log.Debug("Failed to stop recording: " + ex, "LivePreview");
                    Interlocked.Exchange(ref _gifStopGate, 0);
                }
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            RefreshHoverStateByCursor();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            HideOverlay();
        }
        private static void DisableShadowsRecursive(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                if (it is ToolStripDropDownItem ddi)
                {
                    // この時点で DropDown オブジェクト自体は生成済みなので設定可能
                    if (ddi.DropDown != null)
                        ddi.DropDown.DropShadowEnabled = false;

                    // ネストしたサブメニューにも再帰適用
                    if (ddi.DropDown != null)
                        DisableShadowsRecursive(ddi.DropDown.Items);

                    // 遅延生成や後から開かれる場合に備えて保険
                    ddi.DropDownOpening += (s, e) =>
                    {
                        if (ddi.DropDown != null)
                            ddi.DropDown.DropShadowEnabled = false;
                    };
                }
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_privacyFailure) return;

            // 1フレーム後に“確定した”Insetsで再調整
            BeginInvoke((Action)(() =>
            {
                if (_privacyFailure || IsDisposed || Disposing) return;
                var wantClient = GetDesiredClientPhysical();
                SnapClientTopLeftToPhysical(PhysicalCaptureRect.Location, "OnShown");
                SnapClientSizePhysical(wantClient, "OnShown");
                // 位置も最終確認（既存の位置スナップを併用）
                var wantPhys = PhysicalCaptureRect;
                SnapClientTopLeftToPhysical(new Point(wantPhys.X, wantPhys.Y), "OnShown");
            }));
            _shownOnce = true;
            UpdatePreviewActivity();
            RevealIfReady();
        }
        private void SnapClientTopLeftToPhysical(Point wantPhysTL, string tag)
        {
            WindowAligner.AlignClientTopLeftPhysical(this, wantPhysTL);
            var cur = GetClientTopLeftOnScreen();
            Log.Debug($"{tag}: clientTL=({cur.X},{cur.Y}) target=({wantPhysTL.X},{wantPhysTL.Y})", "LivePreview");
        }
        private void ToggleRecord()
        {
            if (_miRecording == null) return;
            _miRecording.Checked = !_miRecording.Checked;
        }
        private void ShowPreferences()
        {
            PrefForm pref;
            try
            {
                pref = PrefForm.ShowSingleton((IWin32Window)this.MainApp);
            }
            catch
            {
                pref = PrefForm.ShowSingleton(this);
            }

            if (pref != null)
            {
                pref?.SetupHistoryTabIfNeededAndShow(HistoryBridge.GetSnapshot());
            }
        }
        private void startCapture()
        {
            try { this.MainApp.openScreen(); }
            catch { }
        }
        private void startOCR()
        {
            try { this.MainApp.openScreenOCR(); }
            catch { }
        }
        private void startLivePreview()
        {
            try { this.MainApp.openScreenLive(); }
            catch { }
        }

        private void SetZoom(float z, bool aspectRatioLocked = false, bool force = false)
        {
            z = Math.Max(0.1f, Math.Min(8.0f, z));
            if (Math.Abs(_zoom - z) < 0.0001f && !force) return;
            _zoom = z;

            // タイトルバー/枠を含めた DPI 正確なサイズに調整（左上は維持）
            var priorClient = ClientSize;
            ResizeToKeepClientForZoom(GetDesiredClientPhysical());
            // TopMost は必要なら維持
            bool topMost = _miTopMost?.Checked ?? this.TopMost;
            if (this.TopMost != topMost) this.TopMost = topMost;
            if (ClientSize != priorClient)
            {
                _lastPresentedClientSize = Size.Empty;
                Invalidate();
            }
            ShowOverlay(SR.F("Overlay.Zoom", "ZOOM {0}%", (_zoom * 100).ToString("F0", System.Globalization.CultureInfo.CurrentUICulture)));
        }
        private bool IsRecordingActive()
        {
            bool gifRecording;
            lock (_gifSync) gifRecording = _gifQueue != null && !_gifQueue.IsAddingCompleted;
            return Interlocked.CompareExchange(ref _rec, null, null) != null || gifRecording;
        }

        private void RefreshLiveBadgeState()
        {
            ApplyEffectiveBackendFps();
            if (_iconBadge == null) return;
            _iconBadge.SetState(_sourceChanged ? LiveBadgeState.Stopped
                : IsRecordingActive() ? LiveBadgeState.Recording
                : _paused ? LiveBadgeState.Paused : LiveBadgeState.Rendering);
        }

        private void TogglePause()
        {
            if (_sourceChanged) return;
            _paused = !_paused;
            _miPauseResume.Text = _paused ? SR.T("Menu.Resume", "Resume") : SR.T("Menu.Pause", "Pause");
            UpdatePreviewActivity();
            RefreshLiveBadgeState();
            Invalidate();
            Invalidate(GetHudInvalidateRect());
            ShowOverlay(_paused
                ? IsRecordingActive() ? SR.T("Overlay.PreviewPausedRecording", "PREVIEW PAUSED · RECORDING")
                    : SR.T("Overlay.Paused", "PAUSED")
                : SR.T("Overlay.Resumed", "RESUMED"));
            Log.Debug($"TogglePause: paused={_paused}", "LivePreview");
        }

        private bool TryBeginFrameWork(out IDisposable reservation)
        {
            if (!Services.Updates.ManagedUpdateGate.Shared.TryReserveWork(out reservation))
            {
                ShowOverlay(SR.T("Update.WorkBlocked", "An application update is in progress. Try again afterwards."));
                return false;
            }
            return true;
        }

        private async void OpenCurrentFrameAsSnapWindow()
        {
            if (!TryBeginFrameWork(out var reservation)) return;
            using (reservation) await OpenCurrentFrameAsSnapWindowCoreAsync();
        }

        private async Task OpenCurrentFrameAsSnapWindowCoreAsync()
        {
            if (MainApp == null)
            {
                ShowOverlay(SR.T("Overlay.NoMainWindow", "NO MAIN WINDOW"));
                return;
            }

            var frame = _directGpuBackend == null ? CloneCurrentFrame() : await AcquireOutputFrameAsync();
            if (IsDisposed || Disposing) { frame?.Dispose(); return; }
            if (frame == null)
            {
                ShowOverlay(SR.T("Overlay.NoFrame", "NO FRAME"));
                return;
            }

            try
            {
                var sw = new Kiritori.SnapWindow(MainApp)
                {
                    StartPosition = FormStartPosition.Manual
                };
                var crop = new Rectangle(0, 0, frame.Width, frame.Height);
                var desired = PointToScreen(Point.Empty);
                sw.CaptureFromBitmap(frame, crop, desired, LoadMethod.Capture);
                ShowOverlay(_paused ? SR.T("Overlay.PausedFrameOpened", "PAUSED FRAME OPENED") : SR.T("Overlay.FrameOpened", "FRAME OPENED"));
                Log.Info("Opened live preview frame as SnapWindow", "LivePreview");
            }
            catch (Exception ex)
            {
                Log.Debug("OpenCurrentFrameAsSnapWindow failed: " + ex.Message, "LivePreview");
                ShowOverlay(SR.T("Overlay.OpenFrameFailed", "OPEN FRAME FAILED"));
            }
            finally
            {
                frame.Dispose();
            }
        }

        private async void SaveCurrentFrame()
        {
            if (!TryBeginFrameWork(out var reservation)) return;
            using (reservation) await SaveCurrentFrameCoreAsync();
        }

        private async Task SaveCurrentFrameCoreAsync()
        {
            var frame = _directGpuBackend == null ? CloneCurrentFrame() : await AcquireOutputFrameAsync();
            if (IsDisposed || Disposing) { frame?.Dispose(); return; }
            if (frame == null)
            {
                ShowOverlay(SR.T("Overlay.NoFrame", "NO FRAME"));
                return;
            }

            try
            {
                var path = ResolveLivePreviewSavePath(".png");
                frame.Save(path, ImageFormat.Png);
                ShowOverlay(SR.T("Overlay.FrameSaved", "FRAME SAVED"));
                Log.Info("Live preview frame saved: " + path, "LivePreview");
            }
            catch (Exception ex)
            {
                Log.Debug("SaveCurrentFrame failed: " + ex.Message, "LivePreview");
                ShowOverlay(SR.T("Overlay.SaveFrameFailed", "SAVE FRAME FAILED"));
            }
            finally
            {
                frame.Dispose();
            }
        }

        private Bitmap CloneCurrentFrame()
        {
            // A live GPU path only retains a startup CPU image. Never
            // expose it as the current displayed snapshot.
            if (_directGpuBackend != null) return null;
            lock (_frameSync)
            {
                var displayed = GetDisplayedFrameLocked();
                return displayed != null ? (Bitmap)displayed.Clone() : null;
            }
        }

        // Caller holds _frameSync. Keep the raw frame so switching effects never compounds them.
        private Bitmap GetDisplayedFrameLocked()
        {
            if (_frameEffect == LiveFrameEffect.None || _latest == null) return _latest;
            if (!ReferenceEquals(_effectSource, _latest))
            {
                var processed = LiveFrameEffects.Apply(_latest, _frameEffect, _mosaicBlockSize);
                _effectFrame?.Dispose();
                _effectFrame = processed;
                _effectSource = _latest;
            }
            return _effectFrame;
        }

        private void RefreshEffectFrame()
        {
            lock (_frameSync)
            {
                _effectFrame?.Dispose(); _effectFrame = null; _effectSource = null;
            }
            using (var frame = CloneCurrentFrame())
                if (frame != null) _rec?.UpdateLatestFrame(frame);
            Invalidate();
        }

        private async void ToggleTitlebar()
        {
            if (_directGpuBackend != null && !await EnsureCpuPreviewAsync("titlebar change")) return;
            if (IsDisposed || Disposing) return;
            var clientRect = new RECT();
            GetClientRect(this.Handle, out clientRect);
            var desiredClient = new Size(clientRect.Right - clientRect.Left, clientRect.Bottom - clientRect.Top);
            var clientOrigin = GetClientTopLeftOnScreen();
            var oldInsets = GetNcInsets();

            if (_miTitlebar.Checked) HideCaptionBarTemporarily();
            else RestoreCaptionBar();
            if (_privacyFailure) return;
            _miTitlebar.Checked = !_miTitlebar.Checked;

            Action apply = () =>
            {
                ForceRefreshNonClient();
                if (_privacyFailure) return;
                ResizeToKeepClient(desiredClient);

                var newInsets = GetNcInsets();
                SnapClientTopLeftToPhysical(clientOrigin, "ToggleTitlebar");
                UpdateShadowMenuState();

                Log.Debug($"ToggleTitlebar: CaptionHidden={_captionHidden}, DeviceDpi={this.DeviceDpi}", "LivePreview");
                Log.Debug($"ToggleTitlebar: Insets(before) {InsetsStr(oldInsets)} -> (after) {InsetsStr(newInsets)}", "LivePreview");
                Log.Debug($"ToggleTitlebar: ClientNow={this.ClientSize.Width}x{this.ClientSize.Height}, BoundsNow={RectStr(new Rectangle(this.Left, this.Top, this.Width, this.Height))}", "LivePreview");
            };

            if (_ctx != null && _ctx.Visible)
            {
                var ctx = _ctx;
                ToolStripDropDownClosedEventHandler closedHandler = null;
                closedHandler = (s, e) =>
                {
                    ctx.Closed -= closedHandler;
                    try
                    {
                        if (IsHandleCreated && !IsDisposed)
                            BeginInvoke(apply);
                    }
                    catch { }
                };
                ctx.Closed += closedHandler;
            }
            else
            {
                BeginInvoke(apply);
            }
            Properties.Settings.Default.LivePreviewShowTitlebar = _miTitlebar.Checked;
            try { Properties.Settings.Default.Save(); }
            catch (Exception ex) { Log.Warn("Failed to save live preview title bar setting: " + ex.Message, "LivePreview"); }
            ShowOverlay(_captionHidden ? SR.T("Overlay.TitleBarHidden", "TITLE BAR HIDDEN") : SR.T("Overlay.TitleBarShown", "TITLE BAR SHOWN"));
        }
        private System.Drawing.Point GetClientTopLeftOnScreen()
        {
            RECT crc; GetClientRect(this.Handle, out crc);
            MapWindowPoints(this.Handle, IntPtr.Zero, ref crc, 2);
            return new System.Drawing.Point(crc.Left, crc.Top);
        }

        // クライアント左上を「物理pxの CaptureRect.X/Y」に合わせる
        private void AlignClientTopLeftPhysical(string tag, bool topMost)
        {
            this.TopMost = topMost;
            SnapClientTopLeftToPhysical(PhysicalCaptureRect.Location, tag);
        }
        private readonly Stopwatch _recFpsWatch = Stopwatch.StartNew();
        //private long _recLastTicks;
        private void RequestFrameInvalidate()
        {
            if (_privacyFailure || !IsHandleCreated || IsDisposed || Disposing) return;
            if (Interlocked.Exchange(ref _frameInvalidatePending, 1) != 0) return;

            try
            {
                BeginInvoke((Action)(() =>
                {
                    try
                    {
                        if (_privacyFailure || IsDisposed || Disposing) return;
                        Invalidate();
                        if (!_firstFrameShown)
                        {
                            _firstFrameShown = true;
                            _firstFrameReady = true;
                        }

                        bool currentPreviewFrame;
                        lock (_frameSync) currentPreviewFrame = _validatedBackendGeneration == Volatile.Read(ref _backendGeneration);
                        if (currentPreviewFrame) CompleteTemporaryCaptureExclusion();
                    }
                    finally
                    {
                        Interlocked.Exchange(ref _frameInvalidatePending, 0);
                    }
                }));
            }
            catch (ObjectDisposedException)
            {
                Interlocked.Exchange(ref _frameInvalidatePending, 0);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref _frameInvalidatePending, 0);
            }
        }

        private void OnFrameArrived(LiveCaptureFrameEventArgs e)
            => OnFrameArrivedCore(e, null, 0);

        private void OnFrameArrivedCore(LiveCaptureFrameEventArgs e, LiveCaptureBackend backend, int generation)
        {
            Bitmap bmp = e?.Bitmap;
            if (Log.IsEnabled(LogLevel.Trace))
                Log.Trace($"[LivePreview] FrameArrived: paused={_paused}, maxFps={_maxFps}, policy={_policy}", "LivePreview");
            bool ownsIncoming = e != null && e.TransfersOwnership;
            bool consumedIncoming = false;
            Bitmap recordingFrame = null;
            var recorder = Interlocked.CompareExchange(ref _rec, null, null);
            BlockingCollection<(Bitmap bmp, int deltaCs)> gifQueue;
            lock (_gifSync)
                gifQueue = Interlocked.CompareExchange(ref _closing, 0, 0) == 0 ? _gifQueue : null;

            try
            {
                if (_privacyFailure || Volatile.Read(ref _closing) != 0 || _sourceChanged || bmp == null ||
                    (backend != null && !IsCurrentBackend(backend, generation))) return;
                // Direct presentations account for their own source and display counts.
                if (backend is WindowsGraphicsCaptureBackend gpu && ReferenceEquals(gpu, _directGpuBackend))
                {
                    Interlocked.Increment(ref _directCpuTransfers);
                    if (!gpu.DirectPreviewEnabled) Interlocked.Increment(ref _srcCount);
                }
                else Interlocked.Increment(ref _srcCount);
                LiveFrameEffect effect;
                int mosaicBlockSize;
                lock (_frameSync) { effect = _frameEffect; mosaicBlockSize = _mosaicBlockSize; }
                OfferMp4InputFrame(bmp, recorder, backend, generation, effect, mosaicBlockSize, ref recordingFrame);
                if (_privacyFailure || (backend != null && !IsCurrentBackend(backend, generation))) return;
                if (gifQueue != null)
                    OfferGifFrame(bmp, recordingFrame, effect, mosaicBlockSize, gifQueue, backend, generation, e.SourceSequence);
                OfferPreviewFrame(bmp, ownsIncoming, backend, generation, e.SourceSequence, ref consumedIncoming);
            }
            finally
            {
                recordingFrame?.Dispose();
                if (ownsIncoming && !consumedIncoming && bmp != null)
                    bmp.Dispose();
            }
        }
        // A WGC capture can be silent after its last changed source frame.
        // Keep one latest raw sample when GIF's independent rate gate cannot
        // accept it yet. The ordinary periodic GDI producer does not need
        // this extra copy; synthetic injection can exercise the WGC seam.
        private void OfferGifFrame(Bitmap frame, Bitmap processed, LiveFrameEffect effect, int mosaic,
            BlockingCollection<(Bitmap bmp, int deltaCs)> queue, LiveCaptureBackend backend, int generation,
            long sourceSequence)
        {
            bool capReached = false;
            try
            {
                lock (_gifSync)
                {
                    if (_privacyFailure || !ReferenceEquals(queue, _gifQueue) || queue.IsAddingCompleted || _sourceChanged ||
                        Volatile.Read(ref _closing) != 0 ||
                        (backend != null && !IsCurrentBackend(backend, generation))) return;
                    if (_gifIgnoreUntilTick != 0 && unchecked(Environment.TickCount - _gifIgnoreUntilTick) < 0) return;
                    _gifIgnoreUntilTick = 0;
                    if (sourceSequence > 0)
                    {
                        if (_gifObservedGeneration == generation && sourceSequence <= _gifObservedSequence) return;
                        _gifObservedGeneration = generation;
                        _gifObservedSequence = sourceSequence;
                    }

                    long nowMs = _gifClock.ElapsedMilliseconds;
                    int fps = _gifOpt?.GifFps ?? 10;
                    bool due = GifSampleDueLocked(queue, nowMs, fps);
                    bool retainTrailing = backend == null || backend is WindowsGraphicsCaptureBackend;
                    if (!due && !retainTrailing) return;

                    long bytes = (long)frame.Width * frame.Height * 4L;
                    long replacedBytes = _gifTrailingFrame == null ? 0 :
                        (long)_gifTrailingFrame.Width * _gifTrailingFrame.Height * 4L;
                    if (bytes > GifMaxBufferedBytes - _gifBufferedBytes - _gifQueuedBytes + replacedBytes)
                    {
                        capReached = true;
                    }
                    else
                    {
                        // Dispose the superseded latest sample before cloning
                        // a replacement; ownership and accounting never grow
                        // beyond the same shared queue/retained byte budget.
                        ClearGifTrailingLocked();
                        _gifQueuedBytes += bytes;
                        Bitmap owned = null;
                        bool transferred = false;
                        try
                        {
                            if (processed != null)
                                owned = (Bitmap)processed.Clone();
                            else if (due && effect != LiveFrameEffect.None)
                                owned = LiveFrameEffects.Apply(frame, effect, mosaic);
                            else
                                owned = (Bitmap)frame.Clone();

                            if (_privacyFailure || _sourceChanged || Volatile.Read(ref _closing) != 0 ||
                                (backend != null && !IsCurrentBackend(backend, generation))) return;
                            if (due && queue.TryAdd((owned, GifElapsedCs(_gifLastMs, nowMs))))
                            {
                                owned = null;
                                transferred = true;
                                _gifLastMs = nowMs;
                            }
                            else if (retainTrailing)
                            {
                                // Keep raw pixels for a rejected sample. Apply
                                // the captured effect only if it is actually
                                // admitted later, not on every skipped frame.
                                _gifTrailingFrame = owned;
                                _gifTrailingEffect = processed != null || due ? LiveFrameEffect.None : effect;
                                _gifTrailingMosaic = mosaic;
                                _gifTrailingBackend = backend;
                                _gifTrailingGeneration = generation;
                                _gifTrailingCapturedMs = nowMs;
                                owned = null;
                                transferred = true;
                                ScheduleGifTrailingLocked(queue);
                            }
                        }
                        finally
                        {
                            owned?.Dispose();
                            if (!transferred) _gifQueuedBytes = Math.Max(0, _gifQueuedBytes - bytes);
                        }
                    }
                }
                if (capReached) TryAutoStopGifIfCapReached(queue);
            }
            catch (Exception ex) { Log.Warn("GIF input sample: " + ex.Message, "LivePreview"); }
        }

        // Reserve one physical queue slot for an eligible trailing frame when
        // the user stops immediately while the worker is still catching up.
        private bool GifQueueHasInputSlot(BlockingCollection<(Bitmap bmp, int deltaCs)> queue)
            => queue.Count < (queue.BoundedCapacity > 0 ? queue.BoundedCapacity : GifQueueCapacity) - 1;

        private bool NeedsGifInputSlot(int fps) => LiveFrameDemand.NeedsPreviewSampling(fps, _effectiveBackendFps);

        private bool GifSampleDueLocked(BlockingCollection<(Bitmap bmp, int deltaCs)> queue, long nowMs, int fps)
        {
            if (!GifQueueHasInputSlot(queue) || GifElapsedCs(_gifLastMs, nowMs) < 2) return false;
            return !NeedsGifInputSlot(fps) || _gifInputDeadline.TryTake(Stopwatch.GetTimestamp(), fps);
        }

        private void ClearGifTrailingLocked(bool disposeTimer = false)
        {
            if (_gifTrailingFrame != null)
            {
                _gifQueuedBytes = Math.Max(0, _gifQueuedBytes -
                    (long)_gifTrailingFrame.Width * _gifTrailingFrame.Height * 4L);
                _gifTrailingFrame.Dispose();
                _gifTrailingFrame = null;
            }
            _gifTrailingBackend = null;
            if (disposeTimer)
            {
                _gifTrailingTimer?.Dispose();
                _gifTrailingTimer = null;
            }
            else _gifTrailingTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void ScheduleGifTrailingLocked(BlockingCollection<(Bitmap bmp, int deltaCs)> queue)
        {
            if (_gifTrailingFrame == null || !ReferenceEquals(queue, _gifQueue) ||
                queue.IsAddingCompleted || Volatile.Read(ref _closing) != 0 || _sourceChanged || _privacyFailure) return;
            int fps = _gifOpt?.GifFps ?? 10;
            long nowMs = _gifClock.ElapsedMilliseconds;
            int delay = NeedsGifInputSlot(fps) ? _gifInputDeadline.DelayMilliseconds(Stopwatch.GetTimestamp(), fps) : 0;
            if (GifElapsedCs(_gifLastMs, nowMs) < 2)
                delay = Math.Max(delay, (int)Math.Max(1L, 20L - Math.Max(0L, nowMs - _gifLastMs)));
            if (!GifQueueHasInputSlot(queue)) delay = Math.Max(delay, 15);
            // A timer belongs to this exact queue. A late callback from an
            // earlier recording cannot affect the replacement session.
            if (_gifTrailingTimer == null)
                _gifTrailingTimer = new System.Threading.Timer(_ => FlushGifTrailing(queue), null,
                    Timeout.Infinite, Timeout.Infinite);
            _gifTrailingTimer.Change(Math.Max(1, delay), Timeout.Infinite);
        }

        private bool GifTrailingSourceCurrent()
        {
            if (_privacyFailure || _sourceChanged) return false;
            var backend = _gifTrailingBackend;
            if (backend == null) return true; // explicitly injected synthetic frames only
            return ReferenceEquals(backend, _backend) && _gifTrailingGeneration == Volatile.Read(ref _backendGeneration) &&
                _selectedSourceIdentity != null && _selectedSourceIdentity.Matches(PhysicalCaptureRect);
        }

        private void FlushGifTrailing(BlockingCollection<(Bitmap bmp, int deltaCs)> queue)
        {
            try
            {
                lock (_gifSync)
                {
                    if (!ReferenceEquals(queue, _gifQueue) || _gifTrailingFrame == null ||
                        Volatile.Read(ref _closing) != 0 || queue.IsAddingCompleted) return;
                    if (!GifTrailingSourceCurrent())
                    {
                        ClearGifTrailingLocked();
                        return;
                    }
                    long nowMs = _gifClock.ElapsedMilliseconds;
                    if (!GifSampleDueLocked(queue, nowMs, _gifOpt?.GifFps ?? 10))
                    {
                        ScheduleGifTrailingLocked(queue);
                        return;
                    }
                    PublishGifTrailingLocked(queue, nowMs);
                    if (_gifTrailingFrame != null) ScheduleGifTrailingLocked(queue);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Trailing GIF sample: " + ex.Message, "LivePreview");
                lock (_gifSync)
                    if (ReferenceEquals(queue, _gifQueue)) ClearGifTrailingLocked();
            }
        }

        private void PublishGifTrailingLocked(BlockingCollection<(Bitmap bmp, int deltaCs)> queue, long sampleMs)
        {
            if (_gifTrailingFrame == null) return;
            if (_gifTrailingEffect != LiveFrameEffect.None)
            {
                // Bounded one-frame transform overlap. The prepared bitmap
                // has exactly the same dimensions and replaces its reservation.
                var transformed = LiveFrameEffects.Apply(_gifTrailingFrame, _gifTrailingEffect, _gifTrailingMosaic);
                _gifTrailingFrame.Dispose();
                _gifTrailingFrame = transformed;
                _gifTrailingEffect = LiveFrameEffect.None;
            }
            if (!GifTrailingSourceCurrent())
            {
                ClearGifTrailingLocked();
                return;
            }
            int delta = GifElapsedCs(_gifLastMs, sampleMs);
            if (delta < 2 || !queue.TryAdd((_gifTrailingFrame, delta))) return;
            // Transfer the existing reservation directly to the worker.
            _gifTrailingFrame = null;
            _gifTrailingBackend = null;
            _gifLastMs = sampleMs;
            _gifTrailingTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        private void FlushGifTrailingAtStopLocked(BlockingCollection<(Bitmap bmp, int deltaCs)> queue, long stopMs)
        {
            try
            {
                if (_gifTrailingFrame == null || !GifTrailingSourceCurrent()) return;
                // If Stop wins before the deadline, preserve the final sample
                // only when both preceding and final durations can represent
                // at least 2cs of measured time. Never show a future frame
                // earlier than its actual capture time or stretch the GIF.
                long sampleMs = Math.Max(_gifTrailingCapturedMs, _gifLastMs + 20L);
                if (GifElapsedCs(_gifLastMs, sampleMs) >= 2 && GifElapsedCs(sampleMs, stopMs) >= 2)
                    PublishGifTrailingLocked(queue, sampleMs);
            }
            catch (Exception ex) { Log.Warn("Final trailing GIF sample: " + ex.Message, "LivePreview"); }
            finally { ClearGifTrailingLocked(disposeTimer: true); }
        }

        private static int GifElapsedCs(long fromMs, long toMs)
        {
            if (fromMs < 0 || toMs <= fromMs) return 0;
            long fromCs = fromMs / 10 + (fromMs % 10 >= 5 ? 1 : 0);
            long toCs = toMs / 10 + (toMs % 10 >= 5 ? 1 : 0);
            return (int)Math.Min(int.MaxValue, Math.Max(0, toCs - fromCs));
        }

        private static int AddGifDelay(int current, int delta) =>
            (int)Math.Min(int.MaxValue, (long)Math.Max(0, current) + Math.Max(0, delta));

        private static void FinalizeGifTimeline(IList<int> delays, int tail)
        {
            if (delays == null || delays.Count == 0) return;
            int last = delays.Count - 1;
            delays[last] = AddGifDelay(delays[last], tail);
            // Browser-friendly minimum delay (2cs). The accepted sample cadence
            // is >= 2cs; only an immediate final stop can produce a shorter
            // last frame. Borrow the few centiseconds from its predecessor
            // when possible instead of adding duration to every frame.
            if (delays[last] < 2)
            {
                int missing = 2 - delays[last];
                if (last > 0)
                {
                    int available = Math.Max(0, delays[last - 1] - 2);
                    int borrowed = Math.Min(missing, available);
                    delays[last - 1] -= borrowed;
                }
                delays[last] = 2;
            }
        }

        private void LogPerfStats()
        {
            int hashes = Interlocked.Exchange(ref _hashCount, 0);
            int draws = Interlocked.Exchange(ref _drawCount, 0);
            int skips = Interlocked.Exchange(ref _skipCount, 0);
            double tickToMs = 1000.0 / Stopwatch.Frequency;
            long hashTicks = Interlocked.Exchange(ref _hashTimeTicksTotal, 0);
            long drawTicks = Interlocked.Exchange(ref _drawTimeTicksTotal, 0);
            double hashAvg = hashes > 0 ? hashTicks * tickToMs / hashes : 0;
            double drawAvg = draws > 0 ? drawTicks * tickToMs / draws : 0;
            Log.Info($"PerfStats: PaintedFPS={_dispFps}, SrcFPS={_srcFps}, Backend={_effectiveCaptureBackend}, Policy={_policy}, BackendFps={_effectiveBackendFps}, IdleThrottle={ShouldIdleThrottle()}, AdaptiveSkipStreak={_adaptiveSkipStreak}, Skip={skips}, HashAvg={hashAvg:F3}ms, PublishAvg={drawAvg:F3}ms (hashCount={hashes}, publishCount={draws})", "LivePreview");
        }

        private void UpdatePerf(object state)
        {
            if (!_showStats) return;
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                _currentProcess.Refresh();

                // CPU計算
                var newCpuTime = _currentProcess.TotalProcessorTime;
                //var elapsed = 1.0; // 秒間隔なので1秒
                _cpuUsage = (newCpuTime - _lastCpuTime).TotalMilliseconds / (Environment.ProcessorCount * 1000.0) * 100.0;
                _lastCpuTime = newCpuTime;

                // メモリ
                _memUsage = _currentProcess.WorkingSet64;

                this.BeginInvoke((Action)(() => this.Invalidate()));
            }
            catch (ObjectDisposedException) { /* ignore: 閉じた直後の競合 */ }
            catch (InvalidOperationException) { /* ignore: ハンドル競合 */ }

        }
        // ---- 自己キャプチャ除外 ----
        private static void TryExcludeFromCapture(IntPtr hwnd)
        {
            try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { }
        }

        // タイトルバーを隠す
        public void HideCaptionBarTemporarily()
        {
            if (_captionHidden || this.IsDisposed || !this.IsHandleCreated) return;

            var prevState = this.WindowState;
            if (prevState == FormWindowState.Maximized) this.WindowState = FormWindowState.Normal;

            var h = this.Handle;
            _origStyle = GetWindowLong(h, GWL_STYLE);

            int style = _origStyle & ~WS_CAPTION;
            if ((style & WS_THICKFRAME) == 0 && (style & WS_BORDER) == 0)
                style |= WS_THICKFRAME;

            SetWindowLong(h, GWL_STYLE, style);

            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            if (!EnsureRequiredCaptureExclusion()) return;

            RedrawWindow(h, IntPtr.Zero, IntPtr.Zero,
                RDW_INVALIDATE | RDW_UPDATENOW | RDW_FRAME | RDW_ALLCHILDREN);

            RECT rc;
            if (GetWindowRect(h, out rc))
            {
                int w = rc.Right - rc.Left;
                int hgt = rc.Bottom - rc.Top;
                SetWindowPos(this.Handle, IntPtr.Zero, this.Left, this.Top, w + 1, hgt + 1, SWP_NOZORDER | SWP_NOACTIVATE);
                SetWindowPos(this.Handle, IntPtr.Zero, this.Left, this.Top, w, hgt,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                if (!EnsureRequiredCaptureExclusion()) return;
            }

            _captionHidden = true;
            ApplyTablessShadow(_shadowTabless);
            UpdateShadowMenuState();

            var m = new MARGINS { cxLeftWidth = 1, cxRightWidth = 1, cyTopHeight = 1, cyBottomHeight = 1 };
            try { DwmExtendFrameIntoClientArea(this.Handle, ref m); } catch { }
        }

        public void RestoreCaptionBar()
        {
            if (!_captionHidden || this.IsDisposed || !this.IsHandleCreated) return;
            var h = this.Handle;

            if (_origStyle != 0)
            {
                const int captionFrameStyle = WS_CAPTION | WS_THICKFRAME;
                int currentStyle = GetWindowLong(h, GWL_STYLE);
                int restoredStyle = (currentStyle & ~captionFrameStyle) | (_origStyle & captionFrameStyle);
                SetWindowLong(h, GWL_STYLE, restoredStyle);
                SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                if (!EnsureRequiredCaptureExclusion()) return;
                RedrawWindow(h, IntPtr.Zero, IntPtr.Zero,
                    RDW_INVALIDATE | RDW_UPDATENOW | RDW_FRAME | RDW_ALLCHILDREN);
            }
            _captionHidden = false;
            ApplyTablessShadow(false);
            UpdateShadowMenuState();

            var m = new MARGINS(); // 0
            try { DwmExtendFrameIntoClientArea(this.Handle, ref m); } catch { }
        }

        private void UpdateShadowMenuState()
        {
            if (_miShadow == null) return;
            _miShadow.Enabled = _captionHidden;
        }

        private void ForceRefreshNonClient()
        {
            if (!IsHandleCreated || IsDisposed) return;
            var h = this.Handle;

            SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            if (!EnsureRequiredCaptureExclusion()) return;

            RedrawWindow(h, IntPtr.Zero, IntPtr.Zero,
                RDW_INVALIDATE | RDW_UPDATENOW | RDW_FRAME | RDW_ALLCHILDREN);

            RECT rc;
            if (GetWindowRect(h, out rc))
            {
                int w = rc.Right - rc.Left;
                int hgt = rc.Bottom - rc.Top;
                SetWindowPos(h, IntPtr.Zero, this.Left, this.Top, w + 1, hgt + 1,
                    SWP_NOZORDER | SWP_NOACTIVATE);
                SetWindowPos(h, IntPtr.Zero, this.Left, this.Top, w, hgt,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
                if (!EnsureRequiredCaptureExclusion()) return;
            }
        }
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_ENTERSIZEMOVE = 0x0231;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int WM_SIZING = 0x0214;
        private const int WM_SETCURSOR = 0x0020;
        private const int RESIZE_GRIP  = 6;   // リサイズ縁の幅は好みで
        private Cursor _lastCursor;

        // 必要なら既存を使ってOK（例：GetCloseRect() があるならそれを使う）
        private bool IsPointOverClose(Point p)
        {
            if (!ShouldShowInlineClose()) return false;
            // Also guard transient hover/DPI changes if the last HUD paint
            // has not yet caught up to the canonical layout.
            var rc = GetCloseRect();
            if (_hudAlpha > 0 && rc.IntersectsWith(_hudRect)) return false;
            return !rc.IsEmpty && rc.Contains(p);
        }

        // HUD がクリック可能かどうか（既存の状態を利用）
        private bool IsHudClickableAt(Point p)
        {
            return !_hudRect.IsEmpty && _hudRect.Contains(p) && IsHudInteractable();
        }

        // “縁”かどうかを判定して適切なサイズカーソルを返す
        private bool IsInResizeHotZone(Point p, out Cursor cur)
        {
            int w = this.ClientSize.Width, h = this.ClientSize.Height;
            bool left   = p.X < RESIZE_GRIP;
            bool right  = p.X >= w - RESIZE_GRIP;
            bool top    = p.Y < RESIZE_GRIP;
            bool bottom = p.Y >= h - RESIZE_GRIP;

            // 四隅優先
            if ((left && top) || (right && bottom))   { cur = Cursors.SizeNWSE; return true; }
            if ((right && top) || (left && bottom))   { cur = Cursors.SizeNESW; return true; }
            if (left || right)                        { cur = Cursors.SizeWE;  return true; }
            if (top  || bottom)                       { cur = Cursors.SizeNS;  return true; }

            cur = Cursors.Default;
            return false;
        }

        // 何度も代入しない（ちらつき防止）
        private void SetCursorOnce(Cursor c, ref Message m)
        {
            if (!ReferenceEquals(_lastCursor, c))
            {
                Cursor.Current = c;
                _lastCursor = c;
            }
            m.Result = (IntPtr)1; // handled
        }
        private static Cursor CursorFromHit(int hit)
        {
            switch (hit)
            {
                case HTLEFT:
                case HTRIGHT:       return Cursors.SizeWE;
                case HTTOP:
                case HTBOTTOM:      return Cursors.SizeNS;
                case HTTOPLEFT:
                case HTBOTTOMRIGHT: return Cursors.SizeNWSE;
                case HTTOPRIGHT:
                case HTBOTTOMLEFT:  return Cursors.SizeNESW;
                default:            return null; // リサイズ系以外は null を返す
            }
        }

        protected override void WndProc(ref Message m)
        {
            // const int WM_DPICHANGED    = 0x02E0;

            // if (m.Msg == WM_DPICHANGED)
            // {
            //     try
            //     {
            //         long w = m.WParam.ToInt64();
            //         int newDpiX = (int)(w & 0xFFFF);
            //         int newDpiY = (int)((w >> 16) & 0xFFFF);
            //         var rc = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
            //         Log.Debug($"WM_DPICHANGED: DeviceDpi {this.DeviceDpi} -> {newDpiX}/{newDpiY}, suggested={RectStr(rc)}");
            //     }
            //     catch { }

            //     try
            //     {
            //         // 位置→サイズ（物理）
            //         // MoveThenResizePhysicalWithLogs("WM_DPICHANGED", _miTopMost?.Checked ?? this.TopMost);
            //         ResizeToKeepClient(GetDesiredClientPhysical());
            //         AlignClientTopLeftPhysical("WM_DPICHANGED", _miTopMost?.Checked ?? this.TopMost);
            //     }
            //     catch (Exception ex)
            //     {
            //         Log.Debug("WM_DPICHANGED: reapply failed: " + ex.Message);
            //     }
            // }
            if (_captionHidden && m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
            {
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WM_LBUTTONDBLCLK)
            {
                var pt = this.PointToClient(Cursor.Position);

                // Close button
                if (IsPointOverClose(pt))
                {
                    BeginInlineClosePress();
                    return;
                }
                // HUD area(pause/resume)
                if (!IsHudInteractable() || !_hudRect.Contains(pt))
                {
                    if (!IsNearResizeEdge(pt))
                    {
                        TogglePause();
                        Invalidate(GetHudInvalidateRect());
                        _maybeDrag = false;
                        return;
                    }
                }
            }

            if (m.Msg == WM_SIZING && _aspectLockOnShift && IsShiftDown())
            {
                var aspect = _aspectRatio > 0f ? _aspectRatio : GetCurrentAspect();
                RECT rc = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                int edge = m.WParam.ToInt32();
                int minW = Math.Max(1, this.MinimumSize.Width);
                int minH = Math.Max(1, this.MinimumSize.Height);
                ApplyAspectSizing(ref rc, edge, aspect, minW, minH);
                Marshal.StructureToPtr(rc, m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }

            if (m.Msg == WM_LBUTTONDOWN)
            {
                var pt = this.PointToClient(Cursor.Position);

                // 閉じるボタン（既存動作は維持）
                if (IsPointOverClose(pt))
                {
                    BeginInlineClosePress();
                    return;
                }

                // HUD上でもドラッグ優先にする ---
                _downOnHud = (_hudAlpha > 0 && _hudRect.Contains(pt) && IsHudInteractable());
                _hudDown = _downOnHud; // 視覚フィードバックは従来通り
                if (_hudDown) Invalidate(_hudRect);

                _maybeDrag = true;
                _downClient = pt;
                _downScreen = Cursor.Position;
                _downTick = Environment.TickCount;

                // リサイズエッジは従来通り OS リサイズへ
                if (IsNearResizeEdge(pt))
                {
                    base.WndProc(ref m);
                    return;
                }
                return;
            }
            else if (m.Msg == WM_MOUSEMOVE)
            {
                var closeCursor = this.PointToClient(Cursor.Position);
                SetInlineCloseWindowHot(ClientRectangle.Contains(closeCursor));
                UpdateCloseHover(closeCursor);

                if (_maybeDrag && (Control.MouseButtons & MouseButtons.Left) != 0)
                {
                    var curClient = this.PointToClient(Cursor.Position);

                    // SystemInformation.DragSize/2 か固定スロップ
                    var drag = SystemInformation.DragSize;
                    bool exceed =
                        Math.Abs(curClient.X - _downClient.X) >= Math.Max(DRAG_SLOP, drag.Width / 2) ||
                        Math.Abs(curClient.Y - _downClient.Y) >= Math.Max(DRAG_SLOP, drag.Height / 2);

                    if (exceed)
                    {
                        _maybeDrag = false;

                        // HUDプレスの見た目は解除（リング押下状態を戻す）
                        if (_hudDown) { _hudDown = false; Invalidate(_hudRect); }

                        ReleaseCapture();
                        BeginDragHighlight();
                        SendMessage(this.Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                        return;
                    }
                }
            }
            else if (m.Msg == WM_LBUTTONUP)
            {
                // 閉じるボタン（既存動作）
                if (_closeDown)
                {
                    bool insideX = IsPointOverClose(this.PointToClient(Cursor.Position));
                    _closeDown = false;
                    Capture = false;
                    var rect = GetCloseRect();
                    if (!rect.IsEmpty) Invalidate(rect);
                    if (insideX)
                    {
                        Log.Info("LivePreviewWindow closed by user (icon)", "LivePreview");
                        this.Close();
                    }
                    // Releasing outside cancels close, not a drag or HUD click.
                    return;
                }

                // クリック／ドラッグ判定 ---
                bool wasMaybeDrag = _maybeDrag;
                _maybeDrag = false;

                // HUDの押下見た目は解除
                if (_hudDown) { _hudDown = false; Invalidate(_hudRect); }

                // “その場クリック”の判定
                int elapsed = Environment.TickCount - _downTick;
                var curScr = Cursor.Position;
                int dx = Math.Abs(curScr.X - _downScreen.X);
                int dy = Math.Abs(curScr.Y - _downScreen.Y);

                bool nearNoMove = (dx < DRAG_SLOP && dy < DRAG_SLOP);
                bool quick = (elapsed <= CLICK_MS);
                bool upInsideHud = (_hudAlpha > 0 && _hudRect.Contains(this.PointToClient(Cursor.Position)) && IsHudInteractable());

                if (wasMaybeDrag && _downOnHud && upInsideHud && nearNoMove && quick)
                {
                    TogglePause();              // ← その場クリックで再生/一時停止
                    Invalidate(GetHudInvalidateRect());
                }

                _downOnHud = false;             // リセット
                return;
            }
            if (m.Msg == WM_NCLBUTTONDOWN && m.WParam == (IntPtr)HTCAPTION)
            {
                BeginDragHighlight();
            }
            if (m.Msg == WM_NCHITTEST)
            {
                base.WndProc(ref m);
                int res = (int)m.Result;
                if (res != HTCLIENT) return;

                int grip = Math.Max(8, this.DeviceDpi * 8 / 96);
                int x = unchecked((short)((long)m.LParam & 0xFFFF));
                int y = unchecked((short)(((long)m.LParam >> 16) & 0xFFFF));
                var p = PointToClient(new System.Drawing.Point(x, y));
                int w = this.ClientSize.Width, h = this.ClientSize.Height;

                bool left = p.X <= grip;
                bool right = p.X >= w - grip;
                bool top = p.Y <= grip;
                bool bottom = p.Y >= h - grip;

                if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
                if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
                if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                if (left) { m.Result = (IntPtr)HTLEFT; return; }
                if (right) { m.Result = (IntPtr)HTRIGHT; return; }
                if (top) { m.Result = (IntPtr)HTTOP; return; }
                if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
                return;
            }

            if (m.Msg == WM_ENTERSIZEMOVE)
            {
                _inSizingLoop = true;
                var oldInv = Rectangle.Union(GetHudInvalidateRect(), GetHoverInvalidateRect());
                _hudTargetAlpha = 0;             // HUDはフェードアウト
                SetHoverInstant(_isDraggingWindow); // ホバーはドラッグ中なら即時ON, それ以外OFF
                _hudHot = _hudDown = false;
                if (_hudCursorIsHand) { Cursor = Cursors.Default; _hudCursorIsHand = false; }
                if (!oldInv.IsEmpty) Invalidate(oldInv);
                _hudRect = Rectangle.Empty;
            }
            else if (m.Msg == WM_EXITSIZEMOVE)
            {
                _inSizingLoop = false;
                CenterOverlay();

                if (_isDraggingWindow)
                    EndDragHighlight();     // ← ドラッグ終わりは既存どおり即時復帰
                else
                    RefreshHoverStateByCursor(); // ← 以前の ShowPlaybackOverlay() をやめて、位置で決める

                var inv = Rectangle.Union(GetHudInvalidateRect(), GetHoverInvalidateRect());
                if (!inv.IsEmpty) Invalidate(inv);
            }
            if (m.Msg == WM_SETCURSOR)
            {
                int hit = unchecked((int)((long)m.LParam & 0xFFFF));

                // 1) リサイズ系 HT なら、そのままサイズカーソルを明示
                var rz = CursorFromHit(hit);
                if (rz != null)
                {
                    SetCursorOnce(rz, ref m);
                    return;
                }

                // 2) クライアント/キャプションは Hand or SizeAll
                if (hit == HTCLIENT || hit == HTCAPTION)
                {
                    var pt = this.PointToClient(Cursor.Position);

                    // ×ボタン or クリック可能HUDは Hand
                    if (IsPointOverClose(pt) || IsHudClickableAt(pt))
                    {
                        SetCursorOnce(Cursors.Hand, ref m);
                        return;
                    }

                    // 通常ホバーは SizeAll
                    SetCursorOnce(Cursors.SizeAll, ref m);
                    return;
                }

                // 3) その他（HTNOWHERE 等）も安全側で SizeAll にしておく
                SetCursorOnce(Cursors.SizeAll, ref m);
                return;
            }
            base.WndProc(ref m);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _lastCursor = null; // 次回の WM_SETCURSOR で必ず更新させる
        }

        private static bool IsShiftDown()
        {
            const int VK_SHIFT = 0x10;
            short s = GetKeyState(VK_SHIFT);
            return (s & 0x8000) != 0;
        }

        private static void ApplyAspectSizing(ref RECT rc, int edge, float aspect, int minW, int minH)
        {
            int w = Math.Max(minW, rc.Right - rc.Left);
            int h = Math.Max(minH, rc.Bottom - rc.Top);

            const int WMSZ_LEFT = 1, WMSZ_RIGHT = 2, WMSZ_TOP = 3, WMSZ_TOPLEFT = 4,
                    WMSZ_TOPRIGHT = 5, WMSZ_BOTTOM = 6, WMSZ_BOTTOMLEFT = 7;
            // , WMSZ_BOTTOMRIGHT = 8;

            switch (edge)
            {
                case WMSZ_LEFT:
                case WMSZ_RIGHT:
                    {
                        h = (int)Math.Round(w / aspect);
                        h = Math.Max(h, minH);
                        if (edge == WMSZ_RIGHT) rc.Bottom = rc.Top + h;
                        else rc.Top = rc.Bottom - h;
                        break;
                    }
                case WMSZ_TOP:
                case WMSZ_BOTTOM:
                    {
                        w = (int)Math.Round(h * aspect);
                        w = Math.Max(w, minW);
                        if (edge == WMSZ_BOTTOM) rc.Right = rc.Left + w;
                        else rc.Left = rc.Right - w;
                        break;
                    }
                default:
                    {
                        w = (int)Math.Round(h * aspect);
                        w = Math.Max(w, minW);
                        h = (int)Math.Round(w / aspect);
                        if (edge == WMSZ_TOPLEFT) { rc.Left = rc.Right - w; rc.Top = rc.Bottom - h; }
                        else if (edge == WMSZ_TOPRIGHT) { rc.Right = rc.Left + w; rc.Top = rc.Bottom - h; }
                        else if (edge == WMSZ_BOTTOMLEFT) { rc.Left = rc.Right - w; rc.Bottom = rc.Top + h; }
                        else { rc.Right = rc.Left + w; rc.Bottom = rc.Top + h; }
                        break;
                    }
            }
        }

        // ====== 補助（Invalidate領域など） ======
        private Rectangle GetHudInvalidateRect()
        {
            if (_hudRect.IsEmpty) return Rectangle.Empty;
            int d = _hudRect.Width;
            float penW = Math.Max(1f, d * 0.012f);
            int pad = (int)Math.Ceiling(penW * 0.5f) + 2;
            var r = Rectangle.Inflate(_hudRect, pad, pad);
            r.Intersect(this.ClientRectangle);
            return r;
        }
        private CaptureExclusionState ReadPrivacyState()
        {
            return CaptureExclusionPolicy.Query(() =>
            {
                if (!IsHandleCreated || !GetWindowDisplayAffinity(Handle, out uint affinity)) return null;
                return affinity;
            });
        }

        private void RefreshPrivacyMenuState()
        {
            _privacyState = ReadPrivacyState();
            UpdatePrivacyMenuState();
        }

        private void UpdatePrivacyMenuState()
        {
            if (_miPrivacy != null)
            {
                _miPrivacy.CheckState = _privacyState == CaptureExclusionState.Excluded
                    ? CheckState.Checked : _privacyState == CaptureExclusionState.Included
                        ? CheckState.Unchecked : CheckState.Indeterminate;
                _miPrivacy.ToolTipText = _privacyState == CaptureExclusionState.Unknown
                    ? SR.T("Privacy.Unknown", "Windows capture exclusion could not be verified.")
                    : SR.T("Desc.HideFromCapture", "Requests Windows screen-capture exclusion. Not guaranteed for every capture method.");
            }
            if (_backend is GdiCaptureBackend gdi)
                gdi.ExcludeWindow = _privacyState == CaptureExclusionState.Excluded ? Handle : IntPtr.Zero;
        }

        private bool ApplyCaptureExclusion(bool exclude)
        {
            bool success = CaptureExclusionPolicy.Apply(exclude,
                mode => IsHandleCreated && SetWindowDisplayAffinity(Handle, mode),
                ReadPrivacyState, out _privacyState);
            UpdatePrivacyMenuState();
            Invalidate(true);
            return success;
        }

        private bool PrepareCaptureExclusion()
        {
            if (_privacyFailure) return false;
            bool required = _privacyRequired;
            _tempExcludeUntilFirstFrame = !required;
            if (!ApplyCaptureExclusion(true) && required)
            {
                FailPrivacyClosed();
                return false;
            }
            return true;
        }

        private void CompleteTemporaryCaptureExclusion()
        {
            if (!_tempExcludeUntilFirstFrame || _privacyFailure) return;
            _tempExcludeUntilFirstFrame = false;
            if (!_privacyRequired &&
                !ApplyCaptureExclusion(false))
                NotifyPrivacyChangeFailed();
        }

        private bool EnsureRequiredCaptureExclusion()
        {
            if (_privacyFailure) return false;
            if (_privacyRequired && CaptureExclusionPolicy.MustStop(true, ReadPrivacyState()) &&
                !ApplyCaptureExclusion(true))
            {
                FailPrivacyClosed();
                return false;
            }
            return true;
        }

        private bool SetPrivacyCheckedOpacity(double opacity)
        {
            if (!EnsureRequiredCaptureExclusion()) return false;
            Opacity = opacity;
            if (!EnsureRequiredCaptureExclusion()) return false;
            RefreshPrivacyMenuState();
            return true;
        }

        private void NotifyPrivacyChangeFailed()
        {
            Log.Warn("Windows capture exclusion change could not be verified.", "LivePreview");
            try
            {
                MainApp?.NotifyIcon?.ShowBalloonTip(5000, "Kiritori",
                    SR.T("Privacy.ChangeFailed", "Could not change or save screen-capture exclusion."), ToolTipIcon.Warning);
            }
            catch { }
        }

        private void FailPrivacyClosed()
        {
            if (_privacyFailure) return;
            _privacyFailure = true;
            _deferReveal = false;
            _tempExcludeUntilFirstFrame = false;
            // A failed setter must never prevent scheduling the close.
            try { _revealGuard?.Stop(); } catch { }
            try { Opacity = 0; } catch (Exception ex)
            {
                Log.Warn("Unable to change failed preview opacity: " + ex.Message, "LivePreview");
                try { Hide(); } catch { }
            }
            // Freeze existing accepted recording work without admitting new
            // source frames. The volatile failure gate also covers producers,
            // delayed samples and asynchronous start continuations.
            try { _mp4StartCts?.Cancel(); } catch (Exception ex) { Log.Warn("Cancel MP4 start: " + ex.Message, "LivePreview"); }
            try { CancelPendingGifStart(); } catch (Exception ex) { Log.Warn("Cancel GIF start: " + ex.Message, "LivePreview"); }
            try { StopRecording(); } catch (Exception ex) { Log.Warn("Stop MP4: " + ex.Message, "LivePreview"); }
            try { CloseGifRecording(); } catch (Exception ex) { Log.Warn("Stop GIF: " + ex.Message, "LivePreview"); }
            Log.Warn("Required Windows capture exclusion could not be verified; closing hidden preview.", "LivePreview");
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || Disposing) return;
                    try { Hide(); } finally { Close(); }
                    var result = MessageBox.Show(
                        SR.T("Privacy.RequiredFailed", "Windows screen-capture exclusion could not be verified. This preview will close to avoid further exposure. Turn off exclusion for future previews?"),
                        "Kiritori", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (result == DialogResult.Yes)
                    {
                        var settings = Properties.Settings.Default;
                        bool previous = settings.LivePreviewPrivacyMode;
                        settings.LivePreviewPrivacyMode = false;
                        try { settings.Save(); }
                        catch
                        {
                            settings.LivePreviewPrivacyMode = previous;
                            MessageBox.Show(SR.T("Privacy.ChangeFailed", "Could not change or save screen-capture exclusion."),
                                "Kiritori", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                }));
            }
            catch (InvalidOperationException) { }
        }

        private Rectangle GetHoverInvalidateRect()
        {
            return (_hoverAlpha > 0) ? this.ClientRectangle : Rectangle.Empty;
        }
        // ===== Win32 =====
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
        const int GWL_EXSTYLE = -20;

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool AdjustWindowRectEx(ref RECT lpRect, int dwStyle, bool bMenu, int dwExStyle);

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool AdjustWindowRectExForDpi(ref RECT lpRect, int dwStyle, bool bMenu, int dwExStyle, uint dpi);

        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr hWndFrom, IntPtr hWndTo, ref RECT lpPoints, int cPoints);
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
        [DllImport("user32.dll", SetLastError = true)] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll", SetLastError = true)] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr hWnd, out uint pdwAffinity);

        private const uint WDA_NONE = 0x0;
        private const uint WDA_MONITOR = 0x1;   // 旧式
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;  // 推奨（Win10 2004+）
        const uint RDW_INVALIDATE = 0x0001, RDW_UPDATENOW = 0x0100, RDW_FRAME = 0x0400, RDW_ALLCHILDREN = 0x0080;

        private struct NcInsets { public int Left, Top, Right, Bottom; }

        private NcInsets GetNcInsets()
        {
            RECT wrc; GetWindowRect(this.Handle, out wrc);
            RECT crc; GetClientRect(this.Handle, out crc);
            MapWindowPoints(this.Handle, IntPtr.Zero, ref crc, 2);

            return new NcInsets
            {
                Left = crc.Left - wrc.Left,
                Top = crc.Top - wrc.Top,
                Right = wrc.Right - crc.Right,
                Bottom = wrc.Bottom - crc.Bottom
            };
        }

        private static bool TryAdjustWindowRectForDpi(ref RECT rc, int style, int exstyle, uint dpi)
        {
            try { return AdjustWindowRectExForDpi(ref rc, style, false, exstyle, dpi); }
            catch { return false; }
        }

        private void ResizeToKeepClient(Size client) => ResizeToKeepClientCore(client, true);

        // Zoom changes only client geometry. Do not reapply nonclient style
        // or issue the +1/-1 shadow redraw workaround on every key press.
        private void ResizeToKeepClientForZoom(Size client) => ResizeToKeepClientCore(client, false);

        private void ResizeToKeepClientCore(Size client, bool refreshNonClient)
        {
            if (!IsHandleCreated) return;
            var h = this.Handle;
            if (!refreshNonClient && GetClientRect(h, out RECT existing) &&
                existing.Right - existing.Left == client.Width && existing.Bottom - existing.Top == client.Height)
                return;
            uint resizeFlags = SWP_NOZORDER | SWP_NOACTIVATE |
                (refreshNonClient ? SWP_FRAMECHANGED : SWP_NOMOVE);

            Log.Debug($"ResizeToKeepClient: reqClient={client.Width}x{client.Height}, CaptionHidden={_captionHidden}, DeviceDpi={this.DeviceDpi}", "LivePreview");

            int style = GetWindowLong(h, GWL_STYLE);
            int exstyle = GetWindowLong(h, GWL_EXSTYLE);

            int newW, newH;

            if (_captionHidden)
            {
                newW = client.Width;
                newH = client.Height;

                SetWindowPos(h, IntPtr.Zero, this.Left, this.Top,
                            newW, newH,
                            resizeFlags);

                if (refreshNonClient) ForceRefreshNonClient();

                var insH = GetNcInsets();
                Log.Debug($"ResizeToKeepClient(hidden): applied outer={newW}x{newH}, Insets {InsetsStr(insH)}", "LivePreview");
                if (GetClientRect(h, out RECT crcH))
                {
                    Log.Debug($"ResizeToKeepClient(hidden): realClient={crcH.Right - crcH.Left}x{crcH.Bottom - crcH.Top}", "LivePreview");
                }
                return;
            }

            // ① 現在の実測インセットで一度サイズを当てる
            var ins = GetNcInsets();
            newW = client.Width + ins.Left + ins.Right;
            newH = client.Height + ins.Top + ins.Bottom;

            Log.Debug($"ResizeToKeepClient: current Insets {InsetsStr(ins)} => target outer={newW}x{newH} (style=0x{style:X8}, ex=0x{exstyle:X8})", "LivePreview");

            SetWindowPos(h, IntPtr.Zero, this.Left, this.Top, newW, newH,
                        resizeFlags);

            // ② 実測クライアントと要求との差を見て微調整
            if (GetClientRect(h, out RECT crc))
            {
                int curW = crc.Right - crc.Left;
                int curH = crc.Bottom - crc.Top;
                int dW = client.Width - curW;
                int dH = client.Height - curH;

                Log.Debug($"ResizeToKeepClient: after1 realClient={curW}x{curH} -> delta dW={dW}, dH={dH}", "LivePreview");

                if (dW != 0 || dH != 0)
                {
                    SetWindowPos(h, IntPtr.Zero, this.Left, this.Top,
                                newW + dW, newH + dH,
                                resizeFlags);
                }
            }

            if (refreshNonClient) ForceRefreshNonClient();

            // ③ 最終状態を記録
            var ins2 = GetNcInsets();
            Log.Debug($"ResizeToKeepClient: final Insets {InsetsStr(ins2)}", "LivePreview");
            if (GetClientRect(h, out RECT crc2))
            {
                Log.Debug($"ResizeToKeepClient: final realClient={crc2.Right - crc2.Left}x{crc2.Bottom - crc2.Top}, Bounds={RectStr(new Rectangle(this.Left, this.Top, this.Width, this.Height))}", "LivePreview");
            }
        }
        private FfmpegPipeRecorder _rec;
        private CancellationTokenSource _mp4StartCts;
        private int _mp4UiGeneration;
        private static readonly object _recStopSync = new object();
        private static readonly List<Task> _recStopTasks = new List<Task>();
        private static int _mp4SaveSequence;
        private static int _gifSaveSequence;
        private static string ResolveLivePreviewBaseFolderOrNull()
        {
            string folder = null;
            try { folder = Properties.Settings.Default.LivePreviewSaveFolder; } catch { }
            if (string.IsNullOrWhiteSpace(folder)) return null;

            try
            {
                folder = Environment.ExpandEnvironmentVariables(folder);
                Directory.CreateDirectory(folder);
                return folder;
            }
            catch
            {
                return null; // 作れなければ未指定扱い（従来の経路へフォールバック）
            }
        }
        private static string ResolveLivePreviewSavePath(string ext /*例: ".gif" ".mp4"*/)
        {
            var baseFolder = ResolveLivePreviewBaseFolderOrNull();
            if (string.IsNullOrEmpty(baseFolder))
            {
                baseFolder = Path.Combine(Path.GetTempPath(), "Kiritori");
            };
            Log.Debug($"ResolveLivePreviewSavePath: baseFolder='{baseFolder}' ext='{ext}'", "LivePreview");
            var file = string.Equals(ext, ".mp4", StringComparison.OrdinalIgnoreCase)
                ? $"Kiritori_{DateTime.Now:yyyyMMdd_HHmmssfff}_{Interlocked.Increment(ref _mp4SaveSequence):D4}{ext}"
                : string.Equals(ext, ".gif", StringComparison.OrdinalIgnoreCase)
                    ? $"Kiritori_{DateTime.Now:yyyyMMdd_HHmmssfff}_{Interlocked.Increment(ref _gifSaveSequence):D4}{ext}"
                    : $"Kiritori_{DateTime.Now:yyyyMMdd_HHmmss}{ext}";
            return EnsureUniquePath(Path.Combine(baseFolder, file));
        }
        private static string EnsureUniquePath(string path)
        {
            if (!File.Exists(path)) return path;
            string dir = Path.GetDirectoryName(path) ?? "";
            string name = Path.GetFileNameWithoutExtension(path);
            string ext = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                var p2 = Path.Combine(dir, $"{name}_{i}{ext}");
                if (!File.Exists(p2)) return p2;
            }
            return Path.Combine(dir, $"{name}_{DateTime.Now:HHmmssfff}{ext}");
        }

        private bool CanContinueMp4Start(CancellationTokenSource request) =>
            !Services.Updates.ManagedUpdateGate.Shared.IsActive && !_privacyFailure && !_sourceChanged && ReferenceEquals(_mp4StartCts, request) && !request.IsCancellationRequested &&
            Interlocked.CompareExchange(ref _closing, 0, 0) == 0 && !IsDisposed && _miRecording?.Checked == true;

        private async Task<bool> TryStartRecordingMp4Async(CancellationTokenSource request)
        {
            var ct = request.Token;
            var resolution = await Task.Run(() =>
            {
                var exe = FfmpegLocator.Resolve(false, null, ct);
                var canInstall = exe == null && !ExtensionsManager.IsExplicitlyDisabled("ffmpeg") &&
                    (!ExtensionsManager.IsInstalled("ffmpeg") || ExtensionsManager.RequiresSecurityUpgrade("ffmpeg"));
                return Tuple.Create(exe, canInstall);
            }, ct);
            if (!CanContinueMp4Start(request)) return false;
            string ffmpegPath = resolution.Item1;
            if (ffmpegPath == null && resolution.Item2)
            {
                // Confirmation and its modal progress UI belong to the WinForms thread.
                if (ExtensionsAuto.TryEnsure("ffmpeg", this, prompt: true, throwOnDecline: true))
                    ffmpegPath = await Task.Run(() => FfmpegLocator.Resolve(false, null, ct), ct);
            }
            if (!CanContinueMp4Start(request)) return false;
            if (string.IsNullOrWhiteSpace(ffmpegPath)) throw new FileNotFoundException("FFmpeg could not be verified.");
            if (!await PrepareRecordingFrameAsync(ct))
                throw new InvalidOperationException(SR.T("Overlay.RecordingNoCurrentFrame", "No current capture frame. Try again."));
            if (!CanContinueMp4Start(request)) return false;
            StartRecordingMp4(ResolveLivePreviewSavePath(".mp4"), ffmpegPath);
            return true;
        }

        private void StartRecordingMp4(string path, string ffmpegPath)
        {
            Size frameSize;
            lock (_frameSync)
                frameSize = _latest?.Size ?? Size.Empty;

            if (frameSize.IsEmpty)
            {
                frameSize = PhysicalCaptureRect.Size;
            }

            // An unlimited capture rate still needs a fixed rate for MP4.
            int fps = MaxFps > 0 ? MaxFps : 30;
            Log.Debug($"StartRecordingMp4 path='{path}' size={frameSize.Width}x{frameSize.Height} fps={fps}", "LivePreview");
            if (string.IsNullOrWhiteSpace(ffmpegPath))
                throw new FileNotFoundException("ffmpeg.exe not found.");

            var old = Interlocked.Exchange(ref _rec, null);
            if (old != null) StopRecorderInBackground(old, openWhenDone: false);
            ClearMp4Trailing();

            var recorder = new FfmpegPipeRecorder(
                new FfmpegPipeOptions
                {
                    OutputPath = path,
                    AllowAlternateOutputPath = true,
                    Width = frameSize.Width,
                    Height = frameSize.Height,
                    Fps = fps,
                    Kind = OutputKind.Mp4,
                    FfmpegPath = ffmpegPath,
                });
            try
            {
                recorder.Faulted += HandleRecorderFault;
                recorder.Start();
                // Seed a source-verified current frame, including a static
                // desktop whose WGC backend might not emit immediately.
                using (var seed = CloneCurrentFrame())
                {
                    if (seed == null) throw new InvalidOperationException("No current frame to record.");
                    recorder.UpdateLatestFrame(seed);
                }
                _mp4InputDeadline.Reset();
                Interlocked.Exchange(ref _rec, recorder);
                ApplyEffectiveBackendFps();
            }
            catch
            {
                recorder.Dispose();
                throw;
            }
        }

        private void HandleRecorderFault(FfmpegPipeRecorder recorder)
        {
            // FFmpeg can terminate between frames. Restore the menu/badge on the UI thread,
            // but a late failure from an older recorder must not stop a newer session.
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (!ReferenceEquals(Interlocked.CompareExchange(ref _rec, null, recorder), recorder)) return;
                    StopRecorderInBackground(recorder, openWhenDone: false);
                    ClearMp4Trailing();
                    if (_miRecording?.Checked == true) _miRecording.Checked = false;
                    RefreshLiveBadgeState();
                    ShowOverlay(SR.T("Overlay.RecordingFailed", "REC FAILED"));
                }));
            }
            catch (InvalidOperationException) { /* window is closing; shutdown owns the active recorder */ }
        }

        private void StopRecording()
        {
            var rec = Interlocked.Exchange(ref _rec, null);
            if (rec != null) StopRecorderInBackground(rec, openWhenDone: true);
            ClearMp4Trailing();
            ApplyEffectiveBackendFps();
        }

        private void StopRecorderInBackground(FfmpegPipeRecorder rec, bool openWhenDone)
        {
            if (rec == null) return;
            string outPath = null;
            var generation = Volatile.Read(ref _mp4UiGeneration);

            // Freeze the recording clock at the user action, not at eventual ThreadPool dispatch.
            Task frozenStop;
            try { frozenStop = rec.StopAsync(rec.GracefulExitTimeoutMs); }
            catch (Exception ex) { frozenStop = Task.FromException(ex); }
            Task stopTask = null;
            stopTask = Task.Run(async () =>
            {
                bool saved = false;
                bool recovered = false;
                try
                {
                    await frozenStop.ConfigureAwait(false);
                    outPath = rec.PublishedOutputPath;
                    saved = !string.IsNullOrEmpty(outPath) && File.Exists(outPath);
                }
                catch (Exception ex)
                {
                    Log.Error("Stop recorder EX: " + ex.Message, "LivePreview");
                    outPath = rec.RecoveryOutputPath;
                    recovered = !string.IsNullOrEmpty(outPath) && File.Exists(outPath);
                    saved = recovered;
                }
                finally
                {
                    try { rec.Dispose(); } catch { }
                }

                NotifyMp4SaveComplete(outPath, saved, recovered, openWhenDone, generation);
            });

            lock (_recStopSync)
            {
                _recStopTasks.Add(stopTask);
            }
            stopTask.ContinueWith(t =>
            {
                lock (_recStopSync)
                {
                    _recStopTasks.Remove(stopTask);
                }
            }, TaskScheduler.Default);
        }

        private void NotifyMp4SaveComplete(string path, bool saved, bool recovered, bool revealFile, int generation)
        {
            bool failed = !saved;
            if (failed) Interlocked.Increment(ref _unreportedRecordingFailures);
            if (recovered) lock (_recStopSync) _unreportedRecoveredMp4Paths.Add(path);
            string message = recovered ? SR.T("Overlay.RecordingRecovered", "RECOVERED RECORDING")
                : saved ? SR.T("Overlay.RecordingSaved", "REC SAVED")
                : SR.T("Overlay.RecordingFailed", "REC FAILED");
            Action tray = () =>
            {
                try
                {
                    var main = MainApp;
                    if (main != null && !main.IsDisposed && !main.Disposing && main.NotifyIcon != null)
                    {
                        main.NotifyIcon.ShowBalloonTip(4000, "Kiritori",
                            saved ? message + Environment.NewLine + path : message,
                            failed ? ToolTipIcon.Error : recovered ? ToolTipIcon.Warning : ToolTipIcon.Info);
                        if (failed) Interlocked.Decrement(ref _unreportedRecordingFailures);
                        if (recovered) lock (_recStopSync) _unreportedRecoveredMp4Paths.Remove(path);
                    }
                }
                catch (Exception ex) { Log.Warn("MP4 tray notification: " + ex.Message, "LivePreview"); }
            };
            try
            {
                if (revealFile && IsHandleCreated && !IsDisposed && Volatile.Read(ref _closing) == 0)
                {
                    BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            if (Volatile.Read(ref _closing) != 0 || IsDisposed || Disposing ||
                                generation != Volatile.Read(ref _mp4UiGeneration))
                            {
                                tray();
                                return;
                            }
                            ShowOverlay(message);
                            if (failed) Interlocked.Decrement(ref _unreportedRecordingFailures);
                            if (saved && File.Exists(path))
                            {
                                Process.Start("explorer.exe", $"/select,\"{path}\"");
                                if (recovered) lock (_recStopSync) _unreportedRecoveredMp4Paths.Remove(path);
                            }
                        }
                        catch (Exception ex) { Log.Debug("MP4 completion notification: " + ex.Message, "LivePreview"); }
                    }));
                    return;
                }
                var owner = MainApp;
                if (owner != null && owner.IsHandleCreated && !owner.IsDisposed && !owner.Disposing)
                    owner.BeginInvoke(tray);
            }
            catch (Exception ex) { Log.Debug("MP4 completion notification failed: " + ex.Message, "LivePreview"); }
        }

        private static readonly List<CancellationTokenSource> _gifStopCancellations = new List<CancellationTokenSource>();
        private static int _unreportedRecordingFailures;
        private static readonly HashSet<string> _unreportedRecoveredMp4Paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal static string[] ConsumeUnreportedRecoveredMp4Paths()
        {
            lock (_recStopSync)
            {
                var paths = new List<string>(_unreportedRecoveredMp4Paths).ToArray();
                _unreportedRecoveredMp4Paths.Clear();
                return paths;
            }
        }

        // UI-thread check, including pending starts and closed preview windows
        // whose GIF/MP4 finalization is represented by a background task.
        internal static bool HasManagedUpdateRecordingWork()
        {
            lock (_recStopSync)
                foreach (var task in _recStopTasks)
                    if (task != null && !task.IsCompleted) return true;
            foreach (Form form in Application.OpenForms)
                if (form is LivePreviewWindow preview && !preview.IsDisposed &&
                    (preview.IsRecordingActive() || preview.IsGifStopInProgress() ||
                     preview._mp4StartCts != null || preview._gifStartCts != null)) return true;
            return false;
        }

        internal static bool WaitForAllRecorderStopsOnExit(int timeoutMs)
        {
            Task[] pending;
            lock (_recStopSync)
            {
                var list = new List<Task>();
                foreach (var task in _recStopTasks)
                {
                    if (task != null && !task.IsCompleted) list.Add(task);
                }
                pending = list.ToArray();
            }

            if (pending.Length == 0) return true;

            try
            {
                if (Task.WaitAll(pending, Math.Max(0, timeoutMs))) return true;
                Log.Warn("Recording finalization is still pending.", "LivePreview");
                return false;
            }
            catch (AggregateException ex)
            {
                Log.Warn("Recorder stop wait: " + ex.GetBaseException().Message, "LivePreview");
                foreach (var task in pending)
                    if (!task.IsCompleted) return false;
                return true;
            }
        }

        // Called only after the user explicitly chooses to abandon unfinished
        // recordings at application exit. Do not terminate accepted background
        // work merely because a bounded wait expired.
        internal static void CancelPendingGifFinalizations()
        {
            CancellationTokenSource[] pending;
            lock (_recStopSync) pending = _gifStopCancellations.ToArray();
            foreach (var cancellation in pending)
                try { cancellation.Cancel(); } catch (ObjectDisposedException) { }
        }

        internal static bool ConsumeUnreportedRecordingFailures()
            => Interlocked.Exchange(ref _unreportedRecordingFailures, 0) > 0;
        private void ShowGifStartNoticeIfNeeded()
        {
            if (_gifStartNoticeShownOnce) return;

            // FPS（オプションから／無ければ10）
            int fps = Math.Max(1, Properties.Settings.Default.GifMaxFps);
            bool opt = Properties.Settings.Default.GifOptimize;

            // 時間上限
            int maxSec = 0;
            try { maxSec = Math.Max(0, Properties.Settings.Default.GifMaxDurationSec); } catch { }

            // MaxWidth
            int? maxWidth = null;
            try
            {
                int value = Properties.Settings.Default.GifMaxWidth;
                if (value > 0) maxWidth = value;
            }
            catch { }

            // ---- 多言語文字列（英語をフォールバックに） ----
            string title = SR.T("GifNotice.Title", "About GIF recording");
            string header = SR.T("GifNotice.Header", "Animated GIF recording has the following limitations:");
            string fpsFmt = SR.T("GifNotice.Line.Fps", "• Frame rate: up to {0} fps (time-based downsampling)");
            string sizeGen = SR.T("GifNotice.Line.SizeGeneric",
                                    "• Size optimization: limits the longer side");
            string sizeFmt = SR.T("GifNotice.Line.SizeWithWidth",
                                    "• Size optimization: longer side limited to {0}px");
            string limOn = SR.T("GifNotice.Line.LimitOn",
                                    "• Time limit: auto-stop after {0} seconds");
            string limOff = SR.T("GifNotice.Line.LimitOff",
                                    "• Time limit: none (safety limits still apply)");
            string footer = SR.T("GifNotice.Footer",
                                    "Adjust these under Recording & GIF > GIF creation.");
            string optLine = opt
                ? SR.T("GifNotice.Line.OptimizeOn",  "• Size optimization: enabled (limits the longer side)")
                : SR.T("GifNotice.Line.OptimizeOff", "• Size optimization: disabled (GIF color reduction still applies)");

            // ---- メッセージ組み立て ----
            var sb = new StringBuilder();
            sb.AppendLine(header).AppendLine();
            sb.AppendLine(string.Format(fpsFmt, fps));
            sb.AppendLine(optLine).AppendLine();
            if (opt) sb.AppendLine(maxWidth.HasValue ? string.Format(sizeFmt, maxWidth.Value) : sizeGen);
            sb.AppendLine(maxSec > 0 ? string.Format(limOn, maxSec) : limOff);
            sb.AppendLine().AppendLine(footer);

            MessageBox.Show(this, sb.ToString(), title, MessageBoxButtons.OK, MessageBoxIcon.Information);

            _gifStartNoticeShownOnce = true;
        }

        private bool IsGifStopInProgress()
        {
            return Interlocked.CompareExchange(ref _gifStopGate, 0, 0) != 0;
        }

        private void CloseGifRecording()
        {
            CancelPendingGifStart();
            // Closing an active live window has the same recording semantics
            // as MP4: save accepted frames. A previous explicit Stop already
            // detached the queue and owns its finalization.
            lock (_gifSync)
                if (_gifQueue == null) return;
            Interlocked.Exchange(ref _gifStopGate, 1);
            StopGifRecordAndSaveCore(null, notifyPreview: false);
        }

        private void DrainGifQueue(BlockingCollection<(Bitmap bmp, int deltaCs)> queue)
        {
            if (queue == null) return;
            long drainedBytes = 0;
            try
            {
                while (queue.TryTake(out var item))
                {
                    if (item.bmp != null)
                    {
                        drainedBytes += (long)item.bmp.Width * item.bmp.Height * 4L;
                        try { item.bmp.Dispose(); } catch { }
                    }
                }
            }
            catch (ObjectDisposedException) { }
            lock (_gifSync)
                _gifQueuedBytes = Math.Max(0, _gifQueuedBytes - drainedBytes);
        }

        private bool StartGifRecord()
        {
            if (_sourceChanged || IsDisposed || Disposing || IsGifStopInProgress() ||
                Volatile.Read(ref _closing) != 0) return false;

            ShowGifStartNoticeIfNeeded();

            int setFps = 10;
            try { setFps = Math.Max(1, Math.Min(30, Properties.Settings.Default.GifMaxFps)); } catch {}
            bool useOpt = true;
            try { useOpt = Properties.Settings.Default.GifOptimize; } catch {}
            int setWidth = 0;
            try { setWidth = Math.Max(0, Properties.Settings.Default.GifMaxWidth); } catch {}

            var opt = new GifRecordOptions
            {
                GifFps = setFps,
                UseOptimization = useOpt,
                MaxWidth = setWidth,
            };
            var queue = new BlockingCollection<(Bitmap, int)>(boundedCapacity: GifQueueCapacity);

            var worker = new Thread(() => GifWorkerLoop(queue, opt))
            { IsBackground = true, Name = "GifWorker" };

            BlockingCollection<(Bitmap, int)> oldQueue;
            Bitmap seed = CloneCurrentFrame();
            long seedBytes = seed == null ? 0 : (long)seed.Width * seed.Height * 4;
            if (seed == null || seedBytes > GifMaxBufferedBytes)
            {
                seed?.Dispose();
                queue.Dispose();
                return false;
            }
            lock (_gifSync)
            {
                if (_sourceChanged || Volatile.Read(ref _closing) != 0 || _gifFinalizationActive ||
                    _gifFrames != null || _gifDelaysCs != null || _selectedSourceIdentity == null || !_selectedSourceIdentity.Matches(PhysicalCaptureRect))
                {
                    seed.Dispose();
                    queue.Dispose();
                    return false;
                }

                ClearGifTrailingLocked(disposeTimer: true);
                _gifObservedGeneration = -1;
                _gifObservedSequence = 0;
                _gifInputDeadline.Reset();
                _gifAutoStopPosted = false;
                Interlocked.Increment(ref _gifUiGeneration);
                _gifClock.Restart();
                _gifLastMs = 0;
                _gifOpt = opt;
                _gifFrames = new List<Bitmap>();
                _gifDelaysCs = new List<int>();
                _gifPendingDelayCs = 0;
                _gifBufferedBytes = 0;
                _gifQueuedBytes = seedBytes;
                _gifTick.Reset();

                oldQueue = _gifQueue;
                _gifQueue = queue;
                _gifWorkerThread = worker;
                queue.Add((seed, 0));
                try { worker.Start(); }
                catch
                {
                    _gifClock.Stop();
                    _gifLastMs = -1;
                    _gifQueue = null;
                    _gifWorkerThread = null;
                    _gifFrames = null;
                    _gifDelaysCs = null;
                    _gifBufferedBytes = 0;
                    _gifQueuedBytes = 0;
                    while (queue.TryTake(out var abandoned)) abandoned.Item1?.Dispose();
                    queue.Dispose();
                    throw;
                }
            }

            if (oldQueue != null)
            {
                try { if (!oldQueue.IsAddingCompleted) oldQueue.CompleteAdding(); } catch { }
                try { oldQueue.Dispose(); } catch { }
            }

            // 再入防止ゲート＆タイマー初期化
            _gifLimitTimer?.Stop();
            _gifLimitTimer?.Dispose();
            _gifLimitTimer = null;

            int maxSec = Math.Max(0, Properties.Settings.Default.GifMaxDurationSec);
            if (maxSec > 0)
            {
                _gifLimitTimer = new System.Windows.Forms.Timer { Interval = maxSec * 1000 };
                _gifLimitTimer.Tick += (s, e) =>
                {
                    _gifLimitTimer.Stop();
                    if (_miRecordingGif != null && _miRecordingGif.Checked)
                        _miRecordingGif.Checked = false; // ★停止はこの一本だけ
                };
                _gifLimitTimer.Start();
            }

            ApplyEffectiveBackendFps();
            return true;
        }
        private void StopGifRecordAndSave(string path)
            => StopGifRecordAndSaveCore(path, notifyPreview: true);

        private void StopGifRecordAndSaveCore(string path, bool notifyPreview)
        {
            BlockingCollection<(Bitmap bmp, int deltaCs)> q;
            Thread wt;
            lock (_gifSync)
            {
                q = _gifQueue;
                if (q == null)
                {
                    // No new work: a Stop already owns the detached session.
                    // Do not reset the gate of that still-running save.
                    if (!_gifFinalizationActive) Interlocked.Exchange(ref _gifStopGate, 0);
                    return;
                }
                _gifFinalizationActive = true;
                long stopMs = _gifClock.ElapsedMilliseconds;
                FlushGifTrailingAtStopLocked(q, stopMs);
                _gifQueue = null;
                if (_gifLastMs >= 0)
                    _gifPendingDelayCs = AddGifDelay(_gifPendingDelayCs,
                        GifElapsedCs(_gifLastMs, stopMs));
                _gifClock.Stop();
                _gifLastMs = -1;
                wt = _gifWorkerThread; _gifWorkerThread = null;
                if (q != null && !q.IsAddingCompleted)
                {
                    try { q.CompleteAdding(); } catch { }
                }
            }

            // Register the *entire* save, including delayed consumer join and
            // publication, under the same lock as the exit snapshot. Capture
            // the cancellation token before the task can finish and dispose it.
            var cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            Task finalization;
            lock (_recStopSync)
            {
                finalization = Task.Run(() => FinishGifRecordAndSave(q, wt, path, token));
                _recStopTasks.Add(finalization);
                _gifStopCancellations.Add(cancellation);
            }
            finalization.ContinueWith(t =>
            {
                if (t.IsFaulted) Log.Warn("GIF finalization task: " + t.Exception.GetBaseException().Message, "LivePreview");
                lock (_recStopSync)
                {
                    _recStopTasks.Remove(finalization);
                    _gifStopCancellations.Remove(cancellation);
                }
                cancellation.Dispose();
            }, TaskScheduler.Default);

            if (notifyPreview && Volatile.Read(ref _closing) == 0)
            {
                // The finalization is already owned even if an unrelated
                // rate/overlay update fails during window teardown.
                try
                {
                    ApplyEffectiveBackendFps();
                    ShowOverlay(SR.T("Overlay.SavingGif", "SAVING GIF"));
                }
                catch (Exception ex) { Log.Warn("GIF stop UI: " + ex.Message, "LivePreview"); }
            }
        }

        private void FinishGifRecordAndSave(BlockingCollection<(Bitmap bmp, int deltaCs)> q, Thread wt, string path,
            CancellationToken cancellationToken)
        {
            string savedPath = null;
            Exception saveError = null;
            bool noFrames = false;

            List<Bitmap> frames; List<int> delays; int pendingCs;

            try
            {
                // Keep the queue/retained bitmaps alive until the sole consumer
                // exits. Never run delayed continuation work outside the registry.
                if (wt != null && wt.IsAlive && !wt.Join(30000))
                {
                    Log.Warn("GIF worker is still running; finalization remains pending", "LivePreview");
                    wt.Join();
                }
                DrainGifQueue(q);
                q?.Dispose();

                lock (_gifSync)
                {
                    if (_gifFrames == null || _gifDelaysCs == null || _gifFrames.Count == 0)
                    {
                        if (_gifFrames != null)
                            foreach (var frame in _gifFrames) { try { frame.Dispose(); } catch { } }
                        _gifFrames = null;
                        _gifDelaysCs = null;
                        _gifPendingDelayCs = 0;
                        _gifBufferedBytes = 0;
                        _gifTick?.Reset();
                        _gifQueuedBytes = 0;
                        noFrames = true;
                        return;
                    }

                    frames = _gifFrames;      _gifFrames = null;
                    delays = _gifDelaysCs;    _gifDelaysCs = null;

                    pendingCs = _gifPendingDelayCs; _gifPendingDelayCs = 0;
                    _gifBufferedBytes = 0;
                    _gifTick?.Reset();
                }

                try
                {
                    // 最後の遅延をローカル配列に反映
                    cancellationToken.ThrowIfCancellationRequested();
                    FinalizeGifTimeline(delays, pendingCs);

                    // パス未指定なら必ず解決（設定→既存→フォールバック）
                    if (string.IsNullOrWhiteSpace(path))
                        path = ResolveLivePreviewSavePath(".gif"); // 必ず非nullを返す実装に

                    Log.Info("[LivePreview] Saving GIF to: " + path, "LivePreview"); // ★ここだけで出す

                    savedPath = GifWriter.SaveAnimatedGifUnique(frames, delays, path, true, cancellationToken);
                    Log.Info($"[LivePreview] GIF saved: {savedPath}", "LivePreview");
                }
                finally
                {
                    for (int i = 0; i < frames.Count; i++) { try { frames[i].Dispose(); } catch {} }
                }
            }
            catch (Exception ex)
            {
                saveError = ex;
                Log.Error("Failed to save GIF: " + ex, "LivePreview");
            }
            finally
            {
                NotifyGifSaveComplete(savedPath, saveError, noFrames);
            }
        }

        private void NotifyGifSaveComplete(string path, Exception error, bool noFrames)
        {
            int generation = Volatile.Read(ref _gifUiGeneration);
            // Complete data ownership independently of whether a closing
            // form can receive a queued UI notification.
            lock (_gifSync)
            {
                _gifFinalizationActive = false;
                Interlocked.Exchange(ref _gifStopGate, 0);
            }
            bool failed = error != null || noFrames;
            // Track unreported failures until an active UI actually displays
            // them. A queued callback may be lost when the message loop exits.
            if (failed) Interlocked.Increment(ref _unreportedRecordingFailures);
            string message = error != null
                ? SR.T("Overlay.GifSaveFailed", "GIF SAVE FAILED")
                : noFrames ? SR.T("Overlay.NoGifFrames", "NO GIF FRAMES")
                : SR.T("Overlay.GifSaved", "GIF SAVED");

            Action trayNotification = () =>
            {
                try
                {
                    var main = MainApp;
                    if (main != null && !main.IsDisposed && !main.Disposing && main.NotifyIcon != null)
                    {
                        main.NotifyIcon.ShowBalloonTip(4000, "Kiritori",
                            failed ? message : message + Environment.NewLine + path,
                            failed ? ToolTipIcon.Error : ToolTipIcon.Info);
                        if (failed) Interlocked.Decrement(ref _unreportedRecordingFailures);
                    }
                }
                catch (Exception ex) { Log.Warn("GIF tray notification: " + ex.Message, "LivePreview"); }
            };
            try
            {
                if (IsHandleCreated && !IsDisposed && Volatile.Read(ref _closing) == 0)
                {
                    BeginInvoke((Action)(() =>
                    {
                        try
                        {
                            if (Volatile.Read(ref _closing) != 0 || IsDisposed || Disposing ||
                                generation != Volatile.Read(ref _gifUiGeneration))
                            {
                                trayNotification();
                                return;
                            }
                            ShowOverlay(message);
                            RefreshLiveBadgeState();
                            if (failed) Interlocked.Decrement(ref _unreportedRecordingFailures);
                            if (!failed && !string.IsNullOrWhiteSpace(path) && File.Exists(path))
                                Process.Start("explorer.exe", $"/select,\"{path}\"");
                        }
                        catch (Exception ex) { Log.Debug("GIF completion notification: " + ex.Message, "LivePreview"); }
                    }));
                    return;
                }
                var owner = MainApp;
                if (owner != null && owner.IsHandleCreated && !owner.IsDisposed && !owner.Disposing)
                    owner.BeginInvoke(trayNotification);
            }
            catch (Exception ex) { Log.Debug("GIF completion notification failed: " + ex.Message, "LivePreview"); }
        }

        private bool TryAddGifFrameLocked(Bitmap frame, int delayCs, long reservedBytes, out bool capReached)
        {
            capReached = false;
            if (_gifFrames == null || _gifDelaysCs == null) return false;

            long frameBytes = (long)frame.Width * frame.Height * 4L;
            bool byteCapReached = frameBytes > GifMaxBufferedBytes - _gifBufferedBytes - (_gifQueuedBytes - reservedBytes);
            if (_gifFrames.Count >= GifMaxBufferedFrames || byteCapReached)
            {
                capReached = true;
                if (byteCapReached)
                    Log.Warn($"GIF memory cap reached at {_gifBufferedBytes / (1024 * 1024)} MB", "LivePreview");
                return false; // caller retains and disposes rejected bitmap
            }

            _gifFrames.Add(frame);
            _gifDelaysCs.Add(Math.Max(0, delayCs));
            _gifQueuedBytes = Math.Max(0, _gifQueuedBytes - reservedBytes);
            _gifBufferedBytes += frameBytes;
            capReached = _gifFrames.Count >= GifMaxBufferedFrames ||
                         _gifBufferedBytes + _gifQueuedBytes >= GifMaxBufferedBytes;
            return true;
        }

        private void GifWorkerLoop(BlockingCollection<(Bitmap bmp, int deltaCs)> queue, GifRecordOptions opt)
        {
            if (queue == null) return;
            // Producer is the sole FPS sampler. Each accepted item contributes
            // its elapsed time to the *previous* visible sample, never adds an
            // artificial 2cs to every frame, and duplicates add holds only.
            int leadingCs = 0;
            try
            {
                foreach (var item in queue.GetConsumingEnumerable())
                {
                    Bitmap raw = item.bmp;
                    Bitmap prepared = null;
                    long rawBytes = (long)raw.Width * raw.Height * 4L;
                    long reservedBytes = rawBytes;
                    bool queuedBytesReleased = false;
                    bool capReached = false;
                    int firstDelay = 0;
                    try
                    {
                        Bitmap previous = null;
                        lock (_gifSync)
                        {
                            if (_gifFrames != null && _gifDelaysCs != null && _gifFrames.Count > 0)
                            {
                                int last = _gifFrames.Count - 1;
                                previous = _gifFrames[last];
                                _gifDelaysCs[last] = AddGifDelay(_gifDelaysCs[last], item.deltaCs);
                            }
                            else
                            {
                                // If an initial sample failed to prepare, hold
                                // the first successful sample for elapsed time.
                                leadingCs = AddGifDelay(leadingCs, item.deltaCs);
                                firstDelay = leadingCs;
                            }
                        }

                        prepared = PrepareGifFrame(raw, opt);
                        if (!ReferenceEquals(prepared, raw))
                        {
                            raw.Dispose();
                            raw = null;
                            lock (_gifSync)
                            {
                                // The one temporary resize overlap is bounded by a raw
                                // plus its smaller output. Keep output reserved
                                // until transferred or disposed.
                                long outputBytes = (long)prepared.Width * prepared.Height * 4L;
                                _gifQueuedBytes = Math.Max(0, _gifQueuedBytes - (rawBytes - outputBytes));
                                reservedBytes = outputBytes;
                            }
                        }
                        // This worker alone mutates its session's recorded
                        // frames. Stop/close joins the worker before disposing
                        // them, so compare outside _gifSync without blocking
                        // the capture producer on a full pixel scan.
                        bool same = previous != null && GifFramesEqual(previous, prepared);
                        lock (_gifSync)
                        {
                            if (!same && TryAddGifFrameLocked(prepared, firstDelay, reservedBytes, out capReached))
                            {
                                queuedBytesReleased = true;
                                // Transfer the prepared bitmap (including the
                                // original enqueue clone when not resized),
                                // not another full-image clone.
                                if (ReferenceEquals(prepared, raw)) raw = null;
                                prepared = null;
                                leadingCs = 0;
                            }
                        }
                        if (capReached) TryAutoStopGifIfCapReached(queue);
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("GifWorker frame error: " + ex.Message, "LivePreview");
                    }
                    finally
                    {
                        if (ReferenceEquals(prepared, raw)) raw = null;
                        try { prepared?.Dispose(); } catch { }
                        try { raw?.Dispose(); } catch { }
                        if (!queuedBytesReleased)
                            lock (_gifSync)
                                _gifQueuedBytes = Math.Max(0, _gifQueuedBytes - reservedBytes);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("GifWorker loop error: " + ex.Message, "LivePreview");
            }
        }

        private static Bitmap PrepareGifFrame(Bitmap src, GifRecordOptions opt)
        {
            // Keep full screen colors until the GIF writer builds its exact
            // or adaptive palette. Resize first when requested; otherwise
            // transfer the producer's owned bitmap without a duplicate clone.
            if (opt != null && opt.UseOptimization && opt.MaxWidth > 0)
            {
                int w = src.Width, h = src.Height;
                int longSide = Math.Max(w, h);
                if (longSide > opt.MaxWidth)
                {
                    double scale = (double)opt.MaxWidth / longSide;
                    int nw = Math.Max(1, (int)Math.Round(w * scale));
                    int nh = Math.Max(1, (int)Math.Round(h * scale));
                    return ResizeBitmap(src, nw, nh);
                }
            }
            return src;
        }

        private static bool GifFramesEqual(Bitmap a, Bitmap b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Size != b.Size) return false;
            var rect = new Rectangle(Point.Empty, a.Size);
            var ad = a.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var bd = b.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    unsafe
                    {
                        for (int y = 0; y < rect.Height; y++)
                        {
                            var ar = (int*)((byte*)ad.Scan0 + y * ad.Stride);
                            var br = (int*)((byte*)bd.Scan0 + y * bd.Stride);
                            for (int x = 0; x < rect.Width; x++)
                                if (ar[x] != br[x]) return false;
                        }
                    }
                    return true;
                }
                finally { b.UnlockBits(bd); }
            }
            finally { a.UnlockBits(ad); }
        }

        private static Bitmap ResizeBitmap(Bitmap src, int width, int height)
        {
            var dst = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                using (var g = Graphics.FromImage(dst))
                using (var edges = new ImageAttributes())
                {
                    // Bicubic filters outside the source edge. Mirror edge
                    // pixels instead of introducing transparent fringes on
                    // opaque captures; preserve actual source alpha.
                    edges.SetWrapMode(WrapMode.TileFlipXY);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src, new Rectangle(0, 0, width, height),
                        0, 0, src.Width, src.Height, GraphicsUnit.Pixel, edges);
                }
                return dst;
            }
            catch { dst.Dispose(); throw; }
        }

        private void InitPaintCache()
        {
            _statFont              = UiFont.Create(9f);
            _pausedFont            = UiFont.Create(12f, FontStyle.Bold);
            _paintFontCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            _statFgBrush           = new SolidBrush(Color.White);
            _statPausedFgBrush     = new SolidBrush(Color.Yellow);
            _statShadowBrush       = new SolidBrush(Color.FromArgb(128, 0, 0, 0));
            _statPausedShadowBrush = new SolidBrush(Color.FromArgb(160, 0, 0, 0));
            _statBgBrush           = new SolidBrush(Color.FromArgb(130, 0, 0, 0));
        }

        private void EnsureLivePaintFonts()
        {
            // This is on the UI paint thread; avoid allocation on ordinary
            // frame updates and never revive disposed resources during close.
            if (Volatile.Read(ref _closing) != 0 || _statFont == null || _pausedFont == null || _overlayFont == null) return;
            string culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
            if (_paintFontCulture == culture) return;
            var oldOverlay = _overlayFont;
            var oldStats = _statFont;
            var oldPaused = _pausedFont;
            _overlayFont = UiFont.Create(10f);
            _statFont = UiFont.Create(9f);
            _pausedFont = UiFont.Create(12f, FontStyle.Bold);
            _paintFontCulture = culture;
            oldOverlay.Dispose();
            oldStats.Dispose();
            oldPaused.Dispose();
        }

        private void DisposePaintCache()
        {
            _statFont?.Dispose();              _statFont = null;
            _pausedFont?.Dispose();            _pausedFont = null;
            _statFgBrush?.Dispose();           _statFgBrush = null;
            _statPausedFgBrush?.Dispose();     _statPausedFgBrush = null;
            _statShadowBrush?.Dispose();       _statShadowBrush = null;
            _statPausedShadowBrush?.Dispose(); _statPausedShadowBrush = null;
            _statBgBrush?.Dispose();           _statBgBrush = null;
        }

        private static class NativeMethods
        {
            public const int SRCCOPY = 0x00CC0020;
            [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
            [DllImport("user32.dll")] public static extern IntPtr GetWindowDC(IntPtr hWnd);
            [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
            [DllImport("gdi32.dll", SetLastError = true)]
            public static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
                                            IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);
        }

    }
}
