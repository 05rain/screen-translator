using System.Windows.Forms;
using ScreenTranslator.Interop;

namespace ScreenTranslator.UI
{
    /// <summary>Text box that records a key combination: press the shortcut, Backspace/Delete clears it.</summary>
    internal sealed class HotkeyBox : TextBox
    {
        private Hotkey _hotkey;

        public HotkeyBox()
        {
            ReadOnly = true;
            ShortcutsEnabled = false;
            BackColor = System.Drawing.SystemColors.Window;
            Cursor = Cursors.Hand;
        }

        public Hotkey Hotkey
        {
            get => _hotkey;
            set
            {
                _hotkey = value;
                Text = value.ToString();
            }
        }

        protected override bool IsInputKey(Keys keyData) => true;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            e.Handled = true;
            var key = e.KeyCode;
            if (key == Keys.Back || key == Keys.Delete)
            {
                Hotkey = default;
                return;
            }
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin) return;
            // Require a modifier (or a function key) so plain typing never triggers translations.
            if (e.Modifiers == Keys.None && !(key >= Keys.F1 && key <= Keys.F24)) return;
            Hotkey = new Hotkey(e.Modifiers, key);
        }
    }
}
