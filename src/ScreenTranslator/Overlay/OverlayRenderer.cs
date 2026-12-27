using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using ScreenTranslator.Capture;
using ScreenTranslator.Core.Text;

namespace ScreenTranslator.Overlay
{
    internal enum StatusKind
    {
        None,
        Busy,
        Info,
        Error,
    }

    internal sealed class OverlayContent
    {
        public IReadOnlyList<TextBlock> Blocks = new TextBlock[0];
        /// <summary>Pixels the blocks were recognized from; used to match each block's background and text colour.</summary>
        public PixelBuffer Source;
        public string Status;
        public StatusKind StatusKind;
        public bool ShowFrame;
        /// <summary>While true only the frame and status are drawn, so the original text is visible.</summary>
        public bool HideTranslations;
    }

    /// <summary>Paints translations over the region into a premultiplied 32-bit bitmap for a layered window.</summary>
    internal static class OverlayRenderer
    {
        private static readonly string FontFamilyName = PickFont();
        private static readonly Color Accent = Color.FromArgb(37, 99, 235);

        private static string PickFont()
        {
            using (var fonts = new InstalledFontCollection())
            {
                var installed = new HashSet<string>(fonts.Families.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var name in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI", "Arial" })
                    if (installed.Contains(name)) return name;
            }
            return FontFamily.GenericSansSerif.Name;
        }

        public static Bitmap Render(Size size, OverlayContent content, int opacityPercent, bool interactive)
        {
            var bmp = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                // Layered windows only receive mouse input on non-transparent pixels; an almost invisible fill
                // makes the whole region clickable (click to close) without visibly dimming it.
                if (interactive)
                    using (var hit = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) g.FillRectangle(hit, 0, 0, size.Width, size.Height);

                if (!content.HideTranslations)
                {
                    var alpha = (int)Math.Round(255 * Math.Max(0.4, Math.Min(1.0, opacityPercent / 100.0)));
                    foreach (var block in content.Blocks.Where(b => !string.IsNullOrWhiteSpace(b.Translation)))
                        DrawBlock(g, size, block, content.Source, alpha);
                }

                if (content.ShowFrame)
                {
                    using (var pen = new Pen(Color.FromArgb(200, Accent), 2f) { DashStyle = DashStyle.Dash })
                        g.DrawRectangle(pen, 1, 1, size.Width - 3, size.Height - 3);
                }

                if (!string.IsNullOrEmpty(content.Status) && content.StatusKind != StatusKind.None)
                    DrawStatus(g, size, content.Status, content.StatusKind);
            }
            return bmp;
        }

        private static void DrawBlock(Graphics g, Size canvas, TextBlock block, PixelBuffer source, int alpha)
        {
            var rect = RectangleF.FromLTRB((float)block.Bounds.X - 2, (float)block.Bounds.Y - 1, (float)block.Bounds.Right + 2, (float)block.Bounds.Bottom + 1);
            var (background, foreground) = SampleColors(source, block.Bounds);
            var lineHeight = (float)block.LineHeight;

            using (var format = new StringFormat(StringFormat.GenericTypographic) { Trimming = StringTrimming.None })
            {
                format.FormatFlags &= ~StringFormatFlags.NoWrap;
                var (font, measured, layoutWidth) = FitFont(g, block.Translation, rect, lineHeight, canvas.Width, format);
                using (font)
                {
                    var drawRect = new RectangleF(rect.X, rect.Y, Math.Max(rect.Width, layoutWidth + 4), Math.Max(rect.Height, measured.Height + 2));
                    if (drawRect.Right > canvas.Width) drawRect.X = Math.Max(0, canvas.Width - drawRect.Width);

                    using (var path = RoundedRect(drawRect, Math.Min(4f, lineHeight / 4)))
                    using (var bg = new SolidBrush(Color.FromArgb(alpha, background)))
                        g.FillPath(bg, path);

                    var textRect = new RectangleF(drawRect.X + 2, drawRect.Y + Math.Max(0, (drawRect.Height - measured.Height) / 2), drawRect.Width - 4, measured.Height + 2);
                    using (var fg = new SolidBrush(Color.FromArgb(255, foreground)))
                        g.DrawString(block.Translation, font, fg, textRect, format);
                }
            }
        }

