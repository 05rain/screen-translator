using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ScreenTranslator.Capture;
using ScreenTranslator.Core.Translation;
using ScreenTranslator.Interop;
using ScreenTranslator.Overlay;
using ScreenTranslator.UI;

namespace ScreenTranslator
{
    internal sealed class TrayApp : ApplicationContext
    {
        private readonly NotifyIcon _tray;
        private readonly HotkeyManager _hotkeys = new HotkeyManager();
        private readonly TranslationPipeline _pipeline;
        private readonly ModelDownloadManager _downloads;
        private readonly ToolStripMenuItem _regionItem;
        private readonly ToolStripMenuItem _screenItem;
        private readonly ToolStripMenuItem _autoItem;
        private readonly ToolStripMenuItem _directionItem;
        private AppSettings _settings;
        private AutoTranslateSession _auto;
        private OverlayWindow _oneShot;
        private CancellationTokenSource _oneShotCts;
        private SettingsForm _settingsForm;
        private bool _selecting;

        public TrayApp(bool background)
        {
            _settings = AppSettings.Load();
            _pipeline = new TranslationPipeline(_settings);
            _downloads = new ModelDownloadManager(_pipeline.Offline);
            _downloads.Finished += (model, error) =>
            {
                if (error == null) Balloon("模型下载完成", $"{model} 已可以使用。", ToolTipIcon.Info);
                else Balloon("模型下载失败", error, ToolTipIcon.Warning);
            };

            _regionItem = new ToolStripMenuItem("框选翻译", null, (s, e) => TranslateRegion());
            _screenItem = new ToolStripMenuItem("翻译整个屏幕", null, (s, e) => TranslateScreen());
            _autoItem = new ToolStripMenuItem("自动翻译", null, (s, e) => ToggleAuto());
            _directionItem = new ToolStripMenuItem(string.Empty) { Enabled = false };

            var menu = new ContextMenuStrip { Font = new Font("Microsoft YaHei UI", 9f) };
            menu.Items.Add(_directionItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_regionItem);
            menu.Items.Add(_screenItem);
            menu.Items.Add(_autoItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("设置…", null, (s, e) => ShowSettings());
            menu.Items.Add("退出", null, (s, e) => ExitThread());

            _tray = new NotifyIcon { Icon = AppIcons.Tray, Text = "屏幕翻译", ContextMenuStrip = menu, Visible = true };
            _tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) TranslateRegion(); };
            _tray.BalloonTipClicked += (s, e) => ShowSettings();

            RegisterHotkeys();
            UpdateMenu();

            if (_settings.FirstRun || !background)
            {
                var issue = _pipeline.CheckReady();
                if (_settings.FirstRun || issue != null) ShowSettings();
                else Balloon("屏幕翻译已在后台运行", $"按 {_settings.RegionHotkey} 框选翻译，{_settings.AutoHotkey} 开启自动翻译。", ToolTipIcon.Info);
            }
        }

        private void RegisterHotkeys()
        {
            _hotkeys.UnregisterAll();
            var failed = new List<string>();
            if (!_hotkeys.Register(_settings.RegionHotkey, TranslateRegion)) failed.Add(_settings.RegionHotkey.ToString());
            if (!_hotkeys.Register(_settings.ScreenHotkey, TranslateScreen)) failed.Add(_settings.ScreenHotkey.ToString());
            if (!_hotkeys.Register(_settings.AutoHotkey, ToggleAuto)) failed.Add(_settings.AutoHotkey.ToString());
            if (failed.Count > 0)
                Balloon("快捷键被占用", $"{string.Join("、", failed)} 已被其他程序使用，请在设置中更换。", ToolTipIcon.Warning);
        }

        private void UpdateMenu()
        {
            _regionItem.ShortcutKeyDisplayString = _settings.RegionHotkey.ToString();
            _screenItem.ShortcutKeyDisplayString = _settings.ScreenHotkey.ToString();
            _autoItem.ShortcutKeyDisplayString = _settings.AutoHotkey.ToString();
            _autoItem.Checked = _auto != null;
            var engine = _settings.UseLlm ? "大模型" : "离线";
            _directionItem.Text = $"{_pipeline.Source.DisplayName} → {_pipeline.Target.DisplayName}（{engine}）";
            _tray.Icon = _auto != null ? AppIcons.TrayActive : AppIcons.Tray;
            _tray.Text = _auto != null ? "屏幕翻译 · 自动翻译中" : "屏幕翻译";
        }

