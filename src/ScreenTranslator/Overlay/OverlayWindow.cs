using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ScreenTranslator.Interop;

namespace ScreenTranslator.Overlay
{
    /// <summary>
    /// Borderless per-pixel-alpha window that sits exactly over the translated region.
    /// Interactive overlays (one-off translations) close on click/Esc; passive overlays (auto mode) let every
    /// click through and are excluded from screen capture so they never get OCR'd themselves.
    /// </summary>
    internal sealed class OverlayWindow : Form
    {
        private readonly bool _interactive;
        private readonly Rectangle _region;
        private OverlayContent _content = new OverlayContent();
        private int _opacity;

        public OverlayWindow(Rectangle region, bool interactive, int opacityPercent)
        {
            _region = region;
            _interactive = interactive;
            _opacity = opacityPercent;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = region;
            TopMost = true;
            KeyPreview = true;

            if (interactive)
            {
                var menu = new ContextMenuStrip();
                menu.Items.Add("复制译文", null, (s, e) => CopyText(true));
                menu.Items.Add("复制原文", null, (s, e) => CopyText(false));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("关闭 (Esc)", null, (s, e) => Close());
                ContextMenuStrip = menu;
            }
        }

        /// <summary>False when Windows is older than 10 2004 and cannot hide the overlay from captures.</summary>
        public bool ExcludedFromCapture { get; private set; }

        public Rectangle ScreenRegion => _region;

        public OverlayContent Content => _content;

        protected override bool ShowWithoutActivation => !_interactive;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
                if (!_interactive) cp.ExStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!_interactive)
                ExcludedFromCapture = NativeMethods.SetWindowDisplayAffinity(Handle, NativeMethods.WDA_EXCLUDEFROMCAPTURE);
            Redraw();
        }

        public void SetContent(OverlayContent content)
        {
            _content = content ?? new OverlayContent();
            Redraw();
        }

        public void SetStatus(string status, StatusKind kind)
        {
            _content.Status = status;
            _content.StatusKind = kind;
            Redraw();
        }

        public void SetOpacity(int opacityPercent)
        {
            _opacity = opacityPercent;
            Redraw();
        }

        private void Redraw()
        {
            if (!IsHandleCreated || IsDisposed) return;
            using (var bmp = OverlayRenderer.Render(_region.Size, _content, _opacity, _interactive))
                Apply(bmp);
        }

        private void Apply(Bitmap bmp)
        {
            var screenDc = NativeMethods.GetDC(IntPtr.Zero);
            var memDc = NativeMethods.CreateCompatibleDC(screenDc);
            var hBitmap = IntPtr.Zero;
            var old = IntPtr.Zero;
            try
            {
                hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
                old = NativeMethods.SelectObject(memDc, hBitmap);
                var size = new NativeMethods.SIZE(bmp.Width, bmp.Height);
                var src = new NativeMethods.POINT(0, 0);
                var dst = new NativeMethods.POINT(_region.Left, _region.Top);
                var blend = new NativeMethods.BLENDFUNCTION
                {
                    BlendOp = NativeMethods.AC_SRC_OVER,
                    SourceConstantAlpha = 255,
                    AlphaFormat = NativeMethods.AC_SRC_ALPHA,
                };
                NativeMethods.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, NativeMethods.ULW_ALPHA);
            }
            finally
            {
                NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
                if (hBitmap != IntPtr.Zero)
                {
                    NativeMethods.SelectObject(memDc, old);
                    NativeMethods.DeleteObject(hBitmap);
                }
                NativeMethods.DeleteDC(memDc);
            }
        }

        private void CopyText(bool translations)
        {
            var text = string.Join(Environment.NewLine, _content.Blocks
                .Select(b => translations ? b.Translation ?? b.Text : b.Text)
                .Where(t => !string.IsNullOrWhiteSpace(t)));
            if (text.Length > 0) Clipboard.SetText(text);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!_interactive) return;
            if (e.KeyCode == Keys.Escape) Close();
            else if (e.KeyCode == Keys.C && e.Control) CopyText(true);
            else if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey)
            {
                if (_content.HideTranslations) return;
                _content.HideTranslations = true;
                Redraw();
            }
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            base.OnKeyUp(e);
            if (_interactive && _content.HideTranslations && (e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.ControlKey))
            {
                _content.HideTranslations = false;
                Redraw();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_interactive && e.Button == MouseButtons.Left) Close();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Leaving the overlay (Alt+Tab, clicking the taskbar) dismisses a one-off translation.
            if (_interactive && (ContextMenuStrip == null || !ContextMenuStrip.Visible)) BeginInvoke(new Action(() => { if (!IsDisposed && !ContainsFocus && !(ContextMenuStrip?.Visible ?? false)) Close(); }));
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void WndProc(ref Message m)
        {
            // The overlay must keep its exact physical-pixel bounds; ignore DPI-change rescaling.
            if (m.Msg == NativeMethods.WM_DPICHANGED) return;
            base.WndProc(ref m);
        }
    }
}
