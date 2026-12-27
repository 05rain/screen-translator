using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ScreenTranslator.Interop;

namespace ScreenTranslator.Capture
{
    /// <summary>
    /// Full-screen picker over a frozen screenshot of one monitor: drag to select, Enter/Space for the whole
    /// screen, Esc or right-click to cancel.
    /// </summary>
    internal sealed class RegionSelectorForm : Form
    {
        private readonly Bitmap _screenshot;
        private readonly Rectangle _screenBounds;
        private readonly string _hint;
        private Point? _start;
        private Rectangle _selection;

        public RegionSelectorForm(Rectangle screenBounds, Bitmap screenshot, string hint)
        {
            _screenBounds = screenBounds;
            _screenshot = screenshot;
            _hint = hint;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            Bounds = screenBounds;
            Cursor = Cursors.Cross;
            KeyPreview = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        /// <summary>The chosen area in screen coordinates.</summary>
        public Rectangle SelectedRegion { get; private set; }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = _screenBounds;
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(_screenshot, 0, 0);
            using (var dim = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
            using (var outside = new Region(ClientRectangle))
            {
                if (_selection.Width > 0 && _selection.Height > 0) outside.Exclude(_selection);
                g.FillRegion(dim, outside);
            }

            if (_selection.Width > 0 && _selection.Height > 0)
            {
                using (var pen = new Pen(Color.FromArgb(59, 130, 246), 2f))
                    g.DrawRectangle(pen, _selection);
                DrawLabel(g, $"{_selection.Width} × {_selection.Height}", new Point(_selection.Left, Math.Max(0, _selection.Top - 30)));
            }
            else
            {
                DrawLabel(g, _hint, new Point(-1, 24));
            }
        }

        private void DrawLabel(Graphics g, string text, Point at)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var font = new Font("Microsoft YaHei UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var size = g.MeasureString(text, font);
                var x = at.X < 0 ? (ClientSize.Width - size.Width) / 2 - 12 : at.X;
                var rect = new RectangleF(x, at.Y, size.Width + 24, size.Height + 10);
                using (var bg = new SolidBrush(Color.FromArgb(225, 17, 24, 39)))
                    g.FillRectangle(bg, rect);
                using (var fg = new SolidBrush(Color.White))
                    g.DrawString(text, font, fg, rect.X + 12, rect.Y + 5);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }
            if (e.Button == MouseButtons.Left) _start = e.Location;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_start == null) return;
            var s = _start.Value;
            _selection = Rectangle.FromLTRB(Math.Min(s.X, e.X), Math.Min(s.Y, e.Y), Math.Max(s.X, e.X), Math.Max(s.Y, e.Y));
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || _start == null) return;
            _start = null;
            if (_selection.Width < 8 || _selection.Height < 8)
            {
                _selection = Rectangle.Empty;
                Invalidate();
                return;
            }
            Accept(_selection);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape)
            {
                DialogResult = DialogResult.Cancel;
                Close();
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                Accept(ClientRectangle);
            }
        }

        private void Accept(Rectangle clientRect)
        {
            SelectedRegion = new Rectangle(_screenBounds.X + clientRect.X, _screenBounds.Y + clientRect.Y, clientRect.Width, clientRect.Height);
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_DPICHANGED) return;
            base.WndProc(ref m);
        }
    }
}
