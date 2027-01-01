using Kiritori.Helpers;
using Kiritori.Services.Logging;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Kiritori
{
    public partial class PrefForm
    {
        private bool _initLogTab;
        private RichTextBox _rtbLog;
        private ComboBox _cmbLogLevel; // display filter (backwards-compatible field/setting)
        private ComboBox _cmbCaptureLogLevel;
        private TextBox _txtLogSearch;
        private Button _btnClear, _btnPauseLog, _btnCopyLog;
        private CheckBox _chkAutoScroll;
        private Timer _logRefreshTimer;
        private LogLevel _viewLevel = LogLevel.Info;
        private bool _logPaused;
        private bool _logNeedsRedraw = true;
        private long _logClearSequence;
        private long _logCursor;
        private int _logRenderBatches;

        private readonly Queue<LogRenderedRecord> _logRendered = new Queue<LogRenderedRecord>();
        private struct LogRenderedRecord { public long Sequence; public int Length; public int Lines; }

        private static readonly LogLevel[] LogLevels =
        {
            LogLevel.Trace, LogLevel.Debug, LogLevel.Info, LogLevel.Warn, LogLevel.Error, LogLevel.Fatal, LogLevel.Off
        };

        private const int LogBatchMs = 100;
        private const int WM_SETREDRAW_LOG = 0x000B;
        private const int EM_GETFIRSTVISIBLELINE_LOG = 0x00CE;
        private const int EM_LINESCROLL_LOG = 0x00B6;
        private const int EM_GETSCROLLPOS_LOG = 0x04DD;
        private const int EM_SETSCROLLPOS_LOG = 0x04DE;
        [StructLayout(LayoutKind.Sequential)]
        private struct LogScrollPoint { public int X, Y; }
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendLogMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendLogScrollMessage(IntPtr hwnd, int msg, IntPtr wParam, ref LogScrollPoint point);

        private void InitLogTab()
        {
            _initLogTab = true;
            try
            {
                var root = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
                    Padding = new Padding(16, 6, 16, 12)
                };
                root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                var levels = NewLogToolbar();
                _cmbCaptureLogLevel = NewLogLevelCombo("cmbCaptureLogLevel");
                _cmbLogLevel = NewLogLevelCombo("cmbLogViewLevel");
                levels.Controls.Add(NewLogLevelGroup("Log.CaptureLevel", _cmbCaptureLogLevel));
                levels.Controls.Add(NewLogLevelGroup("Log.DisplayLevel", _cmbLogLevel));
                _cmbCaptureLogLevel.SelectedIndexChanged += CaptureLogLevelChanged;
                _cmbLogLevel.SelectedIndexChanged += DisplayLogLevelChanged;

                var search = new TableLayoutPanel
                {
                    Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1,
                    Margin = new Padding(0, 0, 0, 6), Padding = new Padding(0)
                };
                search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var searchLabel = NewLogLabel("Log.Search");
                _txtLogSearch = new TextBox { Name = "txtLogSearch", Dock = DockStyle.Fill, Margin = new Padding(6, 0, 0, 0) };
                _txtLogSearch.AccessibleName = SR.T("Log.Search");
                _txtLogSearch.TextChanged += (s, e) => _logNeedsRedraw = true;
                search.Controls.Add(searchLabel, 0, 0);
                search.Controls.Add(_txtLogSearch, 1, 0);

                var actions = NewLogToolbar();
                _btnPauseLog = NewLogButton("btnPauseLog", "Log.Pause");
                _btnPauseLog.Click += (s, e) =>
                {
                    _logPaused = !_logPaused;
                    SetLogPauseText();
                    UpdateLogActivity();
                };
                _btnCopyLog = NewLogButton("btnCopyLog", "Log.Copy");
                _btnCopyLog.Click += (s, e) => CopyLogView();
                _btnClear = NewLogButton("btnClearLog", "Text.ClearView");
                _btnClear.Click += (s, e) => ClearLogView();
                _chkAutoScroll = new CheckBox
                {
                    Name = "chkLogAutoScroll", Text = SR.T("Text.AutoScrollToLatest"), AutoSize = true,
                    Tag = "loc:Text.AutoScrollToLatest", Anchor = AnchorStyles.Left, Margin = new Padding(4, 6, 0, 3)
                };
                _chkAutoScroll.CheckedChanged += AutoScrollLogChanged;
                actions.Controls.AddRange(new Control[] { _btnPauseLog, _btnCopyLog, _btnClear, _chkAutoScroll });

                _rtbLog = new RichTextBox
                {
                    Name = "rtbLog", Dock = DockStyle.Fill, ReadOnly = true, DetectUrls = false,
                    WordWrap = false, HideSelection = false, BorderStyle = BorderStyle.FixedSingle,
                    Margin = new Padding(0), BackColor = SystemColors.Window,
                    Font = new Font("Consolas", 9.0f, FontStyle.Regular, GraphicsUnit.Point),
                    AccessibleName = SR.T("Log.Output")
                };

                root.Controls.Add(levels, 0, 0);
                root.Controls.Add(search, 0, 1);
                root.Controls.Add(actions, 0, 2);
                root.Controls.Add(_rtbLog, 0, 3);
                tabLogs.Controls.Add(root);

                var settings = Properties.Settings.Default;
                if (!Enum.TryParse(settings.LogViewLevel, true, out _viewLevel) || !Enum.IsDefined(typeof(LogLevel), _viewLevel))
                    _viewLevel = LogLevel.Info;
                _cmbLogLevel.SelectedIndex = IndexOfLogLevel(_viewLevel);
                var collector = Log.GetCurrentOptions();
                _cmbCaptureLogLevel.SelectedIndex = IndexOfLogLevel(collector.Enabled ? collector.MinLevel : LogLevel.Off);
                _chkAutoScroll.Checked = settings.LogViewAutoScroll;
                _btnCopyLog.Enabled = false;
                UpdateLogTooltips();

                _logRefreshTimer = new Timer { Interval = LogBatchMs };
                _logRefreshTimer.Tick += (s, e) => RenderLogView();
                tabControl.SelectedIndexChanged += LogVisibilityChanged;
                tabLogs.VisibleChanged += LogVisibilityChanged;
                _rtbLog.HandleCreated += LogVisibilityChanged;
                _rtbLog.VisibleChanged += LogVisibilityChanged;
                Shown += LogVisibilityChanged;
                VisibleChanged += LogVisibilityChanged;
                Resize += LogVisibilityChanged;
                SR.CultureChanged += UpdateLogTooltips;
            }
            finally { _initLogTab = false; }

            // No per-record UI subscriber. The shared sink captures even when
            // preferences are closed; a visible timer consumes one batch.
            UpdateLogActivity();
        }

        private static FlowLayoutPanel NewLogToolbar() => new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true, Padding = new Padding(0), Margin = new Padding(0, 0, 0, 6)
        };

        private static Label NewLogLabel(string key) => new Label
        {
            Text = SR.T(key), Tag = "loc:" + key, AutoSize = true,
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 5, 0, 3)
        };

        private static FlowLayoutPanel NewLogLevelGroup(string key, Control combo)
        {
            var group = new FlowLayoutPanel
            {
                AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0, 0, 12, 2), Padding = new Padding(0)
            };
            group.Controls.Add(NewLogLabel(key));
            group.Controls.Add(combo);
            return group;
        }

        private static ComboBox NewLogLevelCombo(string name)
        {
            var combo = new ComboBox
            {
                Name = name, DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 92, Margin = new Padding(6, 0, 0, 0)
            };
            foreach (var level in LogLevels) combo.Items.Add(LevelShort(level));
            return combo;
        }

        private static Button NewLogButton(string name, string key) => new SettingsActionButton
        {
            Name = name, Text = SR.T(key), Tag = "loc:" + key, AutoSize = true,
            Margin = new Padding(0, 0, 6, 0)
        };

        private static int IndexOfLogLevel(LogLevel level)
        {
            var index = Array.IndexOf(LogLevels, level);
            return index >= 0 ? index : Array.IndexOf(LogLevels, LogLevel.Info);
        }

        private static LogLevel SelectedLevel(ComboBox combo) =>
            combo.SelectedIndex >= 0 && combo.SelectedIndex < LogLevels.Length
                ? LogLevels[combo.SelectedIndex] : LogLevel.Info;

        private static string LevelShort(LogLevel level) => level.ToString().ToUpperInvariant();

        private void CaptureLogLevelChanged(object sender, EventArgs e)
        {
            if (_initLogTab || _loadingUi) return;
            var level = SelectedLevel(_cmbCaptureLogLevel);
            var settings = Properties.Settings.Default;
            var oldEnabled = settings.LogEnabled;
            var oldLevel = settings.LogMinLevel;
            var opt = Log.GetCurrentOptions();
            settings.LogEnabled = level != LogLevel.Off;
            settings.LogMinLevel = (int)level;
            if (PersistSettingsOnly(nameof(settings.LogEnabled), nameof(settings.LogMinLevel)))
            {
                opt.Enabled = level != LogLevel.Off;
                opt.MinLevel = level;
                Log.Configure(opt);
            }
            else
            {
                settings.LogEnabled = oldEnabled;
                settings.LogMinLevel = oldLevel;
                _initLogTab = true;
                try { _cmbCaptureLogLevel.SelectedIndex = IndexOfLogLevel(opt.Enabled ? opt.MinLevel : LogLevel.Off); }
                finally { _initLogTab = false; }
                ShowLogPreferenceFailure();
            }
        }

        private void DisplayLogLevelChanged(object sender, EventArgs e)
        {
            if (_initLogTab || _loadingUi) return;
            var selected = SelectedLevel(_cmbLogLevel);
            var settings = Properties.Settings.Default;
            var old = settings.LogViewLevel;
            settings.LogViewLevel = selected.ToString();
            if (PersistSettingsOnly(nameof(settings.LogViewLevel)))
            {
                _viewLevel = selected;
                _logNeedsRedraw = true;
            }
            else
            {
                settings.LogViewLevel = old;
                _initLogTab = true;
                try { _cmbLogLevel.SelectedIndex = IndexOfLogLevel(_viewLevel); }
                finally { _initLogTab = false; }
                ShowLogPreferenceFailure();
            }
        }

        private void AutoScrollLogChanged(object sender, EventArgs e)
        {
            if (_initLogTab || _loadingUi) return;
            var settings = Properties.Settings.Default;
            bool old = settings.LogViewAutoScroll;
            settings.LogViewAutoScroll = _chkAutoScroll.Checked;
            if (!PersistSettingsOnly(nameof(settings.LogViewAutoScroll)))
            {
                settings.LogViewAutoScroll = old;
                _initLogTab = true;
                try { _chkAutoScroll.Checked = old; }
                finally { _initLogTab = false; }
                ShowLogPreferenceFailure();
            }
            if (CanRenderLogs && _chkAutoScroll.Checked) ScrollLogToLatest();
        }

        private void ShowLogPreferenceFailure() => MessageBox.Show(this, SR.T("Log.SaveFailed"), SR.T("Tab.Logs"),
            MessageBoxButtons.OK, MessageBoxIcon.Warning);

        private void SetLogPauseText()
        {
            var key = _logPaused ? "Log.Resume" : "Log.Pause";
            _btnPauseLog.Tag = "loc:" + key;
            _btnPauseLog.Text = SR.T(key);
        }

        private void UpdateLogTooltips()
        {
            if (IsDisposed || Disposing || _txtLogSearch == null) return;
            if (IsHandleCreated && InvokeRequired)
            {
                try { BeginInvoke((Action)UpdateLogTooltips); } catch (InvalidOperationException) { }
                return;
            }
            _txtLogSearch.AccessibleName = SR.T("Log.Search");
            _rtbLog.AccessibleName = SR.T("Log.Output");
            _cmbCaptureLogLevel.AccessibleName = SR.T("Log.CaptureLevel");
            _cmbLogLevel.AccessibleName = SR.T("Log.DisplayLevel");
            if (toolTip1 == null) return;
            toolTip1.SetToolTip(_cmbCaptureLogLevel, SR.T("Log.CaptureTip"));
            toolTip1.SetToolTip(_cmbLogLevel, SR.T("Log.DisplayTip"));
            toolTip1.SetToolTip(_txtLogSearch, SR.T("Log.SearchTip"));
            toolTip1.SetToolTip(_btnPauseLog, SR.T("Log.PauseTip"));
            toolTip1.SetToolTip(_btnCopyLog, SR.T("Log.CopyTip"));
            toolTip1.SetToolTip(_btnClear, SR.T("Log.ClearTip"));
        }

        private bool CanRenderLogs => !_logPaused && !IsDisposed && !Disposing && Visible &&
            WindowState != FormWindowState.Minimized && tabControl.SelectedTab == tabLogs &&
            _rtbLog != null && _rtbLog.IsHandleCreated && _rtbLog.Visible;

        private void LogVisibilityChanged(object sender, EventArgs e) => UpdateLogActivity();

        private void UpdateLogActivity()
        {
            if (_logRefreshTimer == null) return;
            if (CanRenderLogs) _logRefreshTimer.Start();
            else _logRefreshTimer.Stop();
        }

        // Explicit writes may still use this API; rendering remains entirely
        // cursor-based, regardless of which thread produced the record.
        public void AppendLog(LogLevel level, string message) =>
            LogViewSharedBuffer.Add(DateTime.Now, level, message);

        private void ClearLogView()
        {
            // Clear only this view. The shared ring and disk logs are not
            // touched; hidden/pause/filter refreshes cannot resurrect records
            // cleared in this view.
            _logClearSequence = LogViewSharedBuffer.LatestSequence;
            _logCursor = _logClearSequence;
            _logRendered.Clear();
            _rtbLog.Clear();
            _btnCopyLog.Enabled = false;
        }

        private string GetLogCopyText() => _rtbLog.SelectionLength > 0 ? _rtbLog.SelectedText : _rtbLog.Text;

        private void CopyLogView()
        {
            var text = GetLogCopyText();
            if (string.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (Exception ex)
            {
                Log.Debug("Could not copy logs: " + ex.Message, "Preferences");
                MessageBox.Show(this, SR.T("Log.CopyFailed"), SR.T("Tab.Logs"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ScrollLogToLatest()
        {
            _rtbLog.SelectionStart = _rtbLog.TextLength;
            _rtbLog.SelectionLength = 0;
            _rtbLog.ScrollToCaret();
        }

        private void RenderLogView()
        {
            if (!CanRenderLogs) { UpdateLogActivity(); return; }
            bool rebuild = _logNeedsRedraw;
            var batch = LogViewSharedBuffer.ReadAfter(rebuild ? _logClearSequence : Math.Max(_logCursor, _logClearSequence));
            var content = new StringBuilder();
            int trim = 0, trimLines = 0;
            if (rebuild) _logRendered.Clear();
            else
                while (_logRendered.Count > 0 && _logRendered.Peek().Sequence < batch.FirstSequence)
                {
                    var expired = _logRendered.Dequeue();
                    trim += expired.Length;
                    trimLines += expired.Lines;
                }

            string query = _txtLogSearch.Text.Trim();
            var timestampFormat = Log.GetCurrentOptions().TimestampFormat;
            foreach (var item in batch.Items)
            {
                if (_viewLevel == LogLevel.Off || item.Level < _viewLevel || item.Level == LogLevel.Off) continue;
                var line = FormatLogLine(item, timestampFormat);
                if (query.Length != 0 && line.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                content.Append(line);
                int lines = 0;
                foreach (char c in line) if (c == '\n') lines++;
                _logRendered.Enqueue(new LogRenderedRecord { Sequence = item.Sequence, Length = line.Length, Lines = lines });
            }
            _logCursor = batch.LatestSequence;
            _logNeedsRedraw = false;
            if (!rebuild && trim == 0 && content.Length == 0) return;

            var scroll = new LogScrollPoint();
            var handle = _rtbLog.Handle;
            var start = _rtbLog.SelectionStart;
            var selectionLength = _rtbLog.SelectionLength;
            int firstVisibleLine = 0;
            if (!_chkAutoScroll.Checked)
            {
                SendLogScrollMessage(handle, EM_GETSCROLLPOS_LOG, IntPtr.Zero, ref scroll);
                firstVisibleLine = SendLogMessage(handle, EM_GETFIRSTVISIBLELINE_LOG, IntPtr.Zero, IntPtr.Zero).ToInt32();
            }
            SendLogMessage(handle, WM_SETREDRAW_LOG, IntPtr.Zero, IntPtr.Zero);
            try
            {
                if (rebuild) _rtbLog.Text = content.ToString();
                else
                {
                    if (trim > 0)
                    {
                        // EM_REPLACESEL is ignored by a read-only RichEdit.
                        _rtbLog.ReadOnly = false;
                        try
                        {
                            _rtbLog.Select(0, Math.Min(trim, _rtbLog.TextLength));
                            _rtbLog.SelectedText = string.Empty;
                        }
                        finally { _rtbLog.ReadOnly = true; }
                    }
                    if (content.Length > 0) _rtbLog.AppendText(content.ToString());
                }
                if (_chkAutoScroll.Checked) ScrollLogToLatest();
                else
                {
                    start = Math.Max(0, Math.Min(_rtbLog.TextLength, start - trim));
                    _rtbLog.Select(start, Math.Min(selectionLength, _rtbLog.TextLength - start));
                    SendLogScrollMessage(handle, EM_SETSCROLLPOS_LOG, IntPtr.Zero, ref scroll);
                    if (trimLines > 0)
                    {
                        // Keep the same surviving reading line when the ring
                        // evicts records ahead of the viewport.
                        int nowVisible = SendLogMessage(handle, EM_GETFIRSTVISIBLELINE_LOG, IntPtr.Zero, IntPtr.Zero).ToInt32();
                        int target = Math.Max(0, firstVisibleLine - trimLines);
                        SendLogMessage(handle, EM_LINESCROLL_LOG, IntPtr.Zero, new IntPtr(target - nowVisible));
                    }
                }
                _btnCopyLog.Enabled = _rtbLog.TextLength > 0;
                _logRenderBatches++;
            }
            finally
            {
                SendLogMessage(handle, WM_SETREDRAW_LOG, new IntPtr(1), IntPtr.Zero);
                _rtbLog.Invalidate();
            }
        }

        private static string FormatLogLine(LogItem item, string format)
        {
            if (string.IsNullOrWhiteSpace(format)) format = "HH:mm:ss.fff";
            string timestamp;
            try { timestamp = item.Time.ToString(format, CultureInfo.InvariantCulture); }
            catch (FormatException) { timestamp = item.Time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture); }
            timestamp = NormalizeLogText(timestamp);
            var message = NormalizeLogText(item.Message ?? string.Empty);
            return timestamp + "\t" + LevelShort(item.Level) + "\t" + message +
                (message.EndsWith("\n", StringComparison.Ordinal) ? "" : "\n");
        }

        private static string NormalizeLogText(string text) =>
            text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\0', '\uFFFD');

        private void DisposeLogTab()
        {
            if (_logRefreshTimer == null) return;
            tabControl.SelectedIndexChanged -= LogVisibilityChanged;
            tabLogs.VisibleChanged -= LogVisibilityChanged;
            _rtbLog.HandleCreated -= LogVisibilityChanged;
            _rtbLog.VisibleChanged -= LogVisibilityChanged;
            Shown -= LogVisibilityChanged;
            VisibleChanged -= LogVisibilityChanged;
            Resize -= LogVisibilityChanged;
            SR.CultureChanged -= UpdateLogTooltips;
            _logRefreshTimer.Stop();
            _logRefreshTimer.Dispose();
            _logRefreshTimer = null;
            _logRendered.Clear();
        }
    }
}
