# 屏幕翻译 Screen Translator

一个轻量的 Windows 屏幕翻译工具：识别屏幕上任意位置的文字（软件界面、游戏、视频字幕、图片……），把译文直接覆盖在原文位置上。默认离线翻译，免费、不联网，文字不会离开你的电脑。

- **框选翻译** `Alt+Q`：拖动鼠标框选区域，译文按原文位置和字号叠加显示。
- **整屏翻译** `Alt+W`：翻译鼠标所在显示器的整个屏幕。
- **自动翻译** `Alt+E`：框选一个区域后持续监视，内容一变就自动重新识别并翻译。译文层不挡鼠标，适合游戏对话、字幕、聊天窗口。
- **自动识别英语 / 日语**（默认）：每次翻译时自动判断屏幕上是英语还是日语，不用手动切换；已经是中文的内容不再翻译。
- 支持 英语、日语、韩语、法语、德语、西班牙语、俄语 → 简体中文，以及 中文 → 英语。
- 可选接入大模型 API（DeepSeek、通义千问、智谱、OpenAI、本机 Ollama 等兼容 OpenAI 接口的服务）以获得更好的翻译质量。

## 体积和内存

| 项目 | 大小（预估） |
| --- | --- |
| 程序本体（zip） | 约 8 MB，解压约 21 MB |
| 离线模型（首次使用时下载） | 英译中约 108 MB；日译中另需日译英约 145 MB |
| 空闲内存（模型已卸载） | 约 30–60 MB |
| 翻译时内存（英译中） | 约 250–340 MB |
| 翻译时内存（日译中，两个模型） | 约 400–510 MB |

- 程序基于 Windows 10/11 自带的 .NET Framework 4.8，无需安装运行库。
- 文字识别用 Windows 自带的 OCR 引擎，不额外占空间。
- 离线模型 3 分钟不用会自动从内存卸载；开启自动翻译时延长到 10 分钟。
- 模型下载后会自动做一次图优化：输出层改用 8 位整数矩阵乘法，内存约减半，速度约快 3 倍。

## 使用方法

1. 解压 `ScreenTranslator-win-x64.zip`，运行 `ScreenTranslator.exe`。
2. 第一次运行会打开设置窗口，选择翻译方向（默认"自动识别英语 / 日语 → 简体中文"），再点"立即下载"下载所需的离线模型。下载默认走 huggingface.co，连不上时自动切换到国内镜像 hf-mirror.com。
3. 之后程序在任务栏右下角托盘后台运行：
   - 按 `Alt+Q` 框选翻译，`Alt+W` 整屏翻译，`Alt+E` 开关自动翻译。
   - 左键单击托盘图标也是框选翻译；右键托盘图标打开菜单和设置。
   - 一次性翻译的结果上：按住 `Ctrl` 临时查看原文，右键复制译文或原文，单击或按 `Esc` 关闭。
   - 框选界面里按 `Enter` 直接选整个屏幕，按 `Esc` 或右键取消。
4. 如果提示"未安装某语言的文字识别组件"，到 Windows 设置 → 时间和语言 → 语言和区域 添加该语言。也可以在设置窗口点"复制 PowerShell 安装命令"，用管理员身份运行，例如：

   ```powershell
   Add-WindowsCapability -Online -Name "Language.OCR~~~en-US~0.0.1.0"
   Add-WindowsCapability -Online -Name "Language.OCR~~~ja-JP~0.0.1.0"
   ```

   中文版 Windows 通常自带英语识别组件，识别日语需要装上面第二个。

系统要求：Windows 10 1903 及以上或 Windows 11，64 位。自动翻译的"译文层不被截图"功能需要 Windows 10 2004 及以上；更早的版本会在每次截图时短暂隐藏译文层。

## 工作原理

```
截屏 (GDI) ──► Windows.Media.Ocr ──► 合并成段落 ──► 翻译引擎 ──► 分层透明窗口叠加译文
                                                    ├─ 离线：OPUS-MT (Marian) + ONNX Runtime
                                                    └─ 在线：OpenAI 兼容的大模型 API
```

- **OCR**：Windows 自带识别引擎，小于约 150 万像素的区域会先放大 2 倍再识别，提高小字准确率。
- **排版**：把 OCR 行按位置拆分（工具栏、表格列）和合并（换行的段落），译文按原字号自适应缩放，背景色和文字颜色取自原图。
- **离线翻译**：[Helsinki-NLP OPUS-MT](https://github.com/Helsinki-NLP/Opus-MT) 模型的量化 ONNX 版本（来自 Hugging Face 上的 `Xenova/opus-mt-*`）。分词器（SentencePiece unigram）、批量贪心解码和 KV 缓存都是自己用 C# 实现的，不依赖 Python。没有直连模型的语言对经英语中转，例如 日语→英语→中文。日语→英语使用 [FuguMT](https://huggingface.co/staka/fugumt-ja-en)（CC BY-SA 4.0，ONNX 版来自 `Kadonox/fugumt-ja-en-onnx`），在日文界面和游戏文本上明显好于 OPUS-MT。
- **自动翻译**：每隔一段时间截取区域，像素没变就跳过；文字没变就不重复翻译（带缓存）。译文窗口通过 `WDA_EXCLUDEFROMCAPTURE` 排除在截图之外，所以不会把自己的译文再识别一遍。

## 项目结构

```
src/ScreenTranslator.Core/    跨平台核心库 (netstandard2.0)：分词、离线翻译、模型下载与优化、OCR 排版、大模型 API
src/ScreenTranslator/         Windows 托盘程序 (net48 WinForms)：快捷键、截屏、OCR、框选、译文叠加层、设置
tests/                        核心库单元测试 (xUnit)
tools/package.sh              打包脚本，生成 dist/ScreenTranslator-win-x64.zip
tools/make_icons.py           生成图标
```

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download)，在 Windows、Linux、macOS 上都可以构建（Windows 程序在其他系统上也能交叉编译）。

```bash
dotnet build                       # 构建全部
dotnet test                        # 运行单元测试
./tools/package.sh                 # 打包成 dist/ScreenTranslator-win-x64.zip
```

带真实模型的测试：把模型下载到某个目录（例如用程序下载后，位于 `%LOCALAPPDATA%\ScreenTranslator\models`），然后：

```bash
ST_MODELS_DIR=/path/to/models dotnet test
```

## 数据与隐私

- 设置保存在 `%APPDATA%\ScreenTranslator\settings.json`；大模型 API Key 用 Windows 账户（DPAPI）加密保存。
- 模型保存在 `%LOCALAPPDATA%\ScreenTranslator\models`。
- 离线模式下识别和翻译都在本机完成。只有选择大模型 API 时，识别出的文字才会发送给你配置的服务。
- 日志：`%APPDATA%\ScreenTranslator\app.log`。

## 后续计划

- Android 版：悬浮球 + 屏幕录制权限 + ML Kit 离线识别与翻译。
- 进一步降低内存：编码器和解码器共享词表矩阵（约可再省 60 MB）。
