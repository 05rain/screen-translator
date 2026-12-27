using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace ScreenTranslator.Interop
{
    public struct Hotkey : IEquatable<Hotkey>
    {
        public Hotkey(Keys modifiers, Keys key)
        {
            Modifiers = modifiers & Keys.Modifiers;
            Key = key & Keys.KeyCode;
        }

        public Keys Modifiers { get; }
        public Keys Key { get; }
        public bool IsEmpty => Key == Keys.None;

        public override string ToString()
        {
            if (IsEmpty) return "无";
            var parts = new List<string>();
            if (Modifiers.HasFlag(Keys.Control)) parts.Add("Ctrl");
            if (Modifiers.HasFlag(Keys.Shift)) parts.Add("Shift");
            if (Modifiers.HasFlag(Keys.Alt)) parts.Add("Alt");
            parts.Add(KeyName(Key));
            return string.Join("+", parts);
        }

        private static string KeyName(Keys key)
        {
            if (key >= Keys.D0 && key <= Keys.D9) return ((int)(key - Keys.D0)).ToString();
            switch (key)
            {
                case Keys.Oemtilde: return "`";
                case Keys.OemMinus: return "-";
                case Keys.Oemplus: return "=";
                case Keys.Oemcomma: return ",";
                case Keys.OemPeriod: return ".";
                case Keys.OemQuestion: return "/";
                case Keys.OemSemicolon: return ";";
                case Keys.OemQuotes: return "'";
                case Keys.OemOpenBrackets: return "[";
                case Keys.OemCloseBrackets: return "]";
                case Keys.OemPipe: return "\\";
                default: return key.ToString();
            }
        }

        public static Hotkey Parse(string text, Hotkey fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            var modifiers = Keys.None;
            var key = Keys.None;
            foreach (var raw in text.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                switch (raw.ToLowerInvariant())
                {
                    case "ctrl": case "control": modifiers |= Keys.Control; continue;
                    case "shift": modifiers |= Keys.Shift; continue;
                    case "alt": modifiers |= Keys.Alt; continue;
                }
                if (raw.Length == 1 && char.IsDigit(raw[0])) { key = Keys.D0 + (raw[0] - '0'); continue; }
                var symbol = new[] { Keys.Oemtilde, Keys.OemMinus, Keys.Oemplus, Keys.Oemcomma, Keys.OemPeriod, Keys.OemQuestion, Keys.OemSemicolon, Keys.OemQuotes, Keys.OemOpenBrackets, Keys.OemCloseBrackets, Keys.OemPipe }
                    .FirstOrDefault(k => KeyName(k) == raw);
                if (symbol != Keys.None) { key = symbol; continue; }
                if (Enum.TryParse(raw, true, out Keys parsed)) key = parsed;
                else return fallback;
            }
            return key == Keys.None ? fallback : new Hotkey(modifiers, key);
        }

        public bool Equals(Hotkey other) => Modifiers == other.Modifiers && Key == other.Key;
        public override bool Equals(object obj) => obj is Hotkey h && Equals(h);
        public override int GetHashCode() => (int)Modifiers ^ (int)Key;
    }

    /// <summary>Registers system-wide hotkeys on a message-only window.</summary>
    public sealed class HotkeyManager : NativeWindow, IDisposable
    {
        private readonly Dictionary<int, Action> _actions = new Dictionary<int, Action>();
        private int _nextId = 1;

        public HotkeyManager()
        {
            // HWND_MESSAGE parent: a hidden window that only receives messages.
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) });
        }

        /// <returns>False when another program already owns the combination.</returns>
        public bool Register(Hotkey hotkey, Action action)
        {
            if (hotkey.IsEmpty) return true;
            uint mods = NativeMethods.MOD_NOREPEAT;
            if (hotkey.Modifiers.HasFlag(Keys.Alt)) mods |= NativeMethods.MOD_ALT;
            if (hotkey.Modifiers.HasFlag(Keys.Control)) mods |= NativeMethods.MOD_CONTROL;
            if (hotkey.Modifiers.HasFlag(Keys.Shift)) mods |= NativeMethods.MOD_SHIFT;
            var id = _nextId++;
            if (!NativeMethods.RegisterHotKey(Handle, id, mods, (uint)hotkey.Key)) return false;
            _actions[id] = action;
            return true;
        }

        public void UnregisterAll()
        {
            foreach (var id in _actions.Keys) NativeMethods.UnregisterHotKey(Handle, id);
            _actions.Clear();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY && _actions.TryGetValue(m.WParam.ToInt32(), out var action))
            {
                action();
                return;
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            UnregisterAll();
            DestroyHandle();
        }
    }
}
