using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ScreenTranslator.Capture;
using ScreenTranslator.Core.Translation;
using ScreenTranslator.Overlay;

namespace ScreenTranslator
{
    /// <summary>
    /// Auto mode: watches a screen region, and whenever its pixels change, re-runs OCR and translation and
    /// refreshes a click-through overlay. Unchanged frames cost one small capture; unchanged text costs one OCR
    /// pass and no translation thanks to the cache.
    /// </summary>
    internal sealed class AutoTranslateSession : IDisposable
    {
        private readonly TranslationPipeline _pipeline;
        private readonly OverlayWindow _overlay;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly string _stopHint;
        private bool _busy;
        private ulong _lastFingerprint;
        private byte[] _rowBuffer;
        private string _lastSignature;
        private int _errorCount;

        public AutoTranslateSession(TranslationPipeline pipeline, Rectangle region, string stopHint)
        {
            _pipeline = pipeline;
            _stopHint = stopHint;
            Region = region;
            _overlay = new OverlayWindow(region, interactive: false, pipeline.Settings.OverlayOpacity);
            _overlay.SetContent(new OverlayContent { ShowFrame = true, Status = "自动翻译已开启 · 正在识别…", StatusKind = StatusKind.Busy });
            _timer = new System.Windows.Forms.Timer { Interval = Math.Max(300, pipeline.Settings.AutoIntervalMs) };
            _timer.Tick += async (s, e) => await TickAsync();
        }

        public Rectangle Region { get; }

        public event EventHandler<string> Failed;

        public void Start()
        {
            _overlay.Show();
            _timer.Start();
            _ = TickAsync();
        }

        private async Task TickAsync()
        {
            if (_busy || _cts.IsCancellationRequested) return;
            _busy = true;
            try
            {
                Bitmap frame;
                if (_overlay.ExcludedFromCapture)
                {
                    frame = ScreenCapture.Capture(Region);
                }
                else
                {
                    // Older Windows cannot hide the overlay from captures, so hide it for the instant of the capture.
                    _overlay.Visible = false;
                    await Task.Delay(40);
                    frame = ScreenCapture.Capture(Region);
                    _overlay.Visible = true;
                }

                using (frame)
                {
                    var fingerprint = ScreenCapture.Fingerprint(frame, ref _rowBuffer);
                    if (fingerprint == _lastFingerprint) return;
                    _lastFingerprint = fingerprint;

                    var pixels = new PixelBuffer(frame);
                    var recognition = await _pipeline.RecognizeAsync(frame);
                    var blocks = recognition.Blocks;
                    if (_cts.IsCancellationRequested) return;
                    var signature = recognition.Language.Code + "\n" + string.Join("\n", blocks.Select(b => $"{b.Text}@{(int)b.Bounds.X / 4},{(int)b.Bounds.Y / 4}"));
                    if (signature == _lastSignature) return;
                    _lastSignature = signature;

                    await _pipeline.TranslateAsync(recognition, _cts.Token);
                    if (_cts.IsCancellationRequested) return;

                    _overlay.SetContent(new OverlayContent
                    {
                        Blocks = blocks,
                        Source = pixels,
                        ShowFrame = true,
                        Status = blocks.Count == 0 ? "自动翻译中 · 未发现文字 · " + _stopHint : null,
                        StatusKind = blocks.Count == 0 ? StatusKind.Busy : StatusKind.None,
                    });
                    _errorCount = 0;
                    TrimMemory();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Write("自动翻译失败", ex);
                _lastFingerprint = 0;
                _lastSignature = null;
                var message = ex is TranslationException || ex is InvalidOperationException ? ex.Message : "翻译出错：" + ex.Message;
                _overlay.SetStatus(message, StatusKind.Error);
                // A configuration problem will not fix itself; stop instead of retrying forever.
                if (++_errorCount >= 3)
                {
                    Failed?.Invoke(this, message);
                }
            }
            finally
            {
                _busy = false;
            }
        }

        private static DateTime _lastTrim = DateTime.MinValue;

        /// <summary>Returns freed working-set pages to Windows now and then, keeping Task Manager numbers honest.</summary>
        private static void TrimMemory()
        {
            if ((DateTime.UtcNow - _lastTrim).TotalSeconds < 30) return;
            _lastTrim = DateTime.UtcNow;
            GC.Collect(2, GCCollectionMode.Optimized, false);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _timer.Stop();
            _timer.Dispose();
            if (!_overlay.IsDisposed) _overlay.Close();
            _overlay.Dispose();
        }
    }
}