        /// <summary>
        /// Starts near the original text size and shrinks until the translation fits the original box; single-line
        /// boxes may first grow sideways a little, which reads better than tiny text.
        /// </summary>
        private static (Font font, SizeF size, float width) FitFont(Graphics g, string text, RectangleF rect, float lineHeight, int canvasWidth, StringFormat format)
        {
            var start = Math.Max(10f, Math.Min(48f, lineHeight * 0.82f));
            var widths = new List<float> { rect.Width - 4 };
            var maxWidth = Math.Min(canvasWidth - rect.X, rect.Width * 1.6f);
            if (rect.Height < lineHeight * 1.6f && maxWidth > rect.Width) widths.Add(maxWidth - 4);

            foreach (var width in widths)
            {
                for (var size = start; size >= 9f; size -= 1f)
                {
                    if (width == widths[widths.Count - 1] || size >= start * 0.85f)
                    {
                        var font = new Font(FontFamilyName, size, FontStyle.Regular, GraphicsUnit.Pixel);
                        var measured = g.MeasureString(text, font, new SizeF(Math.Max(10, width), 10000), format);
                        if (measured.Height <= rect.Height + 2 && measured.Width <= width + 1) return (font, measured, width);
                        font.Dispose();
                    }
                }
            }
            var fallback = new Font(FontFamilyName, 9f, FontStyle.Regular, GraphicsUnit.Pixel);
            var w = widths[widths.Count - 1];
            return (fallback, g.MeasureString(text, fallback, new SizeF(Math.Max(10, w), 10000), format), w);
        }

        /// <summary>Background = most common colour on the box edge; text = the colour inside that differs most from it.</summary>
        private static (Color background, Color foreground) SampleColors(PixelBuffer source, Box box)
        {
            if (source == null) return (Color.White, Color.Black);
            var x0 = (int)Math.Floor(box.X) - 2;
            var y0 = (int)Math.Floor(box.Y) - 2;
            var x1 = (int)Math.Ceiling(box.Right) + 2;
            var y1 = (int)Math.Ceiling(box.Bottom) + 2;

            var edge = new List<Color>();
            var stepX = Math.Max(1, (x1 - x0) / 40);
            var stepY = Math.Max(1, (y1 - y0) / 10);
            for (var x = x0; x <= x1; x += stepX)
            {
                edge.Add(source.Get(x, y0));
                edge.Add(source.Get(x, y1));
            }
            for (var y = y0; y <= y1; y += stepY)
            {
                edge.Add(source.Get(x0, y));
                edge.Add(source.Get(x1, y));
            }
            var background = edge
                .GroupBy(c => Color.FromArgb(c.R & 0xF0, c.G & 0xF0, c.B & 0xF0))
                .OrderByDescending(grp => grp.Count())
                .First()
                .Aggregate(new int[4], (acc, c) => { acc[0] += c.R; acc[1] += c.G; acc[2] += c.B; acc[3]++; return acc; }, acc => Color.FromArgb(acc[0] / acc[3], acc[1] / acc[3], acc[2] / acc[3]));

            Color best = background;
            var bestDistance = 0;
            var inner = Math.Max(1, (x1 - x0) * (y1 - y0) / 1500);
            var i = 0;
            for (var y = y0 + 2; y < y1 - 2; y++)
            {
                for (var x = x0 + 2; x < x1 - 2; x++)
                {
                    if (i++ % inner != 0) continue;
                    var c = source.Get(x, y);
                    var d = Distance(c, background);
                    if (d > bestDistance) { bestDistance = d; best = c; }
                }
            }

            var foreground = best;
            if (bestDistance < 120) foreground = Luminance(background) > 0.55 ? Color.FromArgb(20, 20, 20) : Color.FromArgb(245, 245, 245);
            return (background, foreground);
        }

        private static int Distance(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

        private static double Luminance(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;

        private static void DrawStatus(Graphics g, Size canvas, string text, StatusKind kind)
        {
            using (var font = new Font(FontFamilyName, 13f, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var maxWidth = Math.Max(120, Math.Min(canvas.Width - 16, 520));
                var measured = g.MeasureString(text, font, maxWidth);
                var dot = kind == StatusKind.Info ? 0 : 14;
                var w = measured.Width + 20 + dot;
                var h = measured.Height + 10;
                var rect = new RectangleF(Math.Max(4, canvas.Width - w - 8), 8, w, h);
                if (rect.Bottom > canvas.Height) rect.Y = Math.Max(0, canvas.Height - h - 2);

                var color = kind == StatusKind.Error ? Color.FromArgb(235, 185, 28, 28) : Color.FromArgb(225, 17, 24, 39);
                using (var path = RoundedRect(rect, Math.Min(h / 2, 12)))
                using (var bg = new SolidBrush(color))
                    g.FillPath(bg, path);

                if (dot > 0)
                {
                    var dotColor = kind == StatusKind.Error ? Color.White : Color.FromArgb(74, 222, 128);
                    using (var b = new SolidBrush(dotColor)) g.FillEllipse(b, rect.X + 10, rect.Y + h / 2 - 4, 8, 8);
                }
                using (var fg = new SolidBrush(Color.White))
                    g.DrawString(text, font, fg, new RectangleF(rect.X + 10 + dot, rect.Y + 5, measured.Width + 4, measured.Height));
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(0.1f, radius * 2);
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
