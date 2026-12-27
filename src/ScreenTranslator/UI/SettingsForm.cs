using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ScreenTranslator.Core;
using ScreenTranslator.Core.Translation;
using ScreenTranslator.Ocr;

namespace ScreenTranslator.UI
{
    internal sealed class SettingsForm : Form
    {
        private static readonly (string name, string url, string model)[] LlmPresets =
        {
            ("DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
            ("通义千问 (阿里云百炼)", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-turbo"),
            ("智谱 GLM", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash"),
            ("OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
            ("Ollama (本机)", "http://localhost:11434/v1", "qwen2.5:7b"),
        };

        private readonly TranslationPipeline _pipeline;
        private readonly ModelDownloadManager _downloads;
        private readonly AppSettings _settings;

        private readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly ComboBox _source = NewCombo();
        private readonly ComboBox _target = NewCombo();
        private readonly RadioButton _offline = new RadioButton { Text = "离线翻译（免费、不联网，文字不离开电脑）", AutoSize = true };
        private readonly RadioButton _llm = new RadioButton { Text = "大模型 API（翻译质量更好，需要联网和 API Key）", AutoSize = true };
        private readonly CheckBox _startup = new CheckBox { Text = "开机时自动启动（在托盘后台运行）", AutoSize = true };
        private readonly FlowLayoutPanel _status = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill };

        private readonly ComboBox _downloadSource = NewCombo();
        private readonly ListView _models = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, MultiSelect = true, Height = 230 };
        private readonly Button _download = new Button { Text = "下载选中", AutoSize = true };
        private readonly Button _delete = new Button { Text = "删除选中", AutoSize = true };
        private readonly Button _cancelDownload = new Button { Text = "取消下载", AutoSize = true, Enabled = false };
        private readonly ProgressBar _progress = new ProgressBar { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 18 };
        private readonly Label _progressText = new Label { AutoSize = true, ForeColor = SystemColors.GrayText };

        private readonly ComboBox _preset = NewCombo();
        private readonly TextBox _baseUrl = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox _model = new TextBox { Dock = DockStyle.Fill };
        private readonly TextBox _apiKey = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
        private readonly Button _testLlm = new Button { Text = "测试连接", AutoSize = true };
        private readonly Label _testResult = new Label { AutoSize = true, MaximumSize = new Size(440, 0) };

        private readonly HotkeyBox _regionKey = new HotkeyBox { Dock = DockStyle.Fill };
        private readonly HotkeyBox _screenKey = new HotkeyBox { Dock = DockStyle.Fill };
        private readonly HotkeyBox _autoKey = new HotkeyBox { Dock = DockStyle.Fill };
        private readonly NumericUpDown _interval = new NumericUpDown { Minimum = 300, Maximum = 10000, Increment = 100, Width = 90 };
        private readonly TrackBar _opacity = new TrackBar { Minimum = 40, Maximum = 100, TickFrequency = 10, Dock = DockStyle.Fill };
        private readonly Label _opacityValue = new Label { AutoSize = true };

        public SettingsForm(AppSettings settings, TranslationPipeline pipeline, ModelDownloadManager downloads)
        {
            _settings = settings.Clone();
            _pipeline = pipeline;
            _downloads = downloads;

            Text = "屏幕翻译 · 设置";
            Font = new Font("Microsoft YaHei UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(560, 520);
            MinimumSize = new Size(520, 480);
            Icon = AppIcons.App;
            ShowInTaskbar = true;

            _tabs.TabPages.Add(BuildGeneralTab());
            _tabs.TabPages.Add(BuildModelsTab());
            _tabs.TabPages.Add(BuildLlmTab());
            _tabs.TabPages.Add(BuildDisplayTab());
            _tabs.TabPages.Add(BuildHelpTab());

            var save = new Button { Text = "保存", AutoSize = true, DialogResult = DialogResult.None };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (s, e) => SaveAndClose();
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            AcceptButton = save;
            CancelButton = cancel;

            Controls.Add(_tabs);
            Controls.Add(buttons);

            LoadValues();
            _downloads.Progress += OnDownloadProgress;
            _downloads.Finished += OnDownloadFinished;
            _downloads.StateChanged += OnDownloadStateChanged;
            OnDownloadStateChanged();
        }

        /// <summary>Raised with the new settings after the user saves.</summary>
        public event Action<AppSettings> Saved;

        public void ShowModelsTab() => _tabs.SelectedIndex = 1;

        public void ShowLlmTab() => _tabs.SelectedIndex = 2;

        private static ComboBox NewCombo() => new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };

        private static TableLayoutPanel NewTable(int columns)
        {
            var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = columns, Padding = new Padding(4) };
            for (var i = 0; i < columns; i++) table.ColumnStyles.Add(new ColumnStyle(i == columns - 1 ? SizeType.Percent : SizeType.AutoSize, 100f));
            return table;
        }

        private static Label Caption(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 3) };

