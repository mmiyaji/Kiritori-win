using System;
using System.Drawing;
using System.Windows.Forms;
using Kiritori.Helpers;

namespace Kiritori
{
    internal sealed class HotkeyCaptureDialog : Form, IMessageFilter
    {
        private readonly HotkeyCaptureSession _session;
        private readonly CaptureField _field;
        private readonly Label _error;
        private readonly Button _confirm;
        private bool _filterInstalled;
        internal string SelectedText => _session.CandidateText;

        internal HotkeyCaptureDialog(string current, Func<HotkeySpec, string> validate)
        {
            _session = new HotkeyCaptureSession(current, validate);
            Text = SR.T("Hotkey.Capture.Title", "Set shortcut");
            UiFont.Bind(this, 10f);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            MaximizeBox = false;
            ClientSize = new Size(420, 230);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = SystemColors.Window;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1,
                Padding = new Padding(20), RowCount = 5
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading = new Label
            {
                Text = SR.T("Hotkey.Capture.Prompt", "Press the key combination you want to use."),
                AutoSize = true, MaximumSize = new Size(380, 0), Margin = new Padding(0, 0, 0, 12)
            };
            _field = new CaptureField(this)
            {
                Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8),
                AccessibleName = SR.T("Hotkey.Capture.Field", "Shortcut input"),
                MinimumSize = new Size(260, 0), TabIndex = 0
            };
            var hint = new Label
            {
                Text = SR.T("Hotkey.Capture.Hint", "Tab: move focus   Esc: cancel"),
                AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 10)
            };
            _error = new Label
            {
                AutoSize = true, MaximumSize = new Size(380, 0),
                Margin = new Padding(0, 0, 0, 8), AccessibleRole = AccessibleRole.Alert
            };
            var actions = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
                Anchor = AnchorStyles.Right, Margin = new Padding(0), TabIndex = 1
            };
            _confirm = new Button
            {
                Text = SR.T("Hotkey.Capture.Confirm", "Confirm"),
                AutoSize = true, MinimumSize = new Size(96, 34), TabIndex = 0
            };
            _confirm.Click += (s, e) =>
            {
                if (_session.Revalidate()) DialogResult = DialogResult.OK;
                else UpdatePreview();
            };
            var cancel = new Button
            {
                Text = SR.T("Hotkey.Capture.Cancel", "Cancel"),
                AutoSize = true, MinimumSize = new Size(96, 34),
                DialogResult = DialogResult.Cancel, TabIndex = 1
            };
            foreach (var button in new[] { _confirm, cancel })
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = SettingsPalette.Border;
            }
            actions.Controls.Add(_confirm);
            actions.Controls.Add(cancel);
            CancelButton = cancel;
            // Enter is an assignable key while capturing. On the confirm
            // button, native keyboard activation works without an AcceptButton.
            layout.Controls.Add(heading, 0, 0);
            var fieldFrame = new SettingsFieldFrame(_field, null);
            fieldFrame.Dock = DockStyle.Fill;
            fieldFrame.Margin = new Padding(0, 0, 0, 8);
            layout.Controls.Add(fieldFrame, 0, 1);
            fieldFrame.AttachInput();
            layout.Controls.Add(hint, 0, 2);
            layout.Controls.Add(_error, 0, 3);
            layout.Controls.Add(actions, 0, 4);
            Controls.Add(layout);
            ActiveControl = _field;
            UpdatePreview();
        }

        protected override void OnShown(EventArgs e)
        {
            if (!_filterInstalled)
            {
                Application.AddMessageFilter(this);
                _filterInstalled = true;
            }
            ThemeColors.Refresh();
            ThemeColors.ApplyTree(this);
            ThemeColors.ApplyTitleBar(this);
            base.OnShown(e);
            _field.Focus();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _filterInstalled)
            {
                Application.RemoveMessageFilter(this);
                _filterInstalled = false;
            }
            base.Dispose(disposing);
        }

        public bool PreFilterMessage(ref Message m)
        {
            const int WM_HOTKEY = 0x0312;
            // Our registered global shortcut reaches MainApplication as
            // WM_HOTKEY rather than a keyboard event while the dialog is open.
            // Consume it without altering or re-registering global bindings.
            if (m.Msg != WM_HOTKEY || !(Control.FromHandle(m.HWnd) is MainApplication))
                return false;
            int id = m.WParam.ToInt32();
            if (id < 9001 || id > 9004) return false;
            if (_field.Focused && Form.ActiveForm == this)
                Offer(HotkeyCaptureSession.DecodeRegisteredHotkey(m.LParam));
            return true;
        }

        private void Offer(Keys keyData)
        {
            // The current implementation does not register Windows-key
            // combinations; never silently drop that modifier.
            if ((GetKeyState((int)Keys.LWin) & 0x8000) != 0 ||
                (GetKeyState((int)Keys.RWin) & 0x8000) != 0)
                return;
            if (_session.Offer(keyData)) UpdatePreview();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern short GetKeyState(int virtualKey);

        private void UpdatePreview()
        {
            _field.Text = _session.CandidateText;
            _field.SelectionStart = _field.TextLength;
            _confirm.Enabled = _session.CanConfirm;
            _error.Text = _session.Error ?? "";
            _error.Visible = !string.IsNullOrEmpty(_error.Text);
        }

        private sealed class CaptureField : TextBox
        {
            private readonly HotkeyCaptureDialog _dialog;
            internal CaptureField(HotkeyCaptureDialog dialog)
            {
                _dialog = dialog;
                ReadOnly = true;
                ShortcutsEnabled = false;
                ImeMode = ImeMode.Disable;
                BackColor = SystemColors.Window;
                Cursor = Cursors.Default;
            }
            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (HotkeyCaptureSession.IsNavigation(keyData))
                    return base.ProcessCmdKey(ref msg, keyData);
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0)
                    _dialog.Offer(keyData);
                return true;
            }
        }
    }
}
