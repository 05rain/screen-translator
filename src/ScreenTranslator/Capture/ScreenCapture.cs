using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ScreenTranslator.Capture
{
    internal static class ScreenCapture
    {
        public static Bitmap Capture(Rectangle bounds)
        {
            var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }

        /// <summary>
        /// Cheap fingerprint of every third row and column, used by auto mode to skip OCR while the screen is
        /// unchanged. Reads row by row so an unchanged frame never allocates a full copy of its pixels.
        /// </summary>
        public static ulong Fingerprint(Bitmap bmp, ref byte[] rowBuffer)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (rowBuffer == null || rowBuffer.Length < data.Stride) rowBuffer = new byte[data.Stride];
                var hash = 14695981039346656037UL;
                for (var y = 1; y < bmp.Height; y += 3)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, rowBuffer, 0, data.Stride);
                    for (var i = 4; i + 2 < bmp.Width * 4; i += 12)
                    {
                        hash = (hash ^ rowBuffer[i]) * 1099511628211UL;
                        hash = (hash ^ rowBuffer[i + 1]) * 1099511628211UL;
                        hash = (hash ^ rowBuffer[i + 2]) * 1099511628211UL;
                    }
                }
                return hash;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
    }

    /// <summary>A copy of a bitmap's BGRA pixels for fast reads off the UI thread.</summary>
    internal sealed class PixelBuffer
    {
        public PixelBuffer(Bitmap bmp)
        {
            Width = bmp.Width;
            Height = bmp.Height;
            var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                Stride = data.Stride;
                Pixels = new byte[Stride * Height];
                Marshal.Copy(data.Scan0, Pixels, 0, Pixels.Length);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        public int Width { get; }
        public int Height { get; }
        public int Stride { get; }
        public byte[] Pixels { get; }

        public Color Get(int x, int y)
        {
            x = Math.Max(0, Math.Min(Width - 1, x));
            y = Math.Max(0, Math.Min(Height - 1, y));
            var i = y * Stride + x * 4;
            return Color.FromArgb(Pixels[i + 2], Pixels[i + 1], Pixels[i]);
        }
    }
}