        private static Label Note(string text) => new Label { Text = text, AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(500, 0), Margin = new Padding(3, 2, 3, 8) };

        private static GroupBox Group(string title, Control content)
        {
            var group = new GroupBox { Text = title, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 4, 8, 8) };
            content.Dock = DockStyle.Fill;
            group.Controls.Add(content);
            return group;
        }

        private TabPage NewTab(string title, params Control[] groupsTopToBottom)
        {
            var page = new TabPage(title) { Padding = new Padding(10), AutoScroll = true, UseVisualStyleBackColor = true };
            // Dock=Top stacks in reverse insertion order.
            for (int i = groupsTopToBottom.Length - 1; i >= 0; i--) page.Controls.Add(groupsTopToBottom[i]);
            return page;
        }

        private TabPage BuildGeneralTab()
        {
            foreach (var l in Languages.Sources) _source.Items.Add(l);
            foreach (var l in Languages.All) _target.Items.Add(l);
            _source.Width = 190;
            var swap = new Button { Text = "⇄", Width = 36 };
            swap.Click += (s, e) =>
            {
                if (((Language)_source.SelectedItem).IsAuto) return;
                var a = _source.SelectedItem;
                _source.SelectedItem = _target.SelectedItem;
                _target.SelectedItem = a;
            };
            _source.SelectedIndexChanged += (s, e) => RefreshStatus();
            _target.SelectedIndexChanged += (s, e) => RefreshStatus();

            var direction = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            direction.Controls.Add(Caption("从"));
            direction.Controls.Add(_source);
            direction.Controls.Add(swap);
            direction.Controls.Add(Caption("翻译成"));
            direction.Controls.Add(_target);

            var engine = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            engine.Controls.Add(_offline);
            engine.Controls.Add(_llm);
            engine.Controls.Add(Note("离线模型首次使用需下载一次（每个约 100–145MB）；日语、韩语等译成中文时会经英语中转，需要两个模型。"));
            _offline.CheckedChanged += (s, e) => RefreshStatus();

            var other = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
            other.Controls.Add(_startup);

            return NewTab("常规", Group("翻译方向", direction), Group("翻译引擎", engine), Group("当前状态", _status), Group("其他", other));
        }

        private TabPage BuildModelsTab()
        {
            _downloadSource.Items.AddRange(new object[] { "自动（优先 huggingface.co，失败时用国内镜像）", "huggingface.co", "hf-mirror.com（国内镜像）" });
            _downloadSource.Width = 320;
            var sourceRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            sourceRow.Controls.Add(Caption("下载源"));
            sourceRow.Controls.Add(_downloadSource);

            _models.Columns.Add("翻译方向", 200);
            _models.Columns.Add("大小", 80);
            _models.Columns.Add("状态", 140);

            _download.Click += async (s, e) => await DownloadModelsAsync(_models.SelectedItems.Cast<ListViewItem>().Select(i => (ModelInfo)i.Tag).ToList());
            _delete.Click += (s, e) => DeleteSelectedModels();
            _cancelDownload.Click += (s, e) => _downloads.Cancel();

            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(_download);
            buttons.Controls.Add(_delete);
            buttons.Controls.Add(_cancelDownload);

            var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Top };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            layout.Controls.Add(sourceRow);
            layout.Controls.Add(_models);
            layout.Controls.Add(buttons);
            layout.Controls.Add(_progress);
            layout.Controls.Add(_progressText);
            layout.Controls.Add(Note("模型保存在 " + AppSettings.ModelsDirectory + "。下载后会自动优化以减少内存占用。"));

