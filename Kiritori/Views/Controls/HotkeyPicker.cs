using System;
using System.Windows.Forms;
using Kiritori.Helpers;

namespace Kiritori
{
    // Preserve the existing native textbox and the Preferences binding contract.
    // The displayed value changes only after explicit confirmation in the dialog.
    internal class HotkeyPicker : TextBox
    {
        public HotkeySpec Value { get; private set; }
        public event EventHandler HotkeyPicked;
        internal Func<HotkeySpec, string> ValidateCandidate { get; set; }
        private bool _dialogOpen;

        public HotkeyPicker()
        {
            ReadOnly = true;
            ShortcutsEnabled = false;
            TabStop = true;
            Dock = DockStyle.Fill;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
        }

        public void SetFromText(string text, HotkeySpec fallback)
        {
            Value = HotkeyUtil.ParseOrDefault(text, fallback);
            Text = HotkeyUtil.ToText(Value);
        }

        // The existing field remains focusable via Tab; Enter or Space opens
        // editing, rather than treating navigation itself as a changed binding.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Enter || keyData == Keys.Space)
            {
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0) OpenPicker();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button == MouseButtons.Left) OpenPicker();
        }

        internal void OpenPicker()
        {
            if (_dialogOpen || !Enabled || IsDisposed || Value == null) return;
            _dialogOpen = true;
            try
            {
                if (ShowPicker(FindForm(), Text, ValidateCandidate, out var selected) &&
                    !string.Equals(Text, selected, StringComparison.OrdinalIgnoreCase) &&
                    HotkeyUtil.TryParse(selected, out var value))
                {
                    Value = value;
                    Text = selected;
                    HotkeyPicked?.Invoke(this, EventArgs.Empty);
                }
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        internal static bool ShowPicker(IWin32Window owner, string current,
            Func<HotkeySpec, string> validate, out string selected)
        {
            using (var dialog = new HotkeyCaptureDialog(current, validate))
            {
                selected = current;
                var result = owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
                if (result != DialogResult.OK) return false;
                selected = dialog.SelectedText;
                return true;
            }
        }
    }
}
