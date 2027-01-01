using Kiritori.Properties;
using Kiritori.Helpers;
using Kiritori.Services.Logging;
using Kiritori.Services.Ocr;
using Kiritori.Services.History;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.IO;
using System.Drawing.Imaging;
using System.Globalization;
using System.Threading.Tasks;
using System.Threading;
using System.Diagnostics;
using System.Collections.Specialized;


namespace Kiritori
{
    public partial class MainApplication : Form
    {
        private const int WM_DPICHANGED = 0x02E0;
        private ScreenWindow s;
        private int _screenOpenGate = 0;
        private DateTime _managedUpdateNoticeAt;
        internal bool HasManagedUpdateCaptureWork
        {
            get
            {
                if (Volatile.Read(ref _screenOpenGate) != 0) return true;
                // The history index normally saves synchronously. If a prior
                // write failed, retry it before allowing an OS-owned restart.
                if (_historyDirty) SaveHistoryIfDirty();
                return _historyDirty;
            }
        }
        private readonly AppStartupOptions _opt;
        private static readonly string HistoryTempDir = Path.Combine(Path.GetTempPath(), "Kiritori", "History");
        private static readonly string HistoryIndexPath = Path.Combine(HistoryTempDir, "history.index.tsv");
        private const int IDX_COL_PATH      = 0;
        private const int IDX_COL_LOADEDAT  = 1;   // ticks(long)
        private const int IDX_COL_WIDTH     = 2;
        private const int IDX_COL_HEIGHT    = 3;
        private const int IDX_COL_METHOD    = 4;   // enum int
        private bool _allowShow = false;
        private readonly System.Windows.Forms.Timer _bootTimer;

        // Win32 P/Invoke と定数
        private const int WM_HOTKEY = 0x0312;
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int RegisterHotKey(IntPtr hWnd, int id, int fsModifiers, int vk);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int UnregisterHotKey(IntPtr hWnd, int id);

        // デバッグ用ID（他IDと被らない値に）
        private const int HOTKEY_ID_CAPTURE = 9001;
        private const int HOTKEY_ID_OCR = 9002;
        private const int HOTKEY_ID_LIVE = 9003;
        private const int HOTKEY_ID_FIXED = 9004;
        // Win32のMOD定数（既存MOD_KEYと同値だがintで扱う）
        private const int MOD_ALT = 0x0001;
        private const int MOD_CONTROL = 0x0002;
        private const int MOD_SHIFT = 0x0004;
        private const int MOD_WIN = 0x0008; // 使うなら
        private const int MOD_NOREPEAT = 0x4000; // チャタリング対策
        private bool _historyDirty = false;
        private int _committedHistoryLimit;
        private bool _historyLoaded;
        private List<string> _unresolvedHistoryIndexRows;
        internal bool HasProtectedHistory => GetHistoryEntriesSnapshot().Any(e => e.RetentionProtected);
        private int _historyStopping;
        private readonly CancellationTokenSource _historyShutdownCancellation = new CancellationTokenSource();
        private bool HistoryStopping => Volatile.Read(ref _historyStopping) != 0;
        private HistoryWorkQueue<HistoryEntry> _historyOcrQueue, _historyTrayThumbQueue;
        private HashSet<string> _pendingOwnedHistoryDeletes;
        internal int CommittedHistoryLimit => _committedHistoryLimit;

        internal MainApplication(AppStartupOptions opt = null)
        {
            _opt = opt ?? new AppStartupOptions();
            _committedHistoryLimit = Math.Max(0, Properties.Settings.Default.HistoryLimit);
            InitializeComponent();
            UiFont.Bind(this, 9f);
            UiFont.Bind(trayContextMenuStrip, 9f);
            notifyIcon1.Icon = Properties.Resources.AppIcon;
            this.Icon = Properties.Resources.AppIcon;
            // hotKey = new HotKey(MOD_KEY.CONTROL | MOD_KEY.SHIFT, Keys.D5);
            // hotKey.HotKeyPush += new EventHandler(hotKey_HotKeyPush);
            this.HandleCreated += (s2, e2) =>
            {
                try
                {
                    Log.Debug("HandleCreated: registering hotkeys", "Hotkey");
                    _lastCapSpec = _lastOcrSpec = _lastLiveSpec = _lastFixedSpec = null;
                    ReloadHotkeysFromSettings();
                }
                catch (Exception ex)
                {
                    Log.Debug($"Error on HandleCreated: {ex}", "Hotkey");
                }
            };

            Application.ApplicationExit += new EventHandler(Application_ApplicationExit);
            s = new ScreenWindow(this);
            this.AutoScaleMode = AutoScaleMode.Dpi;
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);

            ApplyTrayLocalization();
            SR.CultureChanged += () =>
            {
                UiFont.RefreshTree(this);
                UiFont.RefreshTree(trayContextMenuStrip);
                Localizer.Apply(this);
                ApplyTrayLocalization();
            };