            RefreshModelList();
            return NewTab("离线模型", Group("离线翻译模型", layout));
        }

        private TabPage BuildLlmTab()
        {
            foreach (var p in LlmPresets) _preset.Items.Add(p.name);
            _preset.Items.Add("自定义");
            _preset.Width = 220;
            _preset.SelectedIndexChanged += (s, e) =>
            {
                if (_preset.SelectedIndex < 0 || _preset.SelectedIndex >= LlmPresets.Length) return;
                _baseUrl.Text = LlmPresets[_preset.SelectedIndex].url;
                _model.Text = LlmPresets[_preset.SelectedIndex].model;
            };
            _testLlm.Click += async (s, e) => await TestLlmAsync();

            var table = NewTable(2);
            table.Controls.Add(Caption("服务商"), 0, 0);
            table.Controls.Add(_preset, 1, 0);
            table.Controls.Add(Caption("API 地址"), 0, 1);
            table.Controls.Add(_baseUrl, 1, 1);
            table.Controls.Add(Caption("模型"), 0, 2);
            table.Controls.Add(_model, 1, 2);
            table.Controls.Add(Caption("API Key"), 0, 3);
            table.Controls.Add(_apiKey, 1, 3);
            var testRow = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown };
            testRow.Controls.Add(_testLlm);
            testRow.Controls.Add(_testResult);
            table.Controls.Add(testRow, 1, 4);

            var notes = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            notes.Controls.Add(Note("支持任何兼容 OpenAI 接口的服务。使用时，识别出的屏幕文字会发送给该服务进行翻译。"));
            notes.Controls.Add(Note("API Key 使用 Windows 账户加密后保存在本机。"));
            return NewTab("大模型 API", Group("大模型 API", table), Group("说明", notes));
        }

        private TabPage BuildDisplayTab()
        {
            var keys = NewTable(2);
            keys.Controls.Add(Caption("框选区域翻译"), 0, 0);
            keys.Controls.Add(_regionKey, 1, 0);
            keys.Controls.Add(Caption("翻译整个屏幕"), 0, 1);
            keys.Controls.Add(_screenKey, 1, 1);
            keys.Controls.Add(Caption("自动翻译 开/关"), 0, 2);
            keys.Controls.Add(_autoKey, 1, 2);
            keys.Controls.Add(Note("点击输入框后按下新的组合键；Backspace 清除。"), 1, 3);

            var display = NewTable(3);
            display.Controls.Add(Caption("自动翻译检测间隔"), 0, 0);
            var intervalRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            intervalRow.Controls.Add(_interval);
            intervalRow.Controls.Add(Caption("毫秒（越小越及时，越大越省电）"));
            display.Controls.Add(intervalRow, 1, 0);
            display.SetColumnSpan(intervalRow, 2);
            display.Controls.Add(Caption("译文背景不透明度"), 0, 1);
            display.Controls.Add(_opacity, 1, 1);
            display.Controls.Add(_opacityValue, 2, 1);
            _opacity.ValueChanged += (s, e) => _opacityValue.Text = _opacity.Value + "%";

            return NewTab("快捷键与显示", Group("快捷键", keys), Group("显示", display));
        }

        private TabPage BuildHelpTab()
        {
            var text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = SystemColors.Window,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                Text = string.Join(Environment.NewLine, new[]
                {
                    "屏幕翻译在托盘后台运行，用快捷键随时翻译屏幕上的文字：",
                    "",
                    "■ 框选翻译（默认 Alt+Q）",
                    "   拖动鼠标框选区域，译文会直接覆盖在原文位置上。",
                    "   按住 Ctrl 可临时查看原文；右键可复制译文；单击或按 Esc 关闭。",
                    "",
                    "■ 整屏翻译（默认 Alt+W）",
                    "   翻译鼠标所在显示器的整个屏幕。",
                    "",
                    "■ 自动翻译（默认 Alt+E）",
                    "   框选一个区域后持续监视：内容一变化就自动重新识别和翻译，",
                    "   适合游戏对话、视频字幕、聊天窗口等。译文层不挡鼠标，再按一次 Alt+E 关闭。",
                    "   在框选界面按 Enter 可直接选择整个屏幕。",
                    "",
                    "■ 自动识别英语 / 日语（默认）",
                    "   每次翻译时自动判断屏幕上是英语还是日语，不用手动切换。",
                    "   需要 Windows 装有对应语言的文字识别组件；已经是中文的内容不会再翻译。",
                    "",
                    "■ 文字识别",
                    "   使用 Windows 自带的识别引擎。如果提示未安装某种语言，",
                    "   在 设置 → 时间和语言 → 语言和区域 中添加该语言即可。",
                    "",
                    "■ 省资源",
                    "   离线模型在 3 分钟未使用后自动卸载，空闲时只占用很少内存。",
                }),
            };
            var page = new TabPage("使用说明") { Padding = new Padding(12), UseVisualStyleBackColor = true };
            page.Controls.Add(text);
            return page;
        }

        private void LoadValues()
        {
            _source.SelectedItem = Languages.Get(_settings.SourceLanguage);
            _target.SelectedItem = Languages.Get(_settings.TargetLanguage);
            _offline.Checked = !_settings.UseLlm;
            _llm.Checked = _settings.UseLlm;
            try { _startup.Checked = AppSettings.StartWithWindows; } catch (Exception) { _startup.Enabled = false; }

            _downloadSource.SelectedIndex = (int)_settings.DownloadSource;

            _baseUrl.Text = _settings.LlmBaseUrl;
            _model.Text = _settings.LlmModel;
            _apiKey.Text = _settings.LlmApiKey;
            var preset = Array.FindIndex(LlmPresets, p => p.url == _settings.LlmBaseUrl);
            _preset.SelectedIndex = preset >= 0 ? preset : LlmPresets.Length;
            _baseUrl.Text = _settings.LlmBaseUrl;
            _model.Text = _settings.LlmModel;

            _regionKey.Hotkey = _settings.RegionHotkey;
            _screenKey.Hotkey = _settings.ScreenHotkey;
            _autoKey.Hotkey = _settings.AutoHotkey;
            _interval.Value = Math.Max(_interval.Minimum, Math.Min(_interval.Maximum, _settings.AutoIntervalMs));
            _opacity.Value = Math.Max(_opacity.Minimum, Math.Min(_opacity.Maximum, _settings.OverlayOpacity));
            _opacityValue.Text = _opacity.Value + "%";
            RefreshStatus();
        }

        private AppSettings CollectValues()
        {
            var s = _settings.Clone();
            s.SourceLanguage = ((Language)_source.SelectedItem).Code;
            s.TargetLanguage = ((Language)_target.SelectedItem).Code;
            s.Engine = _llm.Checked ? "llm" : "offline";
            s.DownloadSource = (DownloadSource)Math.Max(0, _downloadSource.SelectedIndex);
            s.LlmBaseUrl = _baseUrl.Text.Trim();
            s.LlmModel = _model.Text.Trim();
            s.LlmApiKey = _apiKey.Text.Trim();
            s.RegionHotkey = _regionKey.Hotkey;
            s.ScreenHotkey = _screenKey.Hotkey;
            s.AutoHotkey = _autoKey.Hotkey;
            s.AutoIntervalMs = (int)_interval.Value;
            s.OverlayOpacity = _opacity.Value;
            s.FirstRun = false;
            return s;
        }

        private void SaveAndClose()
        {
            var s = CollectValues();
            var keys = new[] { s.RegionHotkey, s.ScreenHotkey, s.AutoHotkey }.Where(k => !k.IsEmpty).ToList();
            if (keys.Distinct().Count() != keys.Count)
            {
                MessageBox.Show(this, "三个快捷键不能相同。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _tabs.SelectedIndex = 3;
                return;
            }
            if (s.SourceLanguage == s.TargetLanguage)
            {
                MessageBox.Show(this, "源语言和目标语言不能相同。", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _tabs.SelectedIndex = 0;
                return;
            }
            try
            {
                if (_startup.Enabled && _startup.Checked != AppSettings.StartWithWindows) AppSettings.StartWithWindows = _startup.Checked;
            }
            catch (Exception ex)
            {
                Log.Write("设置开机启动失败", ex);
            }
            Saved?.Invoke(s);
            DialogResult = DialogResult.OK;
            Close();
        }

        private void RefreshStatus()
        {
            if (_source.SelectedItem == null || _target.SelectedItem == null) return;
            var source = (Language)_source.SelectedItem;
            var target = (Language)_target.SelectedItem;
            _status.SuspendLayout();
            _status.Controls.Clear();

            var ocrLanguages = source.IsAuto ? Languages.AutoCandidates : new[] { source };
            if (!WindowsOcr.IsSupported)
            {
                _status.Controls.Add(StatusLine(false, "当前系统不支持 Windows 内置文字识别（需要 Windows 10 1903+ 或 Windows 11）"));
            }
            else
            {
                foreach (var language in ocrLanguages)
                {
                    if (WindowsOcr.IsInstalled(language))
                    {
                        _status.Controls.Add(StatusLine(true, $"已安装「{language.DisplayName}」文字识别"));
                        continue;
                    }
                    var hint = source.IsAuto ? $"（装好后才能自动识别{language.DisplayName}）" : "";
                    _status.Controls.Add(StatusLine(false, $"Windows 未安装「{language.DisplayName}」文字识别组件{hint}"));
                    _status.Controls.Add(OcrInstallButtons(language));
                }
            }

            if (_llm.Checked)
            {
                _status.Controls.Add(StatusLine(!string.IsNullOrWhiteSpace(_apiKey.Text) || _baseUrl.Text.Contains("localhost"), "使用大模型 API 翻译（在「大模型 API」页配置）"));
            }
            else if (source.Code == target.Code)
            {
                _status.Controls.Add(StatusLine(false, "源语言和目标语言相同"));
            }
            else
            {
                // In auto mode only languages that can actually be recognized need models; before any is installed,
                // offer the models for all of them.
                var recognizable = ocrLanguages.Where(WindowsOcr.IsInstalled).ToList();
                var sources = (recognizable.Count > 0 ? recognizable : ocrLanguages.ToList()).Where(l => l.Code != target.Code).ToList();
                var routes = sources.Select(l => (language: l, route: ModelCatalog.Route(l.Code, target.Code))).ToList();
                foreach (var unsupported in routes.Where(r => r.route == null))
                    _status.Controls.Add(StatusLine(false, $"离线引擎不支持 {unsupported.language.DisplayName} → {target.DisplayName}，可改用大模型 API"));

                var needed = routes.Where(r => r.route != null).SelectMany(r => r.route).Distinct().ToList();
                var missing = needed.Where(m => !_pipeline.Offline.IsInstalled(m)).ToList();
                if (needed.Count > 0 && missing.Count == 0)
                {
                    var ready = routes.Where(r => r.route != null).Select(r => $"{r.language.DisplayName} → {target.DisplayName}");
                    _status.Controls.Add(StatusLine(true, "离线模型已就绪：" + string.Join("，", ready)));
                }
                else if (missing.Count > 0)
                {
                    var size = missing.Sum(m => m.SizeMb);
                    _status.Controls.Add(StatusLine(false, $"需要下载离线模型：{string.Join("、", missing)}（共约 {size}MB）"));
                    var download = new Button { Text = "立即下载", AutoSize = true, Enabled = !_downloads.IsBusy };
                    download.Click += async (s, e) => await DownloadModelsAsync(missing);
                    _status.Controls.Add(download);
                }
            }
            _status.ResumeLayout();
        }

        private Control OcrInstallButtons(Language language)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var open = new Button { Text = "打开语言设置", AutoSize = true };
            open.Click += (s, e) => OpenUri("ms-settings:regionlanguage");
            var copy = new Button { Text = $"复制{language.DisplayName}识别组件安装命令", AutoSize = true };
            copy.Click += (s, e) =>
            {
                Clipboard.SetText(WindowsOcr.InstallCommand(language));
                MessageBox.Show(this, "已复制。请以管理员身份打开 PowerShell，粘贴并运行，完成后重新打开本设置。", Text);
            };
            row.Controls.Add(open);
            row.Controls.Add(copy);
            return row;
        }

        private static Label StatusLine(bool ok, string text) => new Label
        {
            Text = (ok ? "✔ " : "✖ ") + text,
            AutoSize = true,
            MaximumSize = new Size(480, 0),
            ForeColor = ok ? Color.FromArgb(21, 128, 61) : Color.FromArgb(185, 28, 28),
            Margin = new Padding(3, 4, 3, 4),
        };

        private void RefreshModelList()
        {
            _models.BeginUpdate();
            _models.Items.Clear();
            foreach (var m in ModelCatalog.All)
            {
                var installed = _pipeline.Offline.IsInstalled(m);
                var status = installed ? "已下载" : "未下载";
                if (_downloads.Current == m) status = "下载中…";
                var item = new ListViewItem(new[] { m.DisplayName, $"约 {m.SizeMb}MB", status }) { Tag = m };
                if (installed) item.ForeColor = Color.FromArgb(21, 128, 61);
                _models.Items.Add(item);
            }
            _models.EndUpdate();
        }

        private async Task DownloadModelsAsync(System.Collections.Generic.IReadOnlyList<ModelInfo> models)
        {
            if (models.Count == 0)
            {
                MessageBox.Show(this, "请先在列表中选择要下载的模型。", Text);
                return;
            }
            _tabs.SelectedIndex = 1;
            await _downloads.DownloadAsync(models, (DownloadSource)Math.Max(0, _downloadSource.SelectedIndex));
        }

        private void DeleteSelectedModels()
        {
            var selected = _models.SelectedItems.Cast<ListViewItem>().Select(i => (ModelInfo)i.Tag).Where(m => _pipeline.Offline.IsInstalled(m)).ToList();
            if (selected.Count == 0) return;
            if (MessageBox.Show(this, "删除选中的模型？之后需要时可以重新下载。", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            _pipeline.Offline.UnloadAll();
            foreach (var m in selected)
            {
                try
                {
                    ModelDownloader.Delete(_pipeline.Offline.ModelDirectory(m));
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"无法删除 {m}：{ex.Message}", Text);
                }
            }
            RefreshModelList();
            RefreshStatus();
        }

        private void OnDownloadProgress(ModelInfo model, long received, long total)
        {
            if (IsDisposed) return;
            _progress.Value = total > 0 ? (int)Math.Min(100, received * 100 / total) : 0;
            _progressText.Text = $"正在下载 {model}：{received / 1048576.0:0.0} / {Math.Max(total, 1) / 1048576.0:0.0} MB";
        }

        private void OnDownloadFinished(ModelInfo model, string error)
        {
            if (IsDisposed) return;
            _progressText.Text = error == null ? $"{model} 下载完成。" : $"{model}：{error}";
            _progressText.ForeColor = error == null ? Color.FromArgb(21, 128, 61) : Color.FromArgb(185, 28, 28);
            RefreshModelList();
            RefreshStatus();
        }

        private void OnDownloadStateChanged()
        {
            if (IsDisposed) return;
            var busy = _downloads.IsBusy;
            _download.Enabled = !busy;
            _delete.Enabled = !busy;
            _cancelDownload.Enabled = busy;
            if (!busy) _progress.Value = 0;
            RefreshModelList();
        }

        private async Task TestLlmAsync()
        {
            _testLlm.Enabled = false;
            _testResult.ForeColor = SystemColors.ControlText;
            _testResult.Text = "正在测试…";
            try
            {
                using (var translator = new OpenAiTranslator { BaseUrl = _baseUrl.Text.Trim(), Model = _model.Text.Trim(), ApiKey = _apiKey.Text.Trim() })
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    var source = ((Language)_source.SelectedItem).Code;
                    var target = ((Language)_target.SelectedItem).Code;
                    var sample = source == "zh" ? "保存更改" : "Save changes";
                    var result = await translator.TranslateAsync(new[] { sample }, source, target, cts.Token);
                    _testResult.ForeColor = Color.FromArgb(21, 128, 61);
                    _testResult.Text = $"连接成功：{sample} → {result[0]}";
                }
            }
            catch (Exception ex)
            {
                _testResult.ForeColor = Color.FromArgb(185, 28, 28);
                _testResult.Text = ex is OperationCanceledException ? "请求超时。" : ex.Message;
            }
            finally
            {
                _testLlm.Enabled = true;
            }
        }

        private static void OpenUri(string uri)
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Write("打开 " + uri + " 失败", ex);
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _downloads.Progress -= OnDownloadProgress;
            _downloads.Finished -= OnDownloadFinished;
            _downloads.StateChanged -= OnDownloadStateChanged;
            base.OnFormClosed(e);
        }
    }
}