        /// <summary>Shows what is missing (OCR language, model, API key) and offers the fix. Returns false if not ready.</summary>
        private bool EnsureReady()
        {
            var issue = _pipeline.CheckReady();
            if (issue == null) return true;
            switch (issue.Kind)
            {
                case IssueKind.ModelsMissing:
                    var size = issue.Models.Sum(m => m.SizeMb);
                    var answer = MessageBox.Show($"{issue.Message}\n\n现在下载吗？（约 {size}MB，只需下载一次）", "屏幕翻译", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer == DialogResult.Yes)
                    {
                        ShowSettings(f => f.ShowModelsTab());
                        _ = _downloads.DownloadAsync(issue.Models, _settings.DownloadSource);
                    }
                    break;
                case IssueKind.LlmNotConfigured:
                    MessageBox.Show(issue.Message, "屏幕翻译", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    ShowSettings(f => f.ShowLlmTab());
                    break;
                default:
                    MessageBox.Show(issue.Message, "屏幕翻译", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    ShowSettings();
                    break;
            }
            return false;
        }

        private void TranslateRegion() => _ = StartOneShotAsync(fullScreen: false);

        private void TranslateScreen() => _ = StartOneShotAsync(fullScreen: true);

        private async Task StartOneShotAsync(bool fullScreen)
        {
            if (_selecting) return;
            if (!EnsureReady()) return;
            CloseOneShot();

            var screen = Screen.FromPoint(Cursor.Position);
            var screenshot = ScreenCapture.Capture(screen.Bounds);
            Rectangle region;
            if (fullScreen)
            {
                region = screen.Bounds;
            }
            else
            {
                region = SelectRegion(screen, screenshot, "拖动鼠标框选要翻译的区域 · Enter 整个屏幕 · Esc 取消");
                if (region.IsEmpty)
                {
                    screenshot.Dispose();
                    return;
                }
            }

            Bitmap crop;
            var local = new Rectangle(region.X - screen.Bounds.X, region.Y - screen.Bounds.Y, region.Width, region.Height);
            using (screenshot) crop = screenshot.Clone(local, screenshot.PixelFormat);

            var overlay = new OverlayWindow(region, interactive: true, _settings.OverlayOpacity);
            var cts = new CancellationTokenSource();
            _oneShot = overlay;
            _oneShotCts = cts;
            overlay.FormClosed += (s, e) => cts.Cancel();
            overlay.SetContent(new OverlayContent { ShowFrame = true, Status = "正在识别文字…", StatusKind = StatusKind.Busy });
            overlay.Show();
            overlay.Activate();
            NativeMethods.SetForegroundWindow(overlay.Handle);

            try
            {
                using (crop)
                {
                    var pixels = new PixelBuffer(crop);
                    var recognition = await _pipeline.RecognizeAsync(crop);
                    var blocks = recognition.Blocks;
                    if (cts.IsCancellationRequested) return;
                    if (blocks.Count == 0)
                    {
                        overlay.SetStatus("没有识别到文字", StatusKind.Info);
                        await Task.Delay(1500);
                        if (!overlay.IsDisposed) overlay.Close();
                        return;
                    }

                    overlay.SetStatus($"正在翻译 {blocks.Count} 段文字…", StatusKind.Busy);
                    await _pipeline.TranslateAsync(recognition, cts.Token);
                    if (cts.IsCancellationRequested || overlay.IsDisposed) return;
                    var nothingToTranslate = blocks.All(b => string.IsNullOrWhiteSpace(b.Translation));
                    overlay.SetContent(new OverlayContent
                    {
                        Blocks = blocks,
                        Source = pixels,
                        Status = nothingToTranslate
                            ? (recognition.Language.Code == _pipeline.Target.Code ? $"这些文字已经是{_pipeline.Target.DisplayName}" : $"没有需要翻译的{recognition.Language.DisplayName}文字")
                            : null,
                        StatusKind = nothingToTranslate ? StatusKind.Info : StatusKind.None,
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Write("翻译失败", ex);
                if (!overlay.IsDisposed) overlay.SetStatus(ex is TranslationException || ex is InvalidOperationException ? ex.Message : "翻译出错：" + ex.Message, StatusKind.Error);
            }
        }

        private Rectangle SelectRegion(Screen screen, Bitmap screenshot, string hint)
        {
            _selecting = true;
            try
            {
                using (var selector = new RegionSelectorForm(screen.Bounds, screenshot, hint))
                    return selector.ShowDialog() == DialogResult.OK ? selector.SelectedRegion : Rectangle.Empty;
            }
            finally
            {
                _selecting = false;
            }
        }

        private void CloseOneShot()
        {
            _oneShotCts?.Cancel();
            if (_oneShot != null && !_oneShot.IsDisposed) _oneShot.Close();
            _oneShot = null;
        }

        private void ToggleAuto()
        {
            if (_auto != null)
            {
                StopAuto();
                return;
            }
            if (_selecting || !EnsureReady()) return;
            CloseOneShot();

            var screen = Screen.FromPoint(Cursor.Position);
            Rectangle region;
            using (var screenshot = ScreenCapture.Capture(screen.Bounds))
                region = SelectRegion(screen, screenshot, "框选要持续自动翻译的区域 · Enter 整个屏幕 · Esc 取消");
            if (region.IsEmpty) return;

            _auto = new AutoTranslateSession(_pipeline, region, $"{_settings.AutoHotkey} 停止");
            _auto.Failed += (s, message) =>
            {
                StopAuto();
                Balloon("自动翻译已停止", message, ToolTipIcon.Warning);
            };
            _auto.Start();
            _pipeline.Offline.IdleUnloadAfter = TimeSpan.FromMinutes(10);
            UpdateMenu();
            Balloon("自动翻译已开启", $"屏幕内容变化时会自动重新翻译。按 {_settings.AutoHotkey} 关闭。", ToolTipIcon.Info);
        }

        private void StopAuto()
        {
            _auto?.Dispose();
            _auto = null;
            _pipeline.Offline.IdleUnloadAfter = TimeSpan.FromMinutes(3);
            UpdateMenu();
        }

        private void ShowSettings(Action<SettingsForm> configure = null)
        {
            if (_settingsForm != null && !_settingsForm.IsDisposed)
            {
                configure?.Invoke(_settingsForm);
                if (_settingsForm.WindowState == FormWindowState.Minimized) _settingsForm.WindowState = FormWindowState.Normal;
                _settingsForm.Activate();
                return;
            }

            _settingsForm = new SettingsForm(_settings, _pipeline, _downloads);
            _settingsForm.Saved += ApplySettings;
            _settingsForm.FormClosed += (s, e) =>
            {
                _settingsForm = null;
                if (_settings.FirstRun)
                {
                    _settings.FirstRun = false;
                    SaveSettings();
                    Balloon("屏幕翻译在托盘后台运行", $"按 {_settings.RegionHotkey} 框选翻译，右键托盘图标查看更多功能。", ToolTipIcon.Info);
                }
            };
            configure?.Invoke(_settingsForm);
            _settingsForm.Show();
            _settingsForm.Activate();
        }

        private void ApplySettings(AppSettings settings)
        {
            _settings = settings;
            SaveSettings();
            _pipeline.Apply(settings);
            RegisterHotkeys();
            if (_auto != null)
            {
                // Restart auto mode so it picks up the new interval, languages and opacity.
                var region = _auto.Region;
                StopAuto();
                if (_pipeline.CheckReady() == null)
                {
                    _auto = new AutoTranslateSession(_pipeline, region, $"{_settings.AutoHotkey} 停止");
                    _auto.Failed += (s, message) =>
                    {
                        StopAuto();
                        Balloon("自动翻译已停止", message, ToolTipIcon.Warning);
                    };
                    _auto.Start();
                }
            }
            UpdateMenu();
        }

        private void SaveSettings()
        {
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                Log.Write("保存设置失败", ex);
                Balloon("无法保存设置", ex.Message, ToolTipIcon.Warning);
            }
        }

        private void Balloon(string title, string text, ToolTipIcon icon) => _tray.ShowBalloonTip(4000, title, text, icon);

        protected override void ExitThreadCore()
        {
            StopAuto();
            CloseOneShot();
            _downloads.Dispose();
            _hotkeys.Dispose();
            _pipeline.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            base.ExitThreadCore();
        }
    }
}