            ApplyDpiToUi(GetDpiForWindowSafe(this.Handle));
            // MaybeShowPreferencesOnStartup();
            _bootTimer = new System.Windows.Forms.Timer { Interval = 10, Enabled = true };
            _bootTimer.Tick += async (_, __) =>
            {
                _bootTimer.Enabled = false;
                await EnsureStartupAsync();
                if (HistoryStopping || IsDisposed || Disposing) return;
                try
                {
                    Directory.CreateDirectory(HistoryTempDir);
                    EnsureHistoryLoaded();
                    HistoryBridge.RaiseChanged(this);
                }
                catch (Exception ex)
                {
                    Log.Debug($"History restore/prune error: {ex}", "History");
                }
                MaybeShowPreferencesOnStartup();
            };
            Properties.Settings.Default.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(Properties.Settings.Default.HotkeyCapture) ||
                    e.PropertyName == nameof(Properties.Settings.Default.HotkeyOcr) ||
                    e.PropertyName == nameof(Properties.Settings.Default.HotkeyLive) ||
                    e.PropertyName == nameof(Properties.Settings.Default.HotkeyCaptureFixed))
                {
                    Log.Info($"Settings changed: {e.PropertyName} → reload hotkeys", "Hotkey");
                    // UIスレッドに投げる
                    if (this.IsHandleCreated)
                        this.BeginInvoke((Action)ReloadHotkeysFromSettings);
                    else
                    {
                        void handler(object s2, EventArgs e2)
                        {
                            this.HandleCreated -= handler;
                            ReloadHotkeysFromSettings();
                        }
                        this.HandleCreated += handler;
                    }
                }
            };
            this.historyToolStripMenuItem.DropDownOpening += (_, __) => { if (EnsureHistoryLoaded()) { SaveHistoryIfDirty(); QueueTrayHistoryThumbnails(); } };
            this.historyToolStripMenuItem.DropDownClosed += (_, __) => _historyTrayThumbQueue?.ClearPending();
            HistoryBridge.SetProvider(() => GetHistoryEntriesSnapshot());
            HistoryBridge.HistoryChanged += (sender, args) =>
            {
                var pref = PrefForm.InstanceIfOpen;
                if (pref != null && !pref.ReceivesHistoryChanges)
                    pref.SetupHistoryTabIfNeededAndShow(HistoryBridge.GetSnapshot());
            };
            Kiritori.Services.History.HistoryBridge.RegisterMain(this);
            Kiritori.Services.History.HistoryBridge.RegisterUiContext(SynchronizationContext.Current);
            this.HandleCreated += (_, __) =>
            {
                HistoryBridge.RegisterMain(this);
                if (SynchronizationContext.Current != null)
                    HistoryBridge.RegisterUiContext(SynchronizationContext.Current);
            };
        }
        internal IList<HistoryEntry> GetHistoryEntriesSnapshot()
        {
            var list = new List<HistoryEntry>(historyToolStripMenuItem.DropDownItems.Count);
            foreach (ToolStripItem tsi in historyToolStripMenuItem.DropDownItems)
                if (tsi is ToolStripMenuItem mi && mi.Tag is HistoryEntry he) list.Add(he);
            return list;
        }
        private static string HistoryKey(HistoryEntry he)
        {
            if (he == null) return "";
            var path = he.Path ?? "clipboard";
            return path + "|" + he.LoadedAt.Ticks.ToString()
                + "|" + he.Resolution.Width + "x" + he.Resolution.Height;
        }
        public void RefreshHistoryMenuText(HistoryEntry entry)
        {
            if (HistoryStopping || IsDisposed || Disposing || entry == null) return;
            UpdateHistoryRow(entry); // reference check and single change notification
        }

        internal bool TryApplyManualHistoryOcrResult(HistoryEntry entry, string text)
        {
            if (HistoryStopping || IsDisposed || Disposing || entry == null ||
                string.IsNullOrWhiteSpace(text) || FindHistoryMenuItem(entry) == null ||
                !File.Exists(entry.Path)) return false;

            // Only a live entry may receive a delayed manual OCR result.
            // UI-thread ownership makes the reference check and mutation atomic
            // with respect to retention, deletion and shutdown.
            entry.Description = text;
            UpdateHistoryRow(entry);
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_ID_CAPTURE)
                {
                    Log.Debug("WM_HOTKEY: CAPTURE", "Hotkey");
                    openScreen();
                    return;
                }
                if (id == HOTKEY_ID_OCR)
                {
                    Log.Debug("WM_HOTKEY: OCR", "Hotkey");
                    openScreenOCR();
                    return;
                }
                if (id == HOTKEY_ID_LIVE)
                {
                    Log.Debug("WM_HOTKEY: LIVE", "Hotkey");
                    openScreenLive();
                    return;
                }
                if (id == HOTKEY_ID_FIXED)
                {
                    Log.Debug("WM_HOTKEY: FIXED", "Hotkey");
                    openScreenFixed();
                    return;
                }
            }

            base.WndProc(ref m);

            // --- DPI 変更を受け取り、UI のスケール依存を更新
            if (m.Msg == WM_DPICHANGED)
            {
                int newDpi = (int)((uint)m.WParam & 0xFFFF);
                ApplyDpiToUi(newDpi);
            }
        }
        internal void OpenImagesFromIpc(string[] paths)
        {
            if (paths == null || paths.Length == 0) return;
            foreach (var path in paths)
            {
                this.openImage(path);
            }
        }

        private void ApplyDpiToUi(int dpi)
        {
            // ToolStrip / Menu の画像スケール
            // 例: 16px 基準で DPI に合わせる
            int px = (int)Math.Round(16 * dpi / 96.0);
            foreach (var ts in this.ComponentsRecursive<ToolStrip>())
            {
                ts.ImageScalingSize = new Size(px, px);
            }
            // NotifyIcon のアイコンそのものは OS がよしなにしてくれますが、
            // 必要に応じて DPI 切替時にアイコンを差し替える処理を追加してもOK。

            // ScreenWindow 側に DPI 変更を知らせたい場合（後述のフック用）
            try { s?.OnHostDpiChanged(dpi); } catch { /* ScreenWindow 未対応でもOK */ }
        }

        private void MaybeShowPreferencesOnStartup()
        {
            if (_opt.Mode == AppStartupMode.Viewer && _opt.ImagePaths.Length > 0)
            {
                foreach (var path in _opt.ImagePaths)
                {
                    this.openImage(path);
                }
                return;
            }
            // 初回だけは強制表示
            if (!Settings.Default.FirstRunShown)
            {
                Log.Info($"First run detected", "Startup");
                Settings.Default.FirstRunShown = true;
                Settings.Default.Save();
                // PrefForm.ShowSingleton(this);
                var pref = PrefForm.ShowSingleton(this);
                pref?.SetupHistoryTabIfNeededAndShow(GetHistoryEntriesSnapshot());

                return;
            }
            if (Settings.Default.OpenPreferencesOnStartup)
            {
                Log.Info($"Opening preferences on startup", "Startup");
                // PrefForm.ShowSingleton(this);
                var pref = PrefForm.ShowSingleton(this);
                pref?.SetupHistoryTabIfNeededAndShow(GetHistoryEntriesSnapshot());
            }
        }

        // Utility: コントロール木から指定型を列挙
        private IEnumerable<T> ComponentsRecursive<T>() where T : Control
        {
            Queue<Control> q = new Queue<Control>();
            q.Enqueue(this);
            while (q.Count > 0)
            {
                var c = q.Dequeue();
                if (c is T t) yield return t;
                foreach (Control child in c.Controls) q.Enqueue(child);
            }
        }

        // Utility: GetDpiForWindow の安全呼び出し
        private int GetDpiForWindowSafe(IntPtr hWnd)
        {
            try { return Native.GetDpiForWindow(hWnd); } catch { return 96; }
        }

        private static class Native
        {
            [DllImport("user32.dll")] public static extern int GetDpiForWindow(IntPtr hWnd);
        }
        private void Application_ApplicationExit(object sender, EventArgs e)
        {
            // Fallback for exit paths that have not closed/disposed this form.
            StopHistoryWorkAndCommit();
            try
            {
                if (notifyIcon1 == null) return;
                // ClearHistoryMenu();
                if (notifyIcon1 != null) notifyIcon1.Dispose();
                if (this.Icon != null) this.Icon.Dispose();

                if (IsHandleCreated)
                {
                    UnregisterHotKey(this.Handle, HOTKEY_ID_CAPTURE);
                    UnregisterHotKey(this.Handle, HOTKEY_ID_OCR);
                    UnregisterHotKey(this.Handle, HOTKEY_ID_LIVE);
                    UnregisterHotKey(this.Handle, HOTKEY_ID_FIXED);
                }
            }
            catch { }
        }


        // Runs on the owner UI thread before disposing the tray/menu. Do not
        // wait for a background OCR or thumbnail callback; the latter is an
        // asynchronous, cancelable handoff, and OCR rejects late results.
        private void StopHistoryWorkAndCommit()
        {
            if (Interlocked.Exchange(ref _historyStopping, 1) != 0) return;
            _bootTimer?.Stop();
            _historyOcrQueue?.Dispose();
            _historyTrayThumbQueue?.Dispose();
            _historyShutdownCancellation?.Cancel();
            if (_historyLoaded && !IsDisposed && historyToolStripMenuItem != null && !historyToolStripMenuItem.IsDisposed)
                SaveHistoryIfDirty();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopHistoryWorkAndCommit();
            base.OnFormClosed(e);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            // Normal handle recreation (e.g. styling/DPI) is not shutdown.
            if (!RecreatingHandle && (Disposing || IsDisposed)) StopHistoryWorkAndCommit();
            base.OnHandleDestroyed(e);
        }

        private void exitToolStripMenuItem_Click(object sender, EventArgs e)
        {
            notifyIcon1.Visible = false;
            Application.Exit();
        }

        private void captureToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.openScreen();
        }
        private void captureOCRToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.openScreenOCR();
        }
        private void livePreviewToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.openScreenLive();
        }

        private bool BlockCaptureDuringManagedUpdate()
        {
            if (!Services.Updates.ManagedUpdateGate.Shared.IsActive) return false;
            var now = DateTime.UtcNow;
            if ((now - _managedUpdateNoticeAt).TotalSeconds >= 3)
            {
                _managedUpdateNoticeAt = now;
                try { notifyIcon1?.ShowBalloonTip(2000, "Kiritori",
                    SR.T("Update.WorkBlocked", "An application update is in progress. Try again afterwards."),
                    ToolTipIcon.Info); } catch (InvalidOperationException) { }
            }
            return true;
        }

        public void openScreen()
        {
            if (BlockCaptureDuringManagedUpdate()) return;
            if (Interlocked.Exchange(ref _screenOpenGate, 1) == 1)
            {
                Log.Debug("openScreen: busy -> ignored", "Hotkey");
                return;
            }
            try
            {
                if (s == null || s.IsDisposed)
                    s = new ScreenWindow(this, () => GetDpiForWindowSafe(this.Handle));

                if (!s.Visible)
                    s.showScreenAll();
                else
                    s.Activate(); // 既に表示中なら前面化だけ
            }
            catch (Exception ex)
            {
                Log.Debug($"openScreen exception: {ex}", "Hotkey");
                Interlocked.Exchange(ref _screenOpenGate, 0); // 失敗時はゲート解放
            }
        }
        public void openScreenOCR()
        {
            if (BlockCaptureDuringManagedUpdate()) return;
            if (Interlocked.Exchange(ref _screenOpenGate, 1) == 1)
            {
                Log.Debug("openScreenOCR: busy -> ignored", "Hotkey");
                return;
            }
            try
            {
                if (s == null || s.IsDisposed)
                    s = new ScreenWindow(this, () => GetDpiForWindowSafe(this.Handle));

                if (!s.Visible)
                    s.showScreenOCR();
                else
                    s.Activate();
            }
            catch (Exception ex)
            {
                Log.Debug($"openScreenOCR exception: {ex}", "Hotkey");
                Interlocked.Exchange(ref _screenOpenGate, 0);
            }
        }
        public void openScreenLive()
        {
            if (BlockCaptureDuringManagedUpdate()) return;
            if (Interlocked.Exchange(ref _screenOpenGate, 1) == 1)
            {
                Log.Debug("openScreenLive: busy -> ignored", "Hotkey");
                return;
            }
            try
            {
                if (s == null || s.IsDisposed)
                    s = new ScreenWindow(this, () => GetDpiForWindowSafe(this.Handle));

                if (!s.Visible)
                    s.showScreenLive();
                else
                    s.Activate();
            }
            catch (Exception ex)
            {
                Log.Debug($"openScreenLive exception: {ex}", "Hotkey");
                Interlocked.Exchange(ref _screenOpenGate, 0);
            }
        }
        public void openScreenFixed()
        {
            if (BlockCaptureDuringManagedUpdate()) return;
            if (Interlocked.Exchange(ref _screenOpenGate, 1) == 1)
            {
                Log.Debug("openScreenFixed: busy -> ignored", "Hotkey");
                return;
            }
            try
            {
                if (s == null || s.IsDisposed)
                    s = new ScreenWindow(this, () => GetDpiForWindowSafe(this.Handle));

                if (!s.Visible)
                {
                    if (!s.ShowScreenFixedWithPrompt())
                        ReleaseScreenGate();
                    // int w, h;
                    // if (FixedSizeInputDialog.TryPrompt(this, out w, out h))
                    // {
                    //     s.ShowScreenFixed(w, h);
                    // }
                }
                else
                {
                    s.Activate();
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"openScreenFixed exception: {ex}", "Hotkey");
                Interlocked.Exchange(ref _screenOpenGate, 0);
            }
        }
        internal void ReleaseScreenGate()
        {
            Interlocked.Exchange(ref _screenOpenGate, 0);
            // Log.Debug("screen gate released", "Hotkey");
        }
        public void openImage(String path = null)
        {
            if (BlockCaptureDuringManagedUpdate()) return;
            if (s == null)
            {
                s = new ScreenWindow(this);
            }
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                s.openImage(path);
            }
            else
            {
                s.openImage();
            }
        }
        // クリップボードに画像/画像ファイルがあれば SnapWindow に貼り付けて表示
        public bool pasteFromClipboard()
        {
            try
            {
                // 1) 画像そのもの
                if (Clipboard.ContainsImage())
                {
                    using (var img = Clipboard.GetImage())
                    {
                        if (img != null)
                        {
                            var sw = new SnapWindow(this);
                            try
                            {
                                sw.SetImageFromClipboard(img);
                                sw.Show();
                                return true;
                            }
                            catch
                            {
                                sw.Dispose();
                                throw;
                            }
                        }
                    }
                }

                // 2) 画像ファイルのパスがコピーされている場合（複数なら先頭だけ）
                if (Clipboard.ContainsFileDropList())
                {
                    StringCollection files = Clipboard.GetFileDropList();
                    foreach (string p in files)
                    {
                        if (File.Exists(p) && IsImageExt(Path.GetExtension(p)))
                        {
                            var sw = new SnapWindow(this)
                            {
                                StartPosition = FormStartPosition.CenterScreen
                            };
                            // try { sw.CurrentLoadMethod = LoadMethod.Path; } catch { /* no-op */ }
                            sw.setImageFromPath(p);
                            sw.Show();
                            return true;
                        }
                    }
                }

                // 画像が無い
                return false;
            }
            catch (Exception ex)
            {
                Log.Debug($"PasteFromClipboard error: {ex}", "Clipboard");
                return false;
            }
        }

        public void openImageFromHistory(ToolStripMenuItem item)
        {
            if (BlockCaptureDuringManagedUpdate()) return;
            if (s == null)
            {
                s = new ScreenWindow(this);
            }
            s.openImageFromHistory(item);
        }

        public void setHistory(SnapWindow sw, string description = null)
        {
            if (sw == null) return;

            if (HistoryStopping || CommittedHistoryLimit <= 0 || !EnsureHistoryLoaded())
                return;

            using (var src = sw.GetCurrentBitmapClone())
            {
                if (src != null)
                    SaveBitmapToHistory(src, sw.CurrentLoadMethod, description);
            }
        }

        private void SaveBitmapToHistory(Bitmap src, LoadMethod method, string description)
        {
            var loadedAt = DateTime.Now;
            var fileName = loadedAt.ToString("yyyyMMdd_HHmmssfff", CultureInfo.InvariantCulture)
                + "_" + Guid.NewGuid().ToString("N") + ".png";
            string path = Path.Combine(HistoryTempDir, fileName);
            bool created = false;
            try
            {
                Directory.CreateDirectory(HistoryTempDir);
                if (!IsSafeHistoryDirectory(HistoryTempDir))
                {
                    Log.Warn("History directory is redirected or unavailable; preserving existing data.", "History");
                    return;
                }
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                {
                    created = true;
                    src.Save(stream, ImageFormat.Png);
                }
            }
            catch (Exception ex)
            {
                if (created) SafeDelete(path);
                Log.Debug($"History image save failed: {ex}", "History");
                return;
            }

            var entry = new HistoryEntry
            {
                Path        = path,
                Thumb       = MakeThumbnailSafe(src),
                Resolution  = src.Size,
                LoadedAt    = loadedAt,
                Method      = method == LoadMethod.Clipboard ? LoadMethod.Clipboard : LoadMethod.Capture,
                Description = description   // ここは最初はだいたい null
            };
            AddHistoryEntryAndRefreshUI(entry);

            if (HistoryStopping || !Properties.Settings.Default.HistoryIncludeOcr || !string.IsNullOrWhiteSpace(entry.Description)) return;
            if (_historyOcrQueue == null)
                _historyOcrQueue = new HistoryWorkQueue<HistoryEntry>(100, ProcessHistoryOcrAsync,
                    ex => Log.Debug("Async history OCR failed: " + ex.Message, "History"));
            _historyOcrQueue.Enqueue(entry);
        }

        private async Task ProcessHistoryOcrAsync(HistoryEntry entry)
        {
            if (HistoryStopping || !Properties.Settings.Default.HistoryIncludeOcr || string.IsNullOrEmpty(entry.Path)) return;
            var initialDescription = Volatile.Read(ref entry.Description);
            if (!string.IsNullOrWhiteSpace(initialDescription)) return; // manual/supplied OCR wins
            // Pending items hold no bitmap. Decode only the one currently being
            // processed; evicted files are skipped even if already dequeued.
            string text;
            try
            {
                using (var stream = new FileStream(entry.Path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                using (var image = Image.FromStream(stream, false, false))
                using (var bitmap = new Bitmap(image))
                    text = await OcrFacade.RunAsync(bitmap, copyToClipboard: false, preprocess: true).ConfigureAwait(false);
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if (string.IsNullOrWhiteSpace(text) || HistoryStopping || IsDisposed || Disposing || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (HistoryStopping || IsDisposed || Disposing || !Properties.Settings.Default.HistoryIncludeOcr) return;
                    var item = FindHistoryMenuItem(entry);
                    if (item == null || !File.Exists(entry.Path)) return; // evicted/deleted/replaced while OCR was running
                    if (!string.Equals(entry.Description, initialDescription, StringComparison.Ordinal)) return; // a manual result arrived
                    entry.Description = text;
                    UpdateHistoryRow(entry);
                }));
            }
            catch (InvalidOperationException) { }
        }

        private ToolStripMenuItem FindHistoryMenuItem(HistoryEntry entry)
            => historyToolStripMenuItem.DropDownItems.OfType<ToolStripMenuItem>()
                .FirstOrDefault(item => ReferenceEquals(item.Tag, entry));

        private void QueueTrayHistoryThumbnails()
        {
            if (HistoryStopping) return;
            if (_historyTrayThumbQueue == null)
                _historyTrayThumbQueue = new HistoryWorkQueue<HistoryEntry>(100, LoadTrayThumbnailAsync,
                    ex => Log.Debug("History tray thumbnail failed: " + ex.Message, "History"));
            foreach (var entry in GetHistoryEntriesSnapshot())
                if (entry.Thumb == null && !string.IsNullOrEmpty(entry.Path)) _historyTrayThumbQueue.Enqueue(entry);
        }

        private async Task LoadTrayThumbnailAsync(HistoryEntry entry)
        {
            if (HistoryStopping) return;
            // Startup does not decode images. At most one background frame is
            // outstanding; shutdown cancels the handoff without waiting for UI.
            var cancellation = _historyShutdownCancellation.Token;
            using (var result = HistoryPreviewLoader.LoadThumbnail(entry.Path, 64, 64, cancellation))
            {
                Bitmap frame = result.TakeFrame();
                if (frame == null) return;
                if (HistoryStopping || IsDisposed || Disposing || !IsHandleCreated) { frame.Dispose(); return; }
                var delivered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void ReleaseFrame()
                {
                    Interlocked.Exchange(ref frame, null)?.Dispose();
                    delivered.TrySetResult(false);
                }
                using (cancellation.Register(ReleaseFrame))
                {
                    try
                    {
                        if (!HistoryStopping)
                            BeginInvoke((Action)(() =>
                            {
                                var pending = Interlocked.Exchange(ref frame, null);
                                if (pending == null) return;
                                try
                                {
                                    if (!HistoryStopping && !IsDisposed && !Disposing &&
                                        historyToolStripMenuItem.DropDown.Visible && File.Exists(entry.Path))
                                    {
                                        var item = FindHistoryMenuItem(entry);
                                        if (item != null && entry.Thumb == null)
                                        {
                                            item.Image = pending;
                                            entry.Thumb = pending;
                                            pending = null; // entry now owns the frame
                                        }
                                    }
                                }
                                catch (Exception ex) { Log.Debug("History tray thumbnail handoff failed: " + ex.Message, "History"); }
                                finally
                                {
                                    pending?.Dispose();
                                    delivered.TrySetResult(true);
                                }
                            }));
                        else ReleaseFrame();
                    }
                    catch (InvalidOperationException) { ReleaseFrame(); }
                    catch { ReleaseFrame(); throw; }
                    await delivered.Task.ConfigureAwait(false);
                }
            }
        }

        // Apply only after the HistoryLimit value has been persisted, never on
        // ordinary Settings.PropertyChanged (the preference can be cancelled).
        internal void ApplyCommittedHistoryLimit()
        {
            // Immediate enablement or a non-interactive configuration change
            // is not permission to delete previously recorded history.
            ApplyHistoryLimit(false);
        }

        internal int GetHistoryTrimCount(int limit)
        {
            if (!EnsureHistoryLoaded()) return -1;
            return Math.Max(0, GetHistoryEntriesSnapshot().Count - Math.Max(0, limit));
        }

        internal void ApplyConfirmedHistoryLimit() => ApplyHistoryLimit(true);

        private void ApplyHistoryLimit(bool confirmedTrim)
        {
            if (HistoryStopping) return;
            int next = Math.Max(0, Properties.Settings.Default.HistoryLimit);
            if (next == _committedHistoryLimit && !confirmedTrim) return;
            try
            {
                if (!EnsureHistoryLoaded()) return;
                _committedHistoryLimit = next;
                if (confirmedTrim)
                {
                    foreach (var entry in GetHistoryEntriesSnapshot()) entry.RetentionProtected = false;
                    TrimHistoryToLimit();
                }
                else ProtectHistoryBeyondCurrentLimit();
                MarkHistoryDirty();
                HistoryBridge.RaiseChanged(this);
            }
            catch (Exception ex) { Log.Debug("Apply history limit: " + ex, "History"); }
        }

        // A mismatching limit may be caused by a reset or a legacy setting.
        // Protect the full old unprotected set, rather than guessing which
        // captures the user wanted to lose. The optional index marker keeps
        // this protection across restarts; new captures retain their own cap.
        private void ProtectHistoryBeyondCurrentLimit()
        {
            var normal = GetHistoryEntriesSnapshot().Where(e => !e.RetentionProtected).ToList();
            if (normal.Count > CommittedHistoryLimit)
            {
                foreach (var entry in normal) entry.RetentionProtected = true;
                // Preserve the marker on clean shutdown even if no capture
                // arrives. Startup itself still does not modify any files.
                _historyDirty = true;
            }
        }

        private void MarkHistoryDirty()
        {
            _historyDirty = true;
            SaveHistoryIfDirty();
        }

        private void SaveHistoryIfDirty()
        {
            if (_historyDirty)
            {
                if (!SaveHistoryToIndex()) return;
                _historyDirty = false;
            }
            DeletePendingOwnedHistoryFiles();
        }

        private void QueueOwnedHistoryDelete(HistoryEntry entry)
        {
            if (entry != null && TryGetOwnedHistoryImagePath(entry.Path, entry.Method, out var path))
            {
                if (_pendingOwnedHistoryDeletes == null)
                    _pendingOwnedHistoryDeletes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _pendingOwnedHistoryDeletes.Add(path);
            }
        }

        private void DeletePendingOwnedHistoryFiles()
        {
            if (_pendingOwnedHistoryDeletes == null || _pendingOwnedHistoryDeletes.Count == 0) return;
            var retained = GetRetainedHistoryPaths();
            foreach (var path in _pendingOwnedHistoryDeletes.ToArray())
            {
                if (retained.Contains(path)) { _pendingOwnedHistoryDeletes.Remove(path); continue; }
                SafeDelete(path);
                if (!File.Exists(path)) _pendingOwnedHistoryDeletes.Remove(path);
            }
        }

        private void RemoveHistoryMenuItem(ToolStripItem item)
        {
            if (item is ToolStripMenuItem menu && menu.Tag is HistoryEntry entry)
            {
                _historyOcrQueue?.Remove(entry);
                _historyTrayThumbQueue?.Remove(entry);
                var thumb = entry.Thumb;
                entry.Thumb = null;
                menu.Image = null;
                menu.Tag = null;
                try { thumb?.Dispose(); } catch { }
            }
            historyToolStripMenuItem.DropDownItems.Remove(item);
            item.Dispose();
        }

        private void TrimHistoryToLimit()
        {
            var normal = historyToolStripMenuItem.DropDownItems.OfType<ToolStripMenuItem>()
                .Where(item => item.Tag is HistoryEntry entry && !entry.RetentionProtected).ToList();
            for (int i = normal.Count - 1; i >= CommittedHistoryLimit; i--)
            {
                var last = normal[i];
                var entry = last.Tag as HistoryEntry;
                // A lexical app-owned path behind a junction/reparse point
                // (or otherwise uninspectable) is not safe to trim at all.
                if (TryGetLexicalOwnedHistoryImagePath(entry.Path, entry.Method, out var path) &&
                    !IsSafeHistoryFile(path))
                {
                    entry.RetentionProtected = true;
                    continue;
                }
                QueueOwnedHistoryDelete(entry);
                RemoveHistoryMenuItem(last);
            }
        }

        private void AddHistoryEntryAndRefreshUI(HistoryEntry entry)
        {
            int limit = CommittedHistoryLimit;
            if (limit <= 0)
            {
                entry.Thumb?.Dispose();
                if (TryGetOwnedHistoryImagePath(entry.Path, entry.Method, out var path))
                    SafeDelete(path);
                return;
            }
            // 表示テキストを生成（ファイル名・解像度・時刻・説明など）
            var text = FormatHistoryText(
                path: entry.Path,
                method: entry.Method,
                res: entry.Resolution,
                loadedAt: entry.LoadedAt,
                description: entry.Description);

            var mi = new ToolStripMenuItem
            {
                Image = entry.Thumb,
                Text = text,
                DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                ImageAlign = ContentAlignment.MiddleLeft,
                ImageScaling = ToolStripItemImageScaling.None,
                Tag = entry,
                AutoSize = true,
                AutoToolTip = !string.IsNullOrEmpty(entry.Path),
                ToolTipText = entry.Path
            };
            mi.Click += historyToolStripMenuItem_item_Click;

            // 先頭に挿入（新しい順）
            historyToolStripMenuItem.DropDownItems.Insert(0, mi);

            // 上限を超えたら末尾から削除
            TrimHistoryToLimit();
            MarkHistoryDirty();
            HistoryBridge.RaiseChanged(this);
        }

        private void UpdateHistoryRow(HistoryEntry entry)
        {
            var mi = FindHistoryMenuItem(entry);
            if (mi == null) return;
            mi.Text = FormatHistoryText(entry.Path, entry.Method, entry.Resolution, entry.LoadedAt, entry.Description);
            mi.AutoToolTip = !string.IsNullOrEmpty(entry.Path);
            mi.ToolTipText = entry.Path;
            MarkHistoryDirty();
            HistoryBridge.RaiseChanged(this);
        }

        private static Bitmap MakeThumbnailSafe(Image src)
        {
            try { return CreateThumb(src, 90, 90, Color.Transparent); }
            catch { return null; }
        }

        private static Bitmap CreateThumb(Image src, int maxW, int maxH, Color? bg = null)
        {
            if (src == null) return null;

            // アスペクト維持で縮小サイズ計算
            double rw = (double)maxW / src.Width;
            double rh = (double)maxH / src.Height;
            double r = Math.Min(1.0, Math.Min(rw, rh)); // 拡大しない
            int w = Math.Max(1, (int)Math.Round(src.Width * r));
            int h = Math.Max(1, (int)Math.Round(src.Height * r));

            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                // 高品質縮小
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceOver;
                g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;

                if (bg.HasValue) using (var br = new SolidBrush(bg.Value)) g.FillRectangle(br, 0, 0, w, h);
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return bmp;
        }
        private static string OneLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            s = s.Replace('\t', ' ')
                .Replace("\r\n", " ")
                .Replace("\n", " ")
                .Replace("\r", " ");
            return s;
        }

        private static string FormatHistoryText(string path, LoadMethod method, Size res, DateTime loadedAt, string description = null)
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(loadedAt.ToString("yyyy/MM/dd HH:mm:ss")).Append(']');
            if (res.Width > 0 && res.Height > 0)
                sb.Append(' ').Append('(').Append(res.Width).Append('x').Append(res.Height).Append(')');

            // 2行目は「OCR を優先」。なければファイル名（どちらか一方だけ）
            string second = null;
            if (!string.IsNullOrEmpty(description))
            {
                second = MiddleEllipsis(OneLine(description), 32);
            }
            else if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                second = MiddleEllipsis(Path.GetFileName(path), 32);
            }
            else
            {
                // ファイルも説明も無いときのフォールバック（任意）
                // second = SR.T("Text.History.Method.Capture", "Capture");
            }

            if (!string.IsNullOrEmpty(second))
                sb.AppendLine().Append(second);

            return sb.ToString();
        }

        // ========== 履歴インデックス ==========

        // 現在のメニューの上から順に TSV で保存
        private bool EnsureHistoryLoaded()
        {
            if (HistoryStopping) return false;
            if (_historyLoaded) return true;
            if (!LoadHistoryFromIndex()) return false;
            _historyLoaded = true;
            ProtectHistoryBeyondCurrentLimit();
            return true;
        }

        private bool SaveHistoryToIndex()
        {
            try
            {
                if (Directory.Exists(HistoryTempDir) && !IsSafeHistoryDirectory(HistoryTempDir)) return false;
                if (CommittedHistoryLimit == 0 && historyToolStripMenuItem.DropDownItems.Count == 0 &&
                    (_unresolvedHistoryIndexRows?.Count ?? 0) == 0)
                {
                    if (File.Exists(HistoryIndexPath)) File.Delete(HistoryIndexPath);
                    return true;
                }
                Directory.CreateDirectory(HistoryTempDir);
                if (!IsSafeHistoryDirectory(HistoryTempDir)) return false;
                var sb = new StringBuilder();
                foreach (var he in GetHistoryEntriesSnapshot())
                {
                    if (string.IsNullOrEmpty(he.Path)) continue;
                    sb.AppendLine(HistoryIndexCodec.Encode(new HistoryIndexRecord
                    {
                        Path = he.Path, LoadedAt = he.LoadedAt, Width = he.Resolution.Width,
                        Height = he.Resolution.Height, Method = he.Method, Description = he.Description,
                        RetentionProtected = he.RetentionProtected
                    }));
                }
                // Do not drop rows whose file is temporarily unavailable or
                // whose metadata this version cannot interpret.
                if (_unresolvedHistoryIndexRows != null)
                    foreach (var row in _unresolvedHistoryIndexRows) sb.AppendLine(row);
                HistoryIndexCodec.WriteAtomic(HistoryIndexPath, sb.ToString());
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug("SaveHistoryToIndex error: " + ex, "History");
                return false;
            }
        }

        // Metadata only; thumbnails are decoded lazily by their consumer.
        private bool LoadHistoryFromIndex()
        {
            try
            {
                var entries = new List<HistoryEntry>();
                var unresolved = new List<string>();
                if (File.Exists(HistoryIndexPath))
                {
                    foreach (string line in File.ReadLines(HistoryIndexPath, Encoding.UTF8))
                    {
                        if (!HistoryIndexCodec.TryDecode(line, out var record) || !File.Exists(record.Path))
                        {
                            if (!string.IsNullOrWhiteSpace(line)) unresolved.Add(line);
                            continue;
                        }
                        entries.Add(new HistoryEntry
                        {
                            Path = record.Path, LoadedAt = record.LoadedAt,
                            Resolution = new Size(record.Width, record.Height), Method = record.Method,
                            Description = record.Description, Thumb = null,
                            RetentionProtected = record.RetentionProtected
                        });
                    }
                }

                ClearHistoryMenu();
                // Rows temporarily unavailable on a previous startup may
                // have been preserved later in the TSV. Restore chronological
                // order; OrderByDescending is stable for equal timestamps.
                foreach (var entry in entries.OrderByDescending(item => item.LoadedAt))
                {
                    var item = new ToolStripMenuItem
                    {
                        Text = FormatHistoryText(entry.Path, entry.Method, entry.Resolution, entry.LoadedAt, entry.Description),
                        DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
                        ImageAlign = ContentAlignment.MiddleLeft, ImageScaling = ToolStripItemImageScaling.None,
                        Tag = entry, AutoSize = true, AutoToolTip = !string.IsNullOrEmpty(entry.Path), ToolTipText = entry.Path
                    };
                    item.Click += historyToolStripMenuItem_item_Click;
                    historyToolStripMenuItem.DropDownItems.Add(item);
                }
                _unresolvedHistoryIndexRows = unresolved;
                Log.Debug($"History restored: {entries.Count} metadata entries.", "History");
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug("LoadHistoryFromIndex error: " + ex, "History");
                return false;
            }
        }

        internal static string NormalizeHistoryPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try { return Path.GetFullPath(path); }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
        }

        internal static bool TryGetOwnedHistoryImagePath(string path, LoadMethod method, out string fullPath)
        {
            if (TryGetLexicalOwnedHistoryImagePath(path, method, out fullPath) && IsSafeHistoryFile(fullPath))
                return true;
            fullPath = null;
            return false;
        }

        private static bool IsSafeHistoryFile(string path)
        {
            try
            {
                var file = File.GetAttributes(path);
                return (file & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0 &&
                    IsSafeHistoryDirectory(Path.GetDirectoryName(path));
            }
            catch (Exception) { return false; }
        }

        private static bool IsSafeHistoryDirectory(string path)
        {
            try
            {
                // Check the complete lexical ancestor chain, not just the
                // filename. Directory redirects must fail closed.
                for (var parent = new DirectoryInfo(path); parent != null; parent = parent.Parent)
                {
                    var flags = parent.Attributes;
                    if ((flags & FileAttributes.Directory) == 0 || (flags & FileAttributes.ReparsePoint) != 0)
                        return false;
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        private static bool TryGetLexicalOwnedHistoryImagePath(string path, LoadMethod method, out string fullPath)
        {
            fullPath = null;
            if (method != LoadMethod.Capture && method != LoadMethod.Clipboard) return false;

            var normalizedPath = NormalizeHistoryPath(path);
            if (normalizedPath == null
                || !string.Equals(Path.GetDirectoryName(normalizedPath), HistoryTempDir, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(normalizedPath), ".png", StringComparison.OrdinalIgnoreCase))
                return false;

            var name = Path.GetFileNameWithoutExtension(normalizedPath);
            // Older entries used a timestamp alone. Newer ones append a GUID.
            const int timestampLength = 18;
            if (name.Length != timestampLength
                && (name.Length != timestampLength + 33 || name[timestampLength] != '_'
                    || !Guid.TryParseExact(name.Substring(timestampLength + 1), "N", out _)))
                return false;
            if (!DateTime.TryParseExact(name.Substring(0, timestampLength), "yyyyMMdd_HHmmssfff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                return false;

            fullPath = normalizedPath;
            return true;
        }

        private HashSet<string> GetRetainedHistoryPaths()
        {
            var paths = new HashSet<string>(GetHistoryEntriesSnapshot().Select(entry => NormalizeHistoryPath(entry.Path)),
                StringComparer.OrdinalIgnoreCase);
            AddUnresolvedHistoryPaths(paths);
            return paths;
        }

        // Manual recycle and automatic retention share the unresolved-path
        // protection, even for malformed rows we can't show in the UI.
        internal void AddUnresolvedHistoryPaths(HashSet<string> paths)
        {
            if (paths == null || _unresolvedHistoryIndexRows == null) return;
            foreach (var row in _unresolvedHistoryIndexRows)
            {
                int separator = row.IndexOf('\t');
                if (separator > 0)
                {
                    var path = NormalizeHistoryPath(row.Substring(0, separator));
                    if (path != null) paths.Add(path);
                }
            }
        }

        public void RemoveHistoryEntries(IEnumerable<HistoryEntry> targets)
        {
            if (HistoryStopping || targets == null) return;
            var requested = targets.Where(t => t != null).ToList();
            Log.Debug("Main->Remove req: " + string.Join(", ", requested.Select(HistoryKey)), "History");

            // 参照ではなくキーで一致判定する
            var targetKeys = new HashSet<string>(
                requested.Select(HistoryKey),
                StringComparer.OrdinalIgnoreCase);

            int removed = 0;

            // 1) トレイの履歴メニューから除去
            for (int i = historyToolStripMenuItem.DropDownItems.Count - 1; i >= 0; i--)
            {
                if (historyToolStripMenuItem.DropDownItems[i] is ToolStripMenuItem mi)
                {
                    var he = mi.Tag as HistoryEntry;
                    var key = HistoryKey(he);
                    if (targetKeys.Contains(key))
                    {
                        Log.Debug($"Main->Remove HIT: {HistoryKey(he)}", "History");
                        RemoveHistoryMenuItem(mi);
                        removed++;
                    }
                }
            }

            // 2) インデックス(TSV)にも反映（既存の保存経路を使う）
            try
            {
                MarkHistoryDirty();   // 変更フラグ
                SaveHistoryIfDirty(); // すぐ保存
            }
            catch
            {
                Log.Debug("RemoveHistoryEntries: failed to save index", "History");
            }

            // 3) PrefForm などへ変更通知
            try { Kiritori.Services.History.HistoryBridge.RaiseChanged(this); }
            catch
            {
                Log.Debug("RemoveHistoryEntries: failed to notify PrefForm", "History");
            }

            // 4) デバッグログ
            Log.Debug($"RemoveHistoryEntries: removed={removed}, requested={targetKeys.Count}", "History");
        }



        private static bool IsImageExt(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            ext = ext.Trim().ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif";
        }

        private static string MiddleEllipsis(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s;
            const string ell = "…";
            int keep = max - ell.Length;
            if (keep <= 1) return s.Substring(0, max); // ほぼ入らないケース

            int left = keep / 2;
            int right = keep - left;
            return s.Substring(0, left) + ell + s.Substring(s.Length - right);
        }

        private void hideAllWindowsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            s.hideWindows();
        }

        private void showAllWindowsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            s.showWindows();
        }
        private void closeAllWindowsToolStripMenuItem_Click(object sender, EventArgs e)
        {
            s.closeWindows();
        }

        private void preferencesToolStripMenuItem_Click(object sender, EventArgs e)
        {
            // PrefForm.ShowSingleton(this);
            var pref = PrefForm.ShowSingleton(this);
            pref?.SetupHistoryTabIfNeededAndShow(GetHistoryEntriesSnapshot());
        }

        private void openToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.openImage();
        }
        private void clipboardToolStripMenuItem_Click(object sender, EventArgs e)
        {
            this.pasteFromClipboard();
        }

        private void historyToolStripMenuItem_item_Click(object sender, EventArgs e)
        {
            var item = (ToolStripMenuItem)sender;
            if (item.Tag is HistoryEntry he && File.Exists(he.Path))
            {
                var sw = new SnapWindow(this)
                {
                    StartPosition = FormStartPosition.CenterScreen,
                    SuppressHistory = true
                };
                sw.setImageFromPath(he.Path);
                sw.Show();
            }
        }

        private String substringAtCount(string source, int count)
        {
            String newStr = "";
            int length = (int)Math.Ceiling((double)source.Length / (double)count);

            for (int i = 0; i < length; i++)
            {
                int start = count * i;
                if (start >= source.Length)
                {
                    break;
                }
                if (i > 0)
                {
                    newStr += Environment.NewLine;
                }
                if (start + count > source.Length)
                {
                    newStr += source.Substring(start);
                }
                else
                {
                    newStr += source.Substring(start, count);
                }
            }
            return newStr;
        }
        private void NotifyIcon1_MouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                // PrefForm.ShowSingleton(this);
                var pref = PrefForm.ShowSingleton(this);
                pref?.SetupHistoryTabIfNeededAndShow(GetHistoryEntriesSnapshot());
            }
            else if (e.Button == MouseButtons.Right)
            {
                // 右クリックは ContextMenuStrip が出るので、通常は何もしない
            }
        }
        private void ClearHistoryMenu()
        {
            // UI スレッド保証
            try
            {
                // メニューが開いているときは先に閉じる（安全策）
                if (historyToolStripMenuItem.DropDown.Visible)
                    historyToolStripMenuItem.DropDown.Close(ToolStripDropDownCloseReason.AppFocusChange);
            }
            catch { /* noop */ }

            // 列挙破壊を避ける：配列にコピーしてから逆順で外す
            foreach (var item in historyToolStripMenuItem.DropDownItems.Cast<ToolStripItem>().ToArray())
                RemoveHistoryMenuItem(item);
        }

        private static bool IsHistoryTempPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                string full = Path.GetFullPath(path);
                string baseDir = Path.GetFullPath(HistoryTempDir)
                                + Path.DirectorySeparatorChar; // 末尾セパレータで誤一致防止
                return full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void SafeDelete(string path)
        {
            try
            {
                if (File.Exists(path) && IsSafeHistoryFile(path)) File.Delete(path);
            }
            catch
            {
                // ロック中などは無視（次回のクリーンアップで再挑戦）
            }
        }
        private void ApplyTrayLocalization()
        {
            // メニュー（Tagベースで一括）
            if (trayContextMenuStrip != null)
                ApplyToolStripLocalization(trayContextMenuStrip.Items);

            // トレイアイコンのヒント
            if (notifyIcon1 != null)
                notifyIcon1.Text = SR.T("Tray.TrayIcon");  // 文字数は63字以内推奨
        }
        // ToolStrip / ContextMenuStrip 用のローカライズ適用
        private static void ApplyToolStripLocalization(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                // 自分自身
                if (it.Tag is string tag && tag.StartsWith("loc:", StringComparison.Ordinal))
                {
                    it.Text = SR.T(tag.Substring(4));
                }

                // サブメニューを再帰
                if (it is ToolStripDropDownItem dd)
                {
                    ApplyToolStripLocalization(dd.DropDownItems);
                }
            }
        }
        public NotifyIcon NotifyIcon
        {
            get { return this.notifyIcon1; }
        }
        // 最初は絶対に Visible にしない（ちらつき・表示を防止）
        protected override void SetVisibleCore(bool value)
        {
            base.SetVisibleCore(_allowShow && value);
        }

        // 間違って Close されたら Hide に置き換える（本当に終了するときは Application.Exit 呼び出し側で）
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                this.Hide();
                return;
            }
            base.OnFormClosing(e);
        }

        private async Task EnsureStartupAsync()
        {
            try
            {
                if (Properties.Settings.Default.RunAtStartup)
                {
                    if (Helpers.PackagedHelper.IsPackaged())
                    {
                        // MSIX: 必要なら同意ダイアログ
                        await Startup.StartupManager.EnsureEnabledAsync();
                    }
                    else
                    {
                        // 非MSIX: .lnk 作成は STA が安全
                        await RunStaAsync(() => Startup.StartupManager.EnsureEnabled());
                    }
                }
                else
                {
                    if (Helpers.PackagedHelper.IsPackaged())
                        await Startup.StartupManager.DisableAsync();
                    else
                        await RunStaAsync(() => Startup.StartupManager.SetEnabled(false));
                }
            }
            catch (Exception ex)
            {
                Log.Debug($"Startup error: {ex}", "Startup");
            }
        }

        private static Task RunStaAsync(Action action)
        {
            var tcs = new TaskCompletionSource<object>();
            var th = new Thread(() => { try { action(); tcs.SetResult(null); } catch (Exception ex) { tcs.SetException(ex); } });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
            return tcs.Task;
        }

        private HotkeySpec _lastCapSpec, _lastOcrSpec, _lastLiveSpec, _lastFixedSpec;

        private static readonly int[] PreferenceHotkeyIds =
            { HOTKEY_ID_CAPTURE, HOTKEY_ID_OCR, HOTKEY_ID_LIVE, HOTKEY_ID_FIXED };

        internal HotkeySpec[] RegisteredPreferenceHotkeys()
            => new[] { _lastCapSpec, _lastOcrSpec, _lastLiveSpec, _lastFixedSpec };

        // Persisting settings is the caller's responsibility. On an ordinary
        // registration conflict this method leaves the old shortcuts intact.
        internal bool TryApplyPreferenceHotkeys(HotkeySpec[] next, bool[] changed,
            out int failedIndex, out bool rollbackFailed)
        {
            failedIndex = -1;
            rollbackFailed = false;
            if (IsDisposed || !IsHandleCreated || InvokeRequired) return false;
            var active = RegisteredPreferenceHotkeys();
            IntPtr handle = Handle;
            bool success = GlobalHotkeyTransaction.TryApply(active, next, changed,
                (index, spec) => RegisterHotKey(handle, PreferenceHotkeyIds[index],
                    ToWinMods(spec.Mods), (int)spec.Key) != 0,
                index => UnregisterHotKey(handle, PreferenceHotkeyIds[index]) != 0,
                spec =>
                {
                    const int probeId = 9100;
                    if (RegisterHotKey(handle, probeId, ToWinMods(spec.Mods), (int)spec.Key) == 0)
                        return false;
                    return UnregisterHotKey(handle, probeId) != 0;
                },
                out failedIndex, out rollbackFailed);
            _lastCapSpec = active[0];
            _lastOcrSpec = active[1];
            _lastLiveSpec = active[2];
            _lastFixedSpec = active[3];
            if (!success)
                Log.Warn($"Could not register global shortcut slot {failedIndex}; rollback failed={rollbackFailed}", "Hotkey");
            return success;
        }

        private static int ToWinMods(ModMask m)
        {
            int mods = 0;
            if ((m & ModMask.Ctrl)  != 0) mods |= MOD_CONTROL;
            if ((m & ModMask.Shift) != 0) mods |= MOD_SHIFT;
            if ((m & ModMask.Alt)   != 0) mods |= MOD_ALT;
            return mods;
        }
        public void ReloadHotkeysFromSettings()
        {
            Log.Debug("ReloadHotkeysFromSettings() called", "Hotkey");
            Log.Debug($"raw settings: Cap='{Properties.Settings.Default.HotkeyCapture}', Ocr='{Properties.Settings.Default.HotkeyOcr}'", "Hotkey");

            if (!this.IsHandleCreated)
            {
                Log.Debug("Handle not created; deferring until HandleCreated.", "Hotkey");
                void handler(object s, EventArgs e)
                {
                    this.HandleCreated -= handler;
                    ReloadHotkeysFromSettings();
                }
                this.HandleCreated += handler;
                return;
            }

            // 既定値
            HotkeySpec DEF_HOTKEY_CAP   = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D5 };
            HotkeySpec DEF_HOTKEY_OCR   = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D4 };
            HotkeySpec DEF_HOTKEY_LIVE  = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D6 };
            HotkeySpec DEF_HOTKEY_FIXED = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D7 };

            // 解析
            var capSpec   = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyCapture,      DEF_HOTKEY_CAP);
            var ocrSpec   = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyOcr,          DEF_HOTKEY_OCR);
            var liveSpec  = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyLive,         DEF_HOTKEY_LIVE);
            var fixedSpec = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyCaptureFixed, DEF_HOTKEY_FIXED);

            Log.Debug($"Capture parsed: {HotkeyUtil.ToText(capSpec)}  (Key={capSpec.Key})", "Hotkey");
            Log.Debug($"OCR     parsed: {HotkeyUtil.ToText(ocrSpec)}  (Key={ocrSpec.Key})", "Hotkey");
            Log.Debug($"Live    parsed: {HotkeyUtil.ToText(liveSpec)}  (Key={liveSpec.Key})", "Hotkey");
            Log.Debug($"Fixed   parsed: {HotkeyUtil.ToText(fixedSpec)}  (Key={fixedSpec.Key})", "Hotkey");

            // ---- 変更のあるIDだけ再登録 ----
            ReRegisterIfChanged(Handle, HOTKEY_ID_CAPTURE, capSpec, ref _lastCapSpec, "CAPTURE");
            ReRegisterIfChanged(Handle, HOTKEY_ID_OCR, ocrSpec, ref _lastOcrSpec, "OCR");
            ReRegisterIfChanged(Handle, HOTKEY_ID_LIVE, liveSpec, ref _lastLiveSpec, "LIVE");
            ReRegisterIfChanged(Handle, HOTKEY_ID_FIXED, fixedSpec, ref _lastFixedSpec, "FIXED");
        }

        // 1 ID 分の差分再登録
        private static void ReRegisterIfChanged(IntPtr handle, int id, HotkeySpec next, ref HotkeySpec last, string tag)
        {
            if (last != null)
            {
                if (last.Key == next.Key && last.Mods == next.Mods) return;
                UnregisterHotKey(handle, id);
                last = null;
            }

            int mods = ToWinMods(next.Mods);
            // 必要なら | MOD_NOREPEAT を足す
            int ok = RegisterHotKey(handle, id, mods, (int)next.Key);
            if (ok == 0)
            {
                int err = Marshal.GetLastWin32Error();
                Log.Debug($"Register {tag} failed. mods={mods}, vk={(Keys)next.Key}, lastError=0x{err:X8}", "Hotkey");
            }
            else
            {
                Log.Debug($"Register {tag} success. mods={mods}, vk={(Keys)next.Key}", "Hotkey");
                last = next; // 成功時のみキャッシュ更新
            }
        }
        // public void ReloadHotkeysFromSettings()
        // {
        //     Log.Debug("ReloadHotkeysFromSettings() called", "Hotkey");
        //     Log.Debug($"raw settings: Cap='{Properties.Settings.Default.HotkeyCapture}', Ocr='{Properties.Settings.Default.HotkeyOcr}'", "Hotkey");

        //     // ウィンドウ ハンドルが未作成だと RegisterHotKey に失敗するので保護
        //     if (!this.IsHandleCreated)
        //     {
        //         Log.Debug("Handle not created; deferring until HandleCreated.", "Hotkey");

        //         // 起動直後などで未作成なら、HandleCreated 後にもう一度やる
        //         void handler(object s, EventArgs e)
        //         {
        //             this.HandleCreated -= handler;
        //             ReloadHotkeysFromSettings();
        //         }
        //         this.HandleCreated += handler;
        //         return;
        //     }
        //     // 念のため一旦解除
        //     try { UnregisterHotKey(this.Handle, HOTKEY_ID_CAPTURE); } catch { }
        //     try { UnregisterHotKey(this.Handle, HOTKEY_ID_OCR); } catch { }
        //     try { UnregisterHotKey(this.Handle, HOTKEY_ID_LIVE); } catch { }
        //     try { UnregisterHotKey(this.Handle, HOTKEY_ID_FIXED); } catch { }
        //     HotkeySpec DEF_HOTKEY_CAP   = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D5 };
        //     HotkeySpec DEF_HOTKEY_OCR   = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D4 };
        //     HotkeySpec DEF_HOTKEY_LIVE  = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D6 };
        //     HotkeySpec DEF_HOTKEY_FIXED = new HotkeySpec { Mods = ModMask.Ctrl | ModMask.Shift, Key = Keys.D7 };


        //     // 設定値を解析（ログ多め）
        //     var capSpec = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyCapture, DEF_HOTKEY_CAP);
        //     var ocrSpec = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyOcr, DEF_HOTKEY_OCR);
        //     var liveSpec = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyLive, DEF_HOTKEY_LIVE);
        //     var fixedSpec = HotkeyUtil.ParseOrDefault(Properties.Settings.Default.HotkeyCaptureFixed, DEF_HOTKEY_FIXED);

        //     Log.Debug($"Capture parsed: {HotkeyUtil.ToText(capSpec)}  (Key={capSpec.Key})", "Hotkey");
        //     Log.Debug($"OCR     parsed: {HotkeyUtil.ToText(ocrSpec)}  (Key={ocrSpec.Key})", "Hotkey");
        //     Log.Debug($"Live    parsed: {HotkeyUtil.ToText(liveSpec)}  (Key={liveSpec.Key})", "Hotkey");
        //     Log.Debug($"Fixed   parsed: {HotkeyUtil.ToText(fixedSpec)}  (Key={fixedSpec.Key})", "Hotkey");

        //     // 変換（intに）
        //     int capMods = 0, ocrMods = 0, liveMods = 0, fixedMods = 0;
        //     if ((capSpec.Mods & ModMask.Ctrl) != 0) capMods |= MOD_CONTROL;
        //     if ((capSpec.Mods & ModMask.Shift) != 0) capMods |= MOD_SHIFT;
        //     if ((capSpec.Mods & ModMask.Alt) != 0) capMods |= MOD_ALT;

        //     if ((ocrSpec.Mods & ModMask.Ctrl) != 0) ocrMods |= MOD_CONTROL;
        //     if ((ocrSpec.Mods & ModMask.Shift) != 0) ocrMods |= MOD_SHIFT;
        //     if ((ocrSpec.Mods & ModMask.Alt) != 0) ocrMods |= MOD_ALT;

        //     if ((liveSpec.Mods & ModMask.Ctrl) != 0) liveMods |= MOD_CONTROL;
        //     if ((liveSpec.Mods & ModMask.Shift) != 0) liveMods |= MOD_SHIFT;
        //     if ((liveSpec.Mods & ModMask.Alt) != 0) liveMods |= MOD_ALT;

        //     if ((fixedSpec.Mods & ModMask.Ctrl) != 0) fixedMods |= MOD_CONTROL;
        //     if ((fixedSpec.Mods & ModMask.Shift) != 0) fixedMods |= MOD_SHIFT;
        //     if ((fixedSpec.Mods & ModMask.Alt) != 0) fixedMods |= MOD_ALT;

        //     // 実登録（Win32直）
        //     int ok1 = RegisterHotKey(this.Handle, HOTKEY_ID_CAPTURE, capMods /* | MOD_NOREPEAT */, (int)capSpec.Key);
        //     if (ok1 == 0)
        //     {
        //         int err = Marshal.GetLastWin32Error();
        //         Log.Debug($"Register CAPTURE failed. mods={capMods}, vk={(Keys)capSpec.Key}, lastError=0x{err:X8}", "Hotkey");
        //     }
        //     else
        //     {
        //         Log.Debug($"Register CAPTURE success. mods={capMods}, vk={(Keys)capSpec.Key}", "Hotkey");
        //     }

        //     int ok2 = RegisterHotKey(this.Handle, HOTKEY_ID_OCR, ocrMods /* | MOD_NOREPEAT */, (int)ocrSpec.Key);
        //     if (ok2 == 0)
        //     {
        //         int err = Marshal.GetLastWin32Error();
        //         Log.Debug($"Register OCR failed. mods={ocrMods}, vk={(Keys)ocrSpec.Key}, lastError=0x{err:X8}", "Hotkey");
        //     }
        //     else
        //     {
        //         Log.Debug($"Register OCR success. mods={ocrMods}, vk={(Keys)ocrSpec.Key}", "Hotkey");
        //     }

        //     int ok3 = RegisterHotKey(this.Handle, HOTKEY_ID_LIVE, liveMods /* | MOD_NOREPEAT */, (int)liveSpec.Key);
        //     if (ok3 == 0)
        //     {
        //         int err = Marshal.GetLastWin32Error();
        //         Log.Debug($"Register LIVE failed. mods={liveMods}, vk={(Keys)liveSpec.Key}, lastError=0x{err:X8}", "Hotkey");
        //     }
        //     else
        //     {
        //         Log.Debug($"Register LIVE success. mods={liveMods}, vk={(Keys)liveSpec.Key}", "Hotkey");
        //     }
        //     int ok4 = RegisterHotKey(this.Handle, HOTKEY_ID_FIXED, fixedMods /* | MOD_NOREPEAT */, (int)fixedSpec.Key);
        //     if (ok4 == 0)
        //     {
        //         int err = Marshal.GetLastWin32Error();
        //         Log.Debug($"Register FIXED failed. mods={fixedMods}, vk={(Keys)fixedSpec.Key}, lastError=0x{err:X8}", "Hotkey");
        //     }
        //     else
        //     {
        //         Log.Debug($"Register FIXED success. mods={fixedMods}, vk={(Keys)fixedSpec.Key}", "Hotkey");
        //     }
        // }
    }
}
