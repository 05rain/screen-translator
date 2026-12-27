using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using ScreenTranslator.Core;
using ScreenTranslator.Core.Json;
using ScreenTranslator.Core.Translation;
using ScreenTranslator.Interop;

namespace ScreenTranslator
{
    public sealed class AppSettings
    {
        public static readonly Hotkey DefaultRegionHotkey = Hotkey.Parse("Alt+Q", default);
        public static readonly Hotkey DefaultScreenHotkey = Hotkey.Parse("Alt+W", default);
        public static readonly Hotkey DefaultAutoHotkey = Hotkey.Parse("Alt+E", default);

        public static string DataDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScreenTranslator");
        public static string ModelsDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScreenTranslator", "models");
        private static string FilePath => Path.Combine(DataDirectory, "settings.json");

        public string SourceLanguage { get; set; } = Languages.AutoCode;
        public string TargetLanguage { get; set; } = "zh";
        /// <summary>"offline" or "llm".</summary>
        public string Engine { get; set; } = "offline";
        public string LlmBaseUrl { get; set; } = "https://api.deepseek.com/v1";
        public string LlmModel { get; set; } = "deepseek-chat";
        public string LlmApiKey { get; set; } = string.Empty;
        public DownloadSource DownloadSource { get; set; } = DownloadSource.Auto;
        public int AutoIntervalMs { get; set; } = 1000;
        public int OverlayOpacity { get; set; } = 100;
        public Hotkey RegionHotkey { get; set; } = DefaultRegionHotkey;
        public Hotkey ScreenHotkey { get; set; } = DefaultScreenHotkey;
        public Hotkey AutoHotkey { get; set; } = DefaultAutoHotkey;
        public bool FirstRun { get; set; } = true;

        public bool UseLlm => Engine == "llm";

        public AppSettings Clone() => (AppSettings)MemberwiseClone();

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                if (!(MiniJson.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) is Dictionary<string, object> d)) return s;
                string Str(string key, string fallback) => d.TryGetValue(key, out var v) && v is string str ? str : fallback;
                int Int(string key, int fallback) => d.TryGetValue(key, out var v) && v is double n ? (int)n : fallback;

                s.SourceLanguage = Str("sourceLanguage", s.SourceLanguage);
                s.TargetLanguage = Str("targetLanguage", s.TargetLanguage);
                s.Engine = Str("engine", s.Engine);
                s.LlmBaseUrl = Str("llmBaseUrl", s.LlmBaseUrl);
                s.LlmModel = Str("llmModel", s.LlmModel);
                s.LlmApiKey = Unprotect(Str("llmApiKey", string.Empty));
                s.DownloadSource = Enum.TryParse(Str("downloadSource", "Auto"), out DownloadSource src) ? src : DownloadSource.Auto;
                s.AutoIntervalMs = Math.Max(300, Math.Min(10000, Int("autoIntervalMs", s.AutoIntervalMs)));
                s.OverlayOpacity = Math.Max(40, Math.Min(100, Int("overlayOpacity", s.OverlayOpacity)));
                s.RegionHotkey = Hotkey.Parse(Str("regionHotkey", null), DefaultRegionHotkey);
                s.ScreenHotkey = Hotkey.Parse(Str("screenHotkey", null), DefaultScreenHotkey);
                s.AutoHotkey = Hotkey.Parse(Str("autoHotkey", null), DefaultAutoHotkey);
                s.FirstRun = d.TryGetValue("firstRun", out var fr) && fr is bool b ? b : false;
            }
            catch (Exception ex)
            {
                Log.Write("读取设置失败", ex);
            }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(DataDirectory);
            var d = new Dictionary<string, object>
            {
                ["sourceLanguage"] = SourceLanguage,
                ["targetLanguage"] = TargetLanguage,
                ["engine"] = Engine,
                ["llmBaseUrl"] = LlmBaseUrl,
                ["llmModel"] = LlmModel,
                ["llmApiKey"] = Protect(LlmApiKey),
                ["downloadSource"] = DownloadSource.ToString(),
                ["autoIntervalMs"] = AutoIntervalMs,
                ["overlayOpacity"] = OverlayOpacity,
                ["regionHotkey"] = RegionHotkey.ToString(),
                ["screenHotkey"] = ScreenHotkey.ToString(),
                ["autoHotkey"] = AutoHotkey.ToString(),
                ["firstRun"] = FirstRun,
            };
            File.WriteAllText(FilePath, MiniJson.Serialize(d), Encoding.UTF8);
        }

        // The API key is encrypted with the Windows account (DPAPI), so the settings file alone does not leak it.
        private static string Protect(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }

        private static string Unprotect(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), null, DataProtectionScope.CurrentUser));
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "ScreenTranslator";

        public static bool StartWithWindows
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(RunValue) is string;
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value) key.SetValue(RunValue, "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --background");
                    else key.DeleteValue(RunValue, false);
                }
            }
        }
    }

    internal static class Log
    {
        public static void Write(string message, Exception ex = null)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.DataDirectory);
                var path = Path.Combine(AppSettings.DataDirectory, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{(ex == null ? string.Empty : Environment.NewLine + ex)}{Environment.NewLine}", Encoding.UTF8);
            }
            catch (Exception)
            {
                // Logging must never take the app down.
            }
        }
    }
}
