using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;
using DesktopToolbox.Services;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace DesktopToolbox.Views
{
    public class VideoDownloaderPrefs
    {
        public string SaveDirectory { get; set; }
        public string CookieFilePath { get; set; }
        public bool CookieDisabled { get; set; }
        public string FormatTag { get; set; }

        // 抖音关键词自动采集偏好
        public string LastAutoKeyword { get; set; }
        public string LastAutoInclude { get; set; }
        public string LastAutoExclude { get; set; }
        public int AutoTargetCount { get; set; }
        public bool? AutoStartDownload { get; set; }
        public bool? AutoSubfolder { get; set; }
        public bool? AutoSkipDuplicates { get; set; }
    }

    public partial class VideoDownloaderWindow : Window
    {
        private readonly ToolItem _tool;
        private readonly DataStoreService _dataStore;
        private readonly bool _isDarkTheme;
        private readonly DouyinHistoryStore _historyStore;
        private readonly ObservableCollection<DouyinCollectedVideo> _autoVideos = new ObservableCollection<DouyinCollectedVideo>();

        private bool _isInitializing = true;

        // 单条下载状态
        private Process _runningProcess;
        private volatile bool _isNativeDownloading;
        private volatile bool _userStopped;
        private Stopwatch _watch;

        // 关键词批量采集/下载状态
        private volatile bool _isAutoBusy;
        private CancellationTokenSource _autoCts;

        private string _cookieFilePath = string.Empty;
        private bool _cookieDisabled;
        private string _lastSavedFilePath = string.Empty;
        private readonly StringBuilder _errorLines = new StringBuilder();
        private readonly StringBuilder _allLines = new StringBuilder();

        private const string MobileIosUserAgent =
            "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Mobile/15E148 Safari/604.1";

        private static readonly Regex UrlExtractRegex = new Regex(
            @"https?://[A-Za-z0-9\-\._~:/\?#\[\]@!\$&'\(\)\*\+,;=%]+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ProgressPercentRegex = new Regex(
            @"\[download\]\s+(\d+(?:\.\d+)?)%(?:\s+of\s+([^\s]+))?(?:\s+at\s+([^\s]+))?(?:\s+ETA\s+([^\s]+))?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex DouyinIdRegex = new Regex(
            @"(?:video/|modal_id=|note/)(\d{15,22})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex RouterDataRegex = new Regex(
            @"window\._ROUTER_DATA\s*=\s*(\{.*?\})</script>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex PlayAddrUrlRegex = new Regex(
            @"""play_addr""\s*:\s*\{[^}]*""url_list""\s*:\s*\[\s*""([^""]+)""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex DescRegex = new Regex(
            @"""desc""\s*:\s*""((?:\\.|[^""\\])*)""",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

        public VideoDownloaderWindow(ToolItem tool, DataStoreService dataStore, bool isDarkTheme)
        {
            InitializeComponent();
            _tool = tool ?? new ToolItem();
            _dataStore = dataStore;
            _isDarkTheme = isDarkTheme;
            _historyStore = new DouyinHistoryStore(ResolveToolBaseDir());
            AutoVideosGrid.ItemsSource = _autoVideos;

            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            }
            catch
            {
            }

            Loaded += delegate
            {
                DwmHelper.ApplyWindowDarkMode(this, _isDarkTheme);
            };

            if (!string.IsNullOrWhiteSpace(_tool.InstalledVersion))
            {
                VersionBadge.Text = _tool.InstalledVersion;
            }

            LoadPreferences();
            RefreshHistoryCountUi();
            UpdateAutoTargetDirPreview();
            UpdateAutoRunButtonText();
            _isInitializing = false;
        }

        private string ResolveToolBaseDir()
        {
            string baseDir = _tool.InstallDirectory;
            if (string.IsNullOrWhiteSpace(baseDir) && !string.IsNullOrWhiteSpace(_tool.TargetPath))
            {
                baseDir = Path.GetDirectoryName(_tool.TargetPath);
            }
            if (!string.IsNullOrWhiteSpace(baseDir) && Directory.Exists(baseDir))
            {
                return baseDir;
            }
            string preferred = @"E:\APP\DesktopToolboxTools\yt-dlp";
            if (Directory.Exists(@"E:\"))
            {
                try { if (!Directory.Exists(preferred)) Directory.CreateDirectory(preferred); } catch { }
                return preferred;
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopToolbox");
        }

        private string GetPrefsFilePath()
        {
            return Path.Combine(ResolveToolBaseDir(), "video_downloader_settings.json");
        }

        private void LoadPreferences()
        {
            string defaultSaveDir = ResolveDefaultSaveDir();
            VideoDownloaderPrefs prefs = null;

            try
            {
                string prefsPath = GetPrefsFilePath();
                if (File.Exists(prefsPath))
                {
                    string json = File.ReadAllText(prefsPath, Encoding.UTF8);
                    prefs = JsonHelper.Deserialize<VideoDownloaderPrefs>(json);
                }
            }
            catch
            {
            }

            if (prefs != null && !string.IsNullOrWhiteSpace(prefs.SaveDirectory))
            {
                SaveDirBox.Text = prefs.SaveDirectory.Trim();
            }
            else
            {
                SaveDirBox.Text = defaultSaveDir;
            }

            if (prefs != null)
            {
                _cookieDisabled = prefs.CookieDisabled;
                if (!_cookieDisabled && !string.IsNullOrWhiteSpace(prefs.CookieFilePath) && File.Exists(prefs.CookieFilePath))
                {
                    _cookieFilePath = prefs.CookieFilePath;
                }
            }

            if (prefs == null)
            {
                string defaultCookies = Path.Combine(defaultSaveDir, "cookies.txt");
                if (File.Exists(defaultCookies))
                {
                    _cookieFilePath = defaultCookies;
                }
            }

            if (prefs != null && string.Equals(prefs.FormatTag, "audio", StringComparison.OrdinalIgnoreCase))
            {
                FormatCombo.SelectedIndex = 1;
            }
            else
            {
                FormatCombo.SelectedIndex = 0;
            }

            if (prefs != null)
            {
                if (!string.IsNullOrWhiteSpace(prefs.LastAutoKeyword)) AutoKeywordBox.Text = prefs.LastAutoKeyword;
                if (!string.IsNullOrWhiteSpace(prefs.LastAutoInclude)) AutoIncludeBox.Text = prefs.LastAutoInclude;
                if (!string.IsNullOrWhiteSpace(prefs.LastAutoExclude)) AutoExcludeBox.Text = prefs.LastAutoExclude;
                AutoCountBox.Text = (prefs.AutoTargetCount > 0 ? prefs.AutoTargetCount : 10).ToString();
                AutoStartDownloadCheck.IsChecked = prefs.AutoStartDownload.HasValue ? prefs.AutoStartDownload.Value : true;
                AutoSubfolderCheck.IsChecked = prefs.AutoSubfolder.HasValue ? prefs.AutoSubfolder.Value : true;
                AutoSkipDupCheck.IsChecked = prefs.AutoSkipDuplicates.HasValue ? prefs.AutoSkipDuplicates.Value : true;
            }

            UpdateCookieStatusUi();
        }

        private void SavePreferences()
        {
            if (_isInitializing) return;
            try
            {
                string fmtTag = "mp4";
                ComboBoxItem fmtItem = FormatCombo.SelectedItem as ComboBoxItem;
                if (fmtItem != null && !string.IsNullOrWhiteSpace(Convert.ToString(fmtItem.Tag)))
                {
                    fmtTag = Convert.ToString(fmtItem.Tag);
                }

                int cnt = 10;
                int.TryParse((AutoCountBox.Text ?? string.Empty).Trim(), out cnt);
                if (cnt <= 0) cnt = 10;

                VideoDownloaderPrefs prefs = new VideoDownloaderPrefs
                {
                    SaveDirectory = (SaveDirBox.Text ?? string.Empty).Trim(),
                    CookieFilePath = _cookieFilePath ?? string.Empty,
                    CookieDisabled = _cookieDisabled,
                    FormatTag = fmtTag,
                    LastAutoKeyword = (AutoKeywordBox.Text ?? string.Empty).Trim(),
                    LastAutoInclude = (AutoIncludeBox.Text ?? string.Empty).Trim(),
                    LastAutoExclude = (AutoExcludeBox.Text ?? string.Empty).Trim(),
                    AutoTargetCount = cnt,
                    AutoStartDownload = AutoStartDownloadCheck.IsChecked == true,
                    AutoSubfolder = AutoSubfolderCheck.IsChecked == true,
                    AutoSkipDuplicates = AutoSkipDupCheck.IsChecked == true
                };

                string json = JsonHelper.Serialize(prefs, true);
                File.WriteAllText(GetPrefsFilePath(), json, Encoding.UTF8);
            }
            catch
            {
            }
        }

        private string ResolveDefaultSaveDir()
        {
            string preferred = @"E:\Downloads";
            try
            {
                if (Directory.Exists(@"E:\"))
                {
                    if (!Directory.Exists(preferred))
                    {
                        Directory.CreateDirectory(preferred);
                    }
                    return preferred;
                }
            }
            catch
            {
            }

            string fallback = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            return string.IsNullOrWhiteSpace(fallback) ? AppDomain.CurrentDomain.BaseDirectory : fallback;
        }

        private void UpdateCookieStatusUi()
        {
            if (!_cookieDisabled && !string.IsNullOrWhiteSpace(_cookieFilePath) && File.Exists(_cookieFilePath))
            {
                CookieStatusText.Text = "已加载：" + _cookieFilePath;
                ClearCookieBtn.IsEnabled = true;
            }
            else
            {
                _cookieFilePath = string.Empty;
                CookieStatusText.Text = "未启用（抖音及普通公开视频无需设置）";
                ClearCookieBtn.IsEnabled = false;
            }
        }

        private void RefreshHistoryCountUi()
        {
            if (HistoryCountText != null)
            {
                HistoryCountText.Text = string.Format("（已记录 {0} 个历史）", _historyStore.Count);
            }
        }

        private string ResolveAutoSaveDirectory()
        {
            string baseDir = (SaveDirBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(baseDir)) baseDir = ResolveDefaultSaveDir();
            if (AutoSubfolderCheck != null && AutoSubfolderCheck.IsChecked == true)
            {
                string kw = (AutoKeywordBox.Text ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(kw))
                {
                    string safeFolder = SanitizeFileName(kw, "抖音采集");
                    return Path.Combine(baseDir, safeFolder);
                }
            }
            return baseDir;
        }

        private void UpdateAutoTargetDirPreview()
        {
            if (AutoTargetDirPreview != null)
            {
                AutoTargetDirPreview.Text = "保存目录：" + ResolveAutoSaveDirectory() + "（可在「单条视频下载」中更改基础保存位置）";
            }
        }

        private void UpdateAutoRunButtonText()
        {
            if (AutoRunBtn != null && AutoStartDownloadCheck != null)
            {
                AutoRunBtn.Content = AutoStartDownloadCheck.IsChecked == true ? "一键搜索并自动下载" : "搜索并采集视频列表";
            }
        }

        private string ExtractFirstUrl(string rawText)
        {
            if (string.IsNullOrWhiteSpace(rawText)) return string.Empty;
            Match m = UrlExtractRegex.Match(rawText.Trim());
            if (!m.Success) return string.Empty;
            return m.Value.TrimEnd('.', ',', ';', ')', ']', '!', '?', '，', '。', '！', '？');
        }

        private static bool IsDouyinUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            try
            {
                Uri u = new Uri(url);
                string host = (u.Host ?? string.Empty).ToLowerInvariant();
                return host.EndsWith("douyin.com") || host.EndsWith("iesdouyin.com");
            }
            catch
            {
                return url.IndexOf("douyin.com", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }

        private bool IsAudioOnlySelected()
        {
            ComboBoxItem fmtItem = FormatCombo.SelectedItem as ComboBoxItem;
            return fmtItem != null && string.Equals(Convert.ToString(fmtItem.Tag), "audio", StringComparison.OrdinalIgnoreCase);
        }

        private void UrlInputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string raw = (UrlInputBox.Text ?? string.Empty).Trim();
            string extracted = ExtractFirstUrl(raw);
            if (!string.IsNullOrWhiteSpace(extracted) && !string.Equals(raw, extracted, StringComparison.Ordinal))
            {
                ExtractedUrlHint.Text = "已自动识别链接：" + extracted;
                ExtractedUrlHint.Visibility = Visibility.Visible;
            }
            else
            {
                ExtractedUrlHint.Visibility = Visibility.Collapsed;
            }
        }

        private void PasteUrlBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    UrlInputBox.Text = Clipboard.GetText().Trim();
                }
            }
            catch
            {
            }
        }

        private void ClearUrlBtn_Click(object sender, RoutedEventArgs e)
        {
            UrlInputBox.Clear();
            UrlInputBox.Focus();
        }

        private void SaveDirBox_LostFocus(object sender, RoutedEventArgs e)
        {
            SavePreferences();
            UpdateAutoTargetDirPreview();
        }

        private void FormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SavePreferences();
        }

        private void AutoConfig_Changed(object sender, TextChangedEventArgs e)
        {
            UpdateAutoTargetDirPreview();
        }

        private void AutoConfig_LostFocus(object sender, RoutedEventArgs e)
        {
            SavePreferences();
            UpdateAutoTargetDirPreview();
        }

        private void AutoOptionCheck_Click(object sender, RoutedEventArgs e)
        {
            UpdateAutoRunButtonText();
            UpdateAutoTargetDirPreview();
            SavePreferences();
        }

        private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult res = MessageBox.Show(
                this,
                "确定要清空已下载的抖音去重历史记录吗？（不会删除电脑上已保存的视频文件）",
                "清空去重历史",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes)
            {
                _historyStore.Clear();
                RefreshHistoryCountUi();
            }
        }

        private void BrowseSaveDir_Click(object sender, RoutedEventArgs e)
        {
            WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog();
            fbd.Description = "选择视频保存文件夹";
            if (Directory.Exists(SaveDirBox.Text))
            {
                fbd.SelectedPath = SaveDirBox.Text;
            }
            if (fbd.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(fbd.SelectedPath))
            {
                SaveDirBox.Text = fbd.SelectedPath;
                SavePreferences();
                UpdateAutoTargetDirPreview();
            }
        }

        private void OpenSaveDir_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderSafe((SaveDirBox.Text ?? string.Empty).Trim());
        }

        private void AutoOpenDirBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderSafe(ResolveAutoSaveDirectory());
        }

        private void OpenFolderSafe(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开文件夹：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SelectCookieFile_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择导出的登录凭证文件";
            ofd.Filter = "文本凭证文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
            if (!string.IsNullOrWhiteSpace(_cookieFilePath) && File.Exists(_cookieFilePath))
            {
                ofd.InitialDirectory = Path.GetDirectoryName(_cookieFilePath);
            }
            else if (Directory.Exists(SaveDirBox.Text))
            {
                ofd.InitialDirectory = SaveDirBox.Text;
            }
            if (ofd.ShowDialog(this) == true)
            {
                _cookieFilePath = ofd.FileName;
                _cookieDisabled = false;
                UpdateCookieStatusUi();
                SavePreferences();
            }
        }

        private void ClearCookieFile_Click(object sender, RoutedEventArgs e)
        {
            _cookieFilePath = string.Empty;
            _cookieDisabled = true;
            UpdateCookieStatusUi();
            SavePreferences();
        }

        private void ShowStatePanel(string state)
        {
            IdlePanel.Visibility = state == "idle" ? Visibility.Visible : Visibility.Collapsed;
            ProgressPanel.Visibility = state == "progress" ? Visibility.Visible : Visibility.Collapsed;
            SuccessPanel.Visibility = state == "success" ? Visibility.Visible : Visibility.Collapsed;
            ErrorPanel.Visibility = state == "error" ? Visibility.Visible : Visibility.Collapsed;

            if (state == "success")
            {
                ResultCard.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBrush");
                ResultCard.SetResourceReference(Border.BorderBrushProperty, "SuccessBrush");
            }
            else if (state == "error")
            {
                ResultCard.SetResourceReference(Border.BackgroundProperty, "DangerSoftBrush");
                ResultCard.SetResourceReference(Border.BorderBrushProperty, "DangerBrush");
            }
            else
            {
                ResultCard.SetResourceReference(Border.BackgroundProperty, "InputBackgroundBrush");
                ResultCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrushSubtle");
            }
        }

        private string FindFfmpegBinDir()
        {
            string toolBin = @"E:\APP\DesktopToolboxTools\FFmpeg-Builds\app\bin";
            if (File.Exists(Path.Combine(toolBin, "ffmpeg.exe"))) return toolBin;

            string appDir = Path.GetDirectoryName(_tool.TargetPath ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(appDir) && File.Exists(Path.Combine(appDir, "ffmpeg.exe")))
            {
                return appDir;
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] parts = pathEnv.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string dir = (parts[i] ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "ffmpeg.exe")))
                {
                    return dir;
                }
            }
            return string.Empty;
        }

        private string FindNodeExe()
        {
            string[] candidates = new string[]
            {
                @"E:\APP\nodejs\node.exe",
                @"E:\APP\DesktopToolboxTools\nodejs\node.exe"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                if (File.Exists(candidates[i])) return candidates[i];
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] parts = pathEnv.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                string dir = (parts[i] ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(dir)) continue;
                string p = Path.Combine(dir, "node.exe");
                if (File.Exists(p)) return p;
            }
            return string.Empty;
        }

        private bool IsSingleBusy()
        {
            return _runningProcess != null || _isNativeDownloading;
        }

        // ==================== 标签页 1：单条视频下载 ====================

        private void DownloadBtn_Click(object sender, RoutedEventArgs e)
        {
            if (IsSingleBusy()) return;

            string url = ExtractFirstUrl(UrlInputBox.Text);
            if (string.IsNullOrWhiteSpace(url))
            {
                ShowFriendlyError(
                    "未识别到有效的视频网址。",
                    "请检查您粘贴的内容中是否包含完整的网页链接地址。",
                    "输入内容中没有找到有效链接。");
                return;
            }

            string saveDir = (SaveDirBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(saveDir))
            {
                saveDir = ResolveDefaultSaveDir();
                SaveDirBox.Text = saveDir;
            }
            try
            {
                if (!Directory.Exists(saveDir)) Directory.CreateDirectory(saveDir);
            }
            catch (Exception ex)
            {
                ShowFriendlyError("无法创建保存文件夹。", "请更换一个有写入权限的保存位置。", ex.Message);
                return;
            }

            SavePreferences();
            bool audioOnly = IsAudioOnlySelected();

            if (IsDouyinUrl(url))
            {
                StartNativeDouyinDownload(url, saveDir, audioOnly);
                return;
            }

            if (string.IsNullOrWhiteSpace(_tool.TargetPath) || !File.Exists(_tool.TargetPath))
            {
                ShowFriendlyError("找不到下载核心程序。", "请检查工具目录是否存在，或在工具箱中重新定位。", _tool.TargetPath ?? string.Empty);
                return;
            }

            List<string> argsList = new List<string>();
            argsList.Add("--encoding utf-8");
            argsList.Add("--newline");
            argsList.Add("--no-playlist");

            if (!_cookieDisabled && !string.IsNullOrWhiteSpace(_cookieFilePath) && File.Exists(_cookieFilePath))
            {
                argsList.Add("--cookies \"" + _cookieFilePath + "\"");
            }

            string nodeExe = FindNodeExe();
            if (!string.IsNullOrWhiteSpace(nodeExe))
            {
                argsList.Add("--js-runtimes \"node:" + nodeExe + "\"");
            }

            string ffmpegDir = FindFfmpegBinDir();
            if (!string.IsNullOrWhiteSpace(ffmpegDir))
            {
                argsList.Add("--ffmpeg-location \"" + ffmpegDir + "\"");
            }

            if (audioOnly)
            {
                argsList.Add("-x --audio-format m4a");
            }
            else
            {
                argsList.Add("-f \"bv*+ba/b\" --merge-output-format mp4");
            }

            argsList.Add("-P \"" + saveDir + "\"");
            argsList.Add("-o \"%(title)s.%(ext)s\"");
            argsList.Add("\"" + url + "\"");

            StartDownloadProcess(string.Join(" ", argsList.ToArray()), saveDir);
        }

        /// <summary>
        /// 可复用的抖音直连无水印下载核心（供单条下载和关键词批量下载共用）
        /// </summary>
        private bool DownloadSingleDouyinVideoSync(
            string url,
            string saveDir,
            bool audioOnly,
            Func<bool> isCancelled,
            Action<double, long, long, double> onProgress,
            Action<string> onStage,
            out string savedFilePath,
            out string resolvedVideoId,
            out string resolvedTitle,
            out string errorSummary,
            out string errorAdvice,
            out string errorRaw)
        {
            savedFilePath = string.Empty;
            resolvedVideoId = string.Empty;
            resolvedTitle = string.Empty;
            errorSummary = string.Empty;
            errorAdvice = string.Empty;
            errorRaw = string.Empty;

            string tempPartFile = string.Empty;
            try
            {
                string targetShareUrl = url;
                Match idMatch = DouyinIdRegex.Match(url);
                if (idMatch.Success)
                {
                    resolvedVideoId = idMatch.Groups[1].Value;
                    if (url.IndexOf("v.douyin.com", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        targetShareUrl = "https://www.iesdouyin.com/share/video/" + resolvedVideoId + "/";
                    }
                }

                HttpWebRequest pageReq = (HttpWebRequest)WebRequest.Create(targetShareUrl);
                pageReq.Method = "GET";
                pageReq.UserAgent = MobileIosUserAgent;
                pageReq.AllowAutoRedirect = true;
                pageReq.Proxy = null;
                pageReq.Timeout = 20000;
                pageReq.ReadWriteTimeout = 20000;

                string html;
                string resolvedUri;
                using (HttpWebResponse pageResp = (HttpWebResponse)pageReq.GetResponse())
                {
                    resolvedUri = pageResp.ResponseUri != null ? pageResp.ResponseUri.AbsoluteUri : targetShareUrl;
                    using (StreamReader sr = new StreamReader(pageResp.GetResponseStream(), Encoding.UTF8))
                    {
                        html = sr.ReadToEnd();
                    }
                }

                if (isCancelled != null && isCancelled()) return false;

                Match resIdMatch = DouyinIdRegex.Match(resolvedUri);
                if (resIdMatch.Success) resolvedVideoId = resIdMatch.Groups[1].Value;

                Match routerMatch = RouterDataRegex.Match(html ?? string.Empty);
                if (!routerMatch.Success)
                {
                    errorSummary = "未能从抖音分享页解析到视频数据。";
                    errorAdvice = "请确认该抖音链接在浏览器中可以正常打开，且不是已删除或私密作品。";
                    errorRaw = "未找到页面视频数据（地址：" + resolvedUri + "）";
                    return false;
                }

                string routerJson = routerMatch.Groups[1].Value;
                Match playMatch = PlayAddrUrlRegex.Match(routerJson);
                if (!playMatch.Success)
                {
                    if (routerJson.IndexOf("\"images\":[{", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        errorSummary = "该抖音链接是「图文作品」，不是视频。";
                        errorAdvice = "当前下载器用于下载视频或音频，请跳过图文作品。";
                        errorRaw = "检测到图文类型。";
                    }
                    else
                    {
                        errorSummary = "未能提取到抖音视频播放地址。";
                        errorAdvice = "该作品可能受隐私限制或已被作者删除。";
                        errorRaw = "未找到视频播放直链。";
                    }
                    return false;
                }

                string rawVideoUrl = Regex.Unescape(playMatch.Groups[1].Value);
                string noWatermarkUrl = rawVideoUrl.Replace("/playwm/", "/play/");

                string title = string.Empty;
                Match descMatch = DescRegex.Match(routerJson);
                if (descMatch.Success)
                {
                    try { title = Regex.Unescape(descMatch.Groups[1].Value); }
                    catch { title = descMatch.Groups[1].Value; }
                }
                resolvedTitle = title;

                string fallbackId = string.IsNullOrWhiteSpace(resolvedVideoId) ? DateTime.Now.ToString("yyyyMMdd_HHmmss") : resolvedVideoId;
                string safeTitle = SanitizeFileName(title, "抖音视频_" + fallbackId);
                string mp4Path = Path.Combine(saveDir, safeTitle + ".mp4");
                tempPartFile = mp4Path + ".part";
                if (File.Exists(tempPartFile)) { try { File.Delete(tempPartFile); } catch { } }

                HttpWebRequest vidReq = (HttpWebRequest)WebRequest.Create(noWatermarkUrl);
                vidReq.Method = "GET";
                vidReq.UserAgent = MobileIosUserAgent;
                vidReq.Referer = "https://www.iesdouyin.com/";
                vidReq.AllowAutoRedirect = true;
                vidReq.Proxy = null;
                vidReq.Timeout = 25000;
                vidReq.ReadWriteTimeout = 30000;

                using (HttpWebResponse vidResp = (HttpWebResponse)vidReq.GetResponse())
                {
                    long totalBytes = vidResp.ContentLength;
                    using (Stream netStream = vidResp.GetResponseStream())
                    using (FileStream fs = new FileStream(tempPartFile, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[65536];
                        long downloaded = 0;
                        Stopwatch speedWatch = Stopwatch.StartNew();
                        long lastTick = 0;
                        int read;
                        while ((read = netStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (isCancelled != null && isCancelled()) break;
                            fs.Write(buffer, 0, read);
                            downloaded += read;

                            long nowMs = speedWatch.ElapsedMilliseconds;
                            if (nowMs - lastTick >= 150 || (totalBytes > 0 && downloaded >= totalBytes))
                            {
                                lastTick = nowMs;
                                double sec = Math.Max(0.1, nowMs / 1000.0);
                                double mbPerSec = (downloaded / 1048576.0) / sec;
                                double pct = totalBytes > 0 ? Math.Max(0, Math.Min(100.0, (downloaded * 100.0) / totalBytes)) : -1;
                                if (onProgress != null) onProgress(pct, downloaded, totalBytes, mbPerSec);
                            }
                        }
                    }
                }

                if (isCancelled != null && isCancelled())
                {
                    if (File.Exists(tempPartFile)) { try { File.Delete(tempPartFile); } catch { } }
                    return false;
                }

                mp4Path = MovePartToFinalPath(tempPartFile, mp4Path);
                tempPartFile = string.Empty;

                string finalPath = mp4Path;
                if (audioOnly)
                {
                    string ffmpegDir = FindFfmpegBinDir();
                    string ffmpegExe = string.IsNullOrWhiteSpace(ffmpegDir) ? string.Empty : Path.Combine(ffmpegDir, "ffmpeg.exe");
                    if (!string.IsNullOrWhiteSpace(ffmpegExe) && File.Exists(ffmpegExe))
                    {
                        if (onStage != null) onStage("正在提取纯音频...");
                        string m4aPath = Path.Combine(saveDir, safeTitle + ".m4a");
                        int ffExit;
                        ToolAdapterRegistry.CaptureCommandOutput(
                            ffmpegExe,
                            "-y -i \"" + mp4Path + "\" -vn -c:a copy \"" + m4aPath + "\"",
                            saveDir,
                            60000,
                            out ffExit);
                        if (ffExit == 0 && File.Exists(m4aPath))
                        {
                            try { File.Delete(mp4Path); } catch { }
                            finalPath = m4aPath;
                        }
                    }
                }

                savedFilePath = finalPath;
                if (!string.IsNullOrWhiteSpace(resolvedVideoId))
                {
                    _historyStore.MarkDownloaded(resolvedVideoId, resolvedTitle, finalPath);
                }
                return true;
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrWhiteSpace(tempPartFile) && File.Exists(tempPartFile))
                {
                    try { File.Delete(tempPartFile); } catch { }
                }
                errorSummary = "抖音视频下载失败（网络请求异常）。";
                errorAdvice = "请检查网络连接是否正常，确认该链接可在浏览器正常播放后重试。";
                errorRaw = ex.Message;
                return false;
            }
        }

        private void StartNativeDouyinDownload(string url, string saveDir, bool audioOnly)
        {
            _userStopped = false;
            _isNativeDownloading = true;
            _lastSavedFilePath = string.Empty;

            DownloadBtn.IsEnabled = false;
            StopBtn.Visibility = Visibility.Visible;
            StopBtn.IsEnabled = true;

            DownloadProgressBar.IsIndeterminate = true;
            DownloadProgressBar.Value = 0;
            ProgressTitleText.Text = "正在解析抖音无水印视频...";
            ProgressDetailText.Text = "直连解析视频地址中，请稍候...";
            ShowStatePanel("progress");

            _watch = Stopwatch.StartNew();

            ThreadPool.QueueUserWorkItem(delegate
            {
                string savedPath, vid, title, errSum, errAdv, errRaw;
                bool ok = DownloadSingleDouyinVideoSync(
                    url, saveDir, audioOnly,
                    delegate { return _userStopped; },
                    delegate(double pct, long dl, long total, double speed)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (!_isNativeDownloading) return;
                            if (pct >= 0)
                            {
                                DownloadProgressBar.IsIndeterminate = false;
                                DownloadProgressBar.Value = pct;
                                ProgressTitleText.Text = string.Format("正在下载抖音无水印视频... {0:0.0}%", pct);
                                ProgressDetailText.Text = string.Format("已下载 {0:0.00} 兆 / 共 {1:0.00} 兆  |  速度 {2:0.00} 兆/秒",
                                    dl / 1048576.0, total / 1048576.0, speed);
                            }
                            else
                            {
                                DownloadProgressBar.IsIndeterminate = true;
                                ProgressTitleText.Text = "正在下载抖音无水印视频...";
                                ProgressDetailText.Text = string.Format("已下载 {0:0.00} 兆  |  速度 {1:0.00} 兆/秒",
                                    dl / 1048576.0, speed);
                            }
                        }));
                    },
                    delegate(string stage)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            DownloadProgressBar.IsIndeterminate = true;
                            ProgressTitleText.Text = stage;
                            ProgressDetailText.Text = "即将完成，请稍候...";
                        }));
                    },
                    out savedPath, out vid, out title, out errSum, out errAdv, out errRaw);

                if (_userStopped)
                {
                    FinishNativeDouyinStopped();
                }
                else if (ok)
                {
                    FinishNativeDouyinSuccess(savedPath, saveDir);
                }
                else
                {
                    FinishNativeDouyinError(errSum, errAdv, errRaw, saveDir);
                }
            });
        }

        // ==================== 标签页 2：抖音关键词自动采集与批量下载 ====================

        private void SetAutoUiBusy(bool busy)
        {
            _isAutoBusy = busy;
            AutoRunBtn.IsEnabled = !busy;
            AutoKeywordBox.IsEnabled = !busy;
            AutoCountBox.IsEnabled = !busy;
            AutoIncludeBox.IsEnabled = !busy;
            AutoExcludeBox.IsEnabled = !busy;
            AutoStopBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            AutoDownloadSelectedBtn.IsEnabled = !busy && _autoVideos.Count > 0;
        }

        private void AutoRunBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isAutoBusy) return;
            string keyword = (AutoKeywordBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(keyword))
            {
                MessageBox.Show(this, "请先输入您想采集的抖音关键词（例如：公路车压弯）。", "请输入关键词", MessageBoxButton.OK, MessageBoxImage.Information);
                AutoKeywordBox.Focus();
                return;
            }

            int count = 10;
            if (!int.TryParse((AutoCountBox.Text ?? string.Empty).Trim(), out count) || count <= 0)
            {
                count = 10;
                AutoCountBox.Text = "10";
            }
            if (count > 100) count = 100;

            SavePreferences();
            UpdateAutoTargetDirPreview();

            bool autoStartDownload = AutoStartDownloadCheck.IsChecked == true;
            bool skipDup = AutoSkipDupCheck.IsChecked == true;
            bool audioOnly = IsAudioOnlySelected();
            string saveDir = ResolveAutoSaveDirectory();

            DouyinSearchOptions opts = new DouyinSearchOptions
            {
                Keyword = keyword,
                TargetCount = count,
                IncludeKeywords = (AutoIncludeBox.Text ?? string.Empty).Trim(),
                ExcludeKeywords = (AutoExcludeBox.Text ?? string.Empty).Trim(),
                SkipDuplicates = skipDup,
                ProfileDirectory = Path.Combine(ResolveToolBaseDir(), "douyin_browser_profile")
            };

            _autoVideos.Clear();
            SetAutoUiBusy(true);
            AutoProgressBar.IsIndeterminate = true;
            AutoProgressBar.Value = 0;
            AutoStatusText.Text = "正在启动专用浏览器并搜索抖音关键词“" + keyword + "”...";

            _autoCts = new CancellationTokenSource();
            CancellationToken ct = _autoCts.Token;

            ThreadPool.QueueUserWorkItem(delegate
            {
                DouyinSearchResult res = DouyinSearchCollector.Collect(
                    opts,
                    _historyStore,
                    delegate(string statusMsg)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { AutoStatusText.Text = statusMsg; }));
                    },
                    delegate(DouyinCollectedVideo discovered)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            _autoVideos.Add(discovered);
                            AutoProgressBar.IsIndeterminate = false;
                            AutoProgressBar.Value = Math.Min(100.0, (_autoVideos.Count * 100.0) / Math.Max(1, count));
                        }));
                    },
                    ct);

                if (res.Cancelled)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        AutoProgressBar.IsIndeterminate = false;
                        AutoStatusText.Text = string.Format("已手动停止采集（当前列表已保留 {0} 个视频）。", _autoVideos.Count);
                        SetAutoUiBusy(false);
                    }));
                    return;
                }

                if (!res.Success && res.Videos.Count == 0)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        AutoProgressBar.IsIndeterminate = false;
                        AutoStatusText.Text = "采集未能获取视频：" + (string.IsNullOrWhiteSpace(res.ErrorMessage) ? "未找到符合条件的新视频。" : res.ErrorMessage);
                        SetAutoUiBusy(false);
                    }));
                    return;
                }

                if (res.Videos.Count == 0)
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        AutoProgressBar.IsIndeterminate = false;
                        AutoProgressBar.Value = 100;
                        AutoStatusText.Text = string.Format("采集完成，未找到新的可下载视频（已跳过重复 {0} 个，条件过滤 {1} 个）。",
                            res.SkippedDuplicateCount, res.FilteredOutCount);
                        SetAutoUiBusy(false);
                    }));
                    return;
                }

                if (autoStartDownload)
                {
                    ExecuteBatchDownloadInBackground(res.Videos, saveDir, audioOnly, res.SkippedDuplicateCount, ct);
                }
                else
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        AutoProgressBar.IsIndeterminate = false;
                        AutoProgressBar.Value = 100;
                        AutoStatusText.Text = string.Format("✅ 采集完成！共发现 {0} 个符合条件的视频（已跳过重复 {1} 个）。勾选您需要的视频后点击「下载已勾选视频」即可。",
                            res.Videos.Count, res.SkippedDuplicateCount);
                        SetAutoUiBusy(false);
                    }));
                }
            });
        }

        private void AutoDownloadSelectedBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isAutoBusy) return;
            List<DouyinCollectedVideo> selected = new List<DouyinCollectedVideo>();
            for (int i = 0; i < _autoVideos.Count; i++)
            {
                if (_autoVideos[i].IsSelected && !_autoVideos[i].HasSavedFile)
                {
                    selected.Add(_autoVideos[i]);
                }
            }
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "当前没有勾选待下载的视频。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string saveDir = ResolveAutoSaveDirectory();
            bool audioOnly = IsAudioOnlySelected();
            SetAutoUiBusy(true);
            _autoCts = new CancellationTokenSource();
            CancellationToken ct = _autoCts.Token;

            ThreadPool.QueueUserWorkItem(delegate
            {
                ExecuteBatchDownloadInBackground(selected, saveDir, audioOnly, 0, ct);
            });
        }

        private void ExecuteBatchDownloadInBackground(
            List<DouyinCollectedVideo> targets,
            string saveDir,
            bool audioOnly,
            int skippedDupCount,
            CancellationToken ct)
        {
            try
            {
                if (!Directory.Exists(saveDir)) Directory.CreateDirectory(saveDir);
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    AutoStatusText.Text = "无法创建保存目录：" + ex.Message;
                    SetAutoUiBusy(false);
                }));
                return;
            }

            int total = targets.Count;
            int successCount = 0;
            int failCount = 0;

            for (int i = 0; i < total; i++)
            {
                if (ct.IsCancellationRequested) break;
                DouyinCollectedVideo item = targets[i];
                int index = i + 1;

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    item.StatusText = "解析无水印中...";
                    AutoProgressBar.IsIndeterminate = false;
                    AutoProgressBar.Value = ((index - 1) * 100.0) / Math.Max(1, total);
                    AutoStatusText.Text = string.Format("正在批量无水印下载：第 {0} / {1} 个 — {2}", index, total, item.Title);
                }));

                string savedPath, vid, title, errSum, errAdv, errRaw;
                bool ok = DownloadSingleDouyinVideoSync(
                    item.VideoUrl,
                    saveDir,
                    audioOnly,
                    delegate { return ct.IsCancellationRequested; },
                    delegate(double pct, long dl, long totalBytes, double speed)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            if (pct >= 0)
                            {
                                item.StatusText = string.Format("下载中 {0:0}%", pct);
                                double overall = (((index - 1) + pct / 100.0) * 100.0) / Math.Max(1, total);
                                AutoProgressBar.Value = Math.Min(100.0, overall);
                                AutoStatusText.Text = string.Format("正在批量无水印下载：第 {0} / {1} 个（{2:0.0}% · {3:0.00} 兆/秒）",
                                    index, total, pct, speed);
                            }
                            else
                            {
                                item.StatusText = "下载中...";
                            }
                        }));
                    },
                    delegate(string stage)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { item.StatusText = stage; }));
                    },
                    out savedPath, out vid, out title, out errSum, out errAdv, out errRaw);

                if (ct.IsCancellationRequested)
                {
                    Dispatcher.BeginInvoke(new Action(delegate { item.StatusText = "已停止"; }));
                    break;
                }

                if (ok)
                {
                    successCount++;
                    string sp = savedPath;
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        item.SavedFilePath = sp;
                        item.StatusText = "✅ 已完成";
                        RefreshHistoryCountUi();
                    }));
                }
                else
                {
                    failCount++;
                    string es = string.IsNullOrWhiteSpace(errSum) ? "下载失败" : errSum;
                    Dispatcher.BeginInvoke(new Action(delegate { item.StatusText = "❌ " + es; }));
                }

                // 每条之间短暂缓冲，避免频繁请求触发限流
                if (i + 1 < total && !ct.IsCancellationRequested)
                {
                    Thread.Sleep(600);
                }
            }

            Dispatcher.BeginInvoke(new Action(delegate
            {
                AutoProgressBar.IsIndeterminate = false;
                AutoProgressBar.Value = ct.IsCancellationRequested ? AutoProgressBar.Value : 100;
                if (ct.IsCancellationRequested)
                {
                    AutoStatusText.Text = string.Format("已停止任务：已完成 {0} 个，失败 {1} 个。保存目录：{2}", successCount, failCount, saveDir);
                }
                else
                {
                    string dupNote = skippedDupCount > 0 ? string.Format("，跳过重复 {0} 个", skippedDupCount) : string.Empty;
                    AutoStatusText.Text = string.Format("✅ 批量下载结束！成功 {0} 个，失败 {1} 个{2}。保存位置：{3}",
                        successCount, failCount, dupNote, saveDir);
                }
                RefreshHistoryCountUi();
                SetAutoUiBusy(false);
            }));
        }

        private void AutoStopBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_autoCts != null)
            {
                try { _autoCts.Cancel(); } catch { }
            }
            AutoStatusText.Text = "正在停止当前采集/下载任务，请稍候...";
        }

        private void AutoRowOpenFile_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            DouyinCollectedVideo item = btn != null ? btn.Tag as DouyinCollectedVideo : null;
            if (item == null || !item.HasSavedFile) return;
            try
            {
                Process.Start("explorer.exe", "/select,\"" + item.SavedFilePath + "\"");
            }
            catch
            {
            }
        }

        // ==================== 公共工具与原有 yt-dlp 逻辑 ====================

        private static string SanitizeFileName(string rawTitle, string fallback)
        {
            string s = (rawTitle ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsControl(c) || Array.IndexOf(invalid, c) >= 0) sb.Append('_');
                else sb.Append(c);
            }
            string cleaned = sb.ToString().Trim().TrimEnd('.');
            if (cleaned.Length > 80) cleaned = cleaned.Substring(0, 80).Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }

        private static string MovePartToFinalPath(string partPath, string desiredPath)
        {
            string target = desiredPath;
            if (File.Exists(target))
            {
                try
                {
                    File.Delete(target);
                }
                catch
                {
                    string dir = Path.GetDirectoryName(desiredPath);
                    string stem = Path.GetFileNameWithoutExtension(desiredPath);
                    string ext = Path.GetExtension(desiredPath);
                    target = Path.Combine(dir, stem + "_" + DateTime.Now.ToString("HHmmss") + ext);
                }
            }
            File.Move(partPath, target);
            return target;
        }

        private void FinishNativeDouyinStopped()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_watch != null) _watch.Stop();
                _isNativeDownloading = false;
                DownloadBtn.IsEnabled = true;
                StopBtn.Visibility = Visibility.Collapsed;
                ShowFriendlyError("已手动停止下载。", "您可以修改链接或设置后重新点击「开始下载」。", "用户已取消当前下载任务。");
            }));
        }

        private void FinishNativeDouyinSuccess(string finalPath, string saveDir)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_watch != null) _watch.Stop();
                long elapsed = _watch != null ? _watch.ElapsedMilliseconds : 0;
                _isNativeDownloading = false;
                DownloadBtn.IsEnabled = true;
                StopBtn.Visibility = Visibility.Collapsed;

                _lastSavedFilePath = finalPath;
                SuccessFileNameText.Text = "文件名称：" + Path.GetFileName(finalPath);
                SuccessSavePathText.Text = "保存位置：" + finalPath;
                PlayVideoBtn.IsEnabled = File.Exists(finalPath);
                RefreshHistoryCountUi();
                ShowStatePanel("success");

                if (_dataStore != null)
                {
                    _dataStore.AppendLog(new LaunchLogEntry
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        TaskId = "vid_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                        Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        ToolId = _tool.Id,
                        ToolName = _tool.Name,
                        ToolVersion = _tool.InstalledVersion ?? string.Empty,
                        GitHubRepo = _tool.GitHubRepo ?? string.Empty,
                        ToolTypeText = _tool.BehaviorBadgeText,
                        LaunchModeSummary = "视频下载器（抖音直连无水印）",
                        MaskedCommand = string.Empty,
                        WorkingDirectory = saveDir,
                        Status = LaunchResultStatus.ProcessStarted,
                        ExitCode = 0,
                        ElapsedMs = elapsed,
                        StandardOutput = "已下载：" + finalPath,
                        StandardError = string.Empty,
                        DiagnosticMessage = "抖音无水印视频下载成功",
                        LogFileHint = _dataStore.LogsFilePath
                    });
                }
            }));
        }

        private void FinishNativeDouyinError(string summary, string advice, string rawDetail, string saveDir)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_watch != null) _watch.Stop();
                long elapsed = _watch != null ? _watch.ElapsedMilliseconds : 0;
                _isNativeDownloading = false;
                DownloadBtn.IsEnabled = true;
                StopBtn.Visibility = Visibility.Collapsed;

                ShowFriendlyError(summary, advice, rawDetail);

                if (_dataStore != null)
                {
                    _dataStore.AppendLog(new LaunchLogEntry
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        TaskId = "vid_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                        Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        ToolId = _tool.Id,
                        ToolName = _tool.Name,
                        ToolVersion = _tool.InstalledVersion ?? string.Empty,
                        GitHubRepo = _tool.GitHubRepo ?? string.Empty,
                        ToolTypeText = _tool.BehaviorBadgeText,
                        LaunchModeSummary = "视频下载器（抖音解析）",
                        MaskedCommand = string.Empty,
                        WorkingDirectory = saveDir,
                        Status = LaunchResultStatus.ExitedQuicklyWithError,
                        ExitCode = 1,
                        ElapsedMs = elapsed,
                        StandardOutput = string.Empty,
                        StandardError = rawDetail ?? string.Empty,
                        DiagnosticMessage = summary,
                        LogFileHint = _dataStore.LogsFilePath
                    });
                }
            }));
        }

        private void StartDownloadProcess(string args, string saveDir)
        {
            _userStopped = false;
            _lastSavedFilePath = string.Empty;
            _errorLines.Clear();
            _allLines.Clear();

            DownloadBtn.IsEnabled = false;
            StopBtn.Visibility = Visibility.Visible;
            StopBtn.IsEnabled = true;

            DownloadProgressBar.IsIndeterminate = true;
            DownloadProgressBar.Value = 0;
            ProgressTitleText.Text = "正在解析视频信息...";
            ProgressDetailText.Text = "正在连接平台并获取最佳画质，请稍候...";
            ShowStatePanel("progress");

            _watch = Stopwatch.StartNew();

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _tool.TargetPath;
                psi.Arguments = args;
                if (!string.IsNullOrWhiteSpace(_tool.WorkingDirectory) && Directory.Exists(_tool.WorkingDirectory))
                {
                    psi.WorkingDirectory = _tool.WorkingDirectory;
                }
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                psi.StandardErrorEncoding = Encoding.UTF8;
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";

                Process p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { HandleOutputLine(ev.Data, false); }));
                    }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { HandleOutputLine(ev.Data, true); }));
                    }
                };
                p.Exited += delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate { OnProcessExited(p, saveDir); }));
                };

                _runningProcess = p;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                _runningProcess = null;
                DownloadBtn.IsEnabled = true;
                StopBtn.Visibility = Visibility.Collapsed;
                ShowFriendlyError("无法启动下载程序。", "请检查安全软件是否拦截了下载核心程序。", ex.Message);
            }
        }

        private void HandleOutputLine(string line, bool isError)
        {
            if (string.IsNullOrWhiteSpace(line)) return;

            if (_allLines.Length < 65536) _allLines.AppendLine(line);
            if (isError && _errorLines.Length < 16384) _errorLines.AppendLine(line);

            if (line.IndexOf("[Merger] Merging formats into \"", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int start = line.IndexOf('"');
                int end = line.LastIndexOf('"');
                if (start >= 0 && end > start)
                {
                    _lastSavedFilePath = line.Substring(start + 1, end - start - 1).Trim();
                }
                ProgressTitleText.Text = "正在合并高清音视频...";
                ProgressDetailText.Text = "即将完成，请稍候...";
                DownloadProgressBar.IsIndeterminate = true;
                return;
            }

            if (line.StartsWith("[ExtractAudio] Destination:", StringComparison.OrdinalIgnoreCase))
            {
                _lastSavedFilePath = line.Substring("[ExtractAudio] Destination:".Length).Trim();
                ProgressTitleText.Text = "正在保存音频文件...";
                return;
            }

            if (line.StartsWith("[download] Destination:", StringComparison.OrdinalIgnoreCase))
            {
                _lastSavedFilePath = line.Substring("[download] Destination:".Length).Trim();
                ProgressTitleText.Text = "正在下载...";
                return;
            }

            if (line.IndexOf("has already been downloaded", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                int idx = line.IndexOf("[download]");
                int endIdx = line.IndexOf("has already been downloaded", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0 && endIdx > idx + 10)
                {
                    string candidate = line.Substring(idx + 10, endIdx - idx - 10).Trim();
                    if (!string.IsNullOrWhiteSpace(candidate)) _lastSavedFilePath = candidate;
                }
                return;
            }

            Match pm = ProgressPercentRegex.Match(line);
            if (pm.Success)
            {
                double pct;
                if (double.TryParse(pm.Groups[1].Value, out pct))
                {
                    DownloadProgressBar.IsIndeterminate = false;
                    DownloadProgressBar.Value = Math.Max(0, Math.Min(100, pct));
                    string totalSize = pm.Groups[2].Value;
                    string speed = pm.Groups[3].Value;
                    string eta = pm.Groups[4].Value;

                    ProgressTitleText.Text = string.Format("正在下载视频... {0:0.0}%", pct);
                    StringBuilder detail = new StringBuilder();
                    if (!string.IsNullOrWhiteSpace(totalSize)) detail.Append("大小 ").Append(totalSize);
                    if (!string.IsNullOrWhiteSpace(speed)) detail.Append("  |  速度 ").Append(speed);
                    if (!string.IsNullOrWhiteSpace(eta)) detail.Append("  |  剩余 ").Append(eta);
                    ProgressDetailText.Text = detail.Length > 0 ? detail.ToString() : "下载中...";
                }
            }
        }

        private void OnProcessExited(Process p, string saveDir)
        {
            int code = -1;
            try { code = p.ExitCode; } catch { }
            if (_watch != null) _watch.Stop();
            long elapsed = _watch != null ? _watch.ElapsedMilliseconds : 0;

            try { p.Dispose(); } catch { }
            _runningProcess = null;
            DownloadBtn.IsEnabled = true;
            StopBtn.Visibility = Visibility.Collapsed;

            if (_userStopped)
            {
                ShowFriendlyError("已手动停止下载。", "您可以修改链接或设置后重新点击「开始下载」。", "用户已取消当前下载任务。");
                return;
            }

            if (code == 0)
            {
                string finalPath = _lastSavedFilePath;
                if (string.IsNullOrWhiteSpace(finalPath) || !File.Exists(finalPath)) finalPath = saveDir;
                else _lastSavedFilePath = finalPath;

                SuccessFileNameText.Text = "文件名称：" + (File.Exists(finalPath) ? Path.GetFileName(finalPath) : "已保存到指定文件夹");
                SuccessSavePathText.Text = "保存位置：" + finalPath;
                PlayVideoBtn.IsEnabled = File.Exists(finalPath);
                ShowStatePanel("success");
            }
            else
            {
                string rawErr = _errorLines.ToString().Trim();
                if (string.IsNullOrWhiteSpace(rawErr)) rawErr = _allLines.ToString().Trim();
                DiagnoseAndShowError(rawErr);
            }

            if (_dataStore != null)
            {
                _dataStore.AppendLog(new LaunchLogEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    TaskId = "vid_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    ToolId = _tool.Id,
                    ToolName = _tool.Name,
                    ToolVersion = _tool.InstalledVersion ?? string.Empty,
                    GitHubRepo = _tool.GitHubRepo ?? string.Empty,
                    ToolTypeText = _tool.BehaviorBadgeText,
                    LaunchModeSummary = "视频下载器",
                    MaskedCommand = string.Empty,
                    WorkingDirectory = saveDir,
                    Status = code == 0 ? LaunchResultStatus.ProcessStarted : LaunchResultStatus.ExitedQuicklyWithError,
                    ExitCode = code,
                    ElapsedMs = elapsed,
                    StandardOutput = _allLines.ToString(),
                    StandardError = _errorLines.ToString(),
                    DiagnosticMessage = code == 0 ? "视频下载成功" : "视频下载失败 ExitCode=" + code,
                    LogFileHint = _dataStore.LogsFilePath
                });
            }
        }

        private void DiagnoseAndShowError(string rawErr)
        {
            string lower = (rawErr ?? string.Empty).ToLowerInvariant();
            string summary;
            string advice;

            if (lower.Contains("sign in to confirm you") || lower.Contains("not a bot"))
            {
                summary = "网站要求验证登录身份（判定为访客风控）";
                advice = "请在上方「登录凭证」中选择您已登录账号导出的凭证文件；如果已加载仍报错，说明凭证已过期或未登录成功，请重新导出后再试，或切换代理节点。";
            }
            else if (lower.Contains("fresh cookies needed"))
            {
                summary = "该平台需要最新的登录凭证才能读取视频";
                advice = "请用浏览器扩展重新导出最新的登录凭证文件并在上方加载后再重试。";
            }
            else if (lower.Contains("http error 502") || lower.Contains("proxyerror") || lower.Contains("timed out") || lower.Contains("unable to download webpage") || lower.Contains("connection"))
            {
                summary = "网络连接失败或代理节点异常";
                advice = "请检查电脑能否正常打开该视频网站，或切换一下您的网络代理节点后再试。";
            }
            else if (lower.Contains("signature solving failed") || lower.Contains("n challenge") || lower.Contains("only images are available"))
            {
                summary = "视频地址解密失败（缺少脚本解密环境）";
                advice = "请确认电脑已安装脚本运行环境，或尝试将下载核心程序更新到最新版本。";
            }
            else if (lower.Contains("unsupported url") || lower.Contains("is not a valid url"))
            {
                summary = "链接格式不支持或不是有效的视频页面";
                advice = "请确认粘贴的是完整的视频播放页网址，不要包含无效字符。";
            }
            else if (lower.Contains("video unavailable") || lower.Contains("private video") || lower.Contains("removed"))
            {
                summary = "视频不可用（可能已被删除、设为私密或有地区限制）";
                advice = "请先在浏览器中确认该视频可以正常播放。";
            }
            else
            {
                summary = "下载过程中出现异常";
                advice = "请查看下方提炼出的具体错误提示，检查链接、网络或登录凭证后重试。";
            }

            ShowFriendlyError(summary, advice, ExtractConciseErrorLines(rawErr));
        }

        private string ExtractConciseErrorLines(string rawErr)
        {
            if (string.IsNullOrWhiteSpace(rawErr)) return "未知错误（未返回具体错误文本）。";
            string[] lines = rawErr.Replace("\r\n", "\n").Split('\n');
            List<string> picked = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i].Trim();
                if (l.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)) picked.Add(l);
            }
            if (picked.Count == 0)
            {
                for (int i = Math.Max(0, lines.Length - 4); i < lines.Length; i++)
                {
                    string l = lines[i].Trim();
                    if (!string.IsNullOrWhiteSpace(l)) picked.Add(l);
                }
            }
            return string.Join("\r\n", picked.ToArray());
        }

        private void ShowFriendlyError(string summary, string advice, string rawDetail)
        {
            ErrorSummaryText.Text = "出错原因：" + summary;
            ErrorAdviceText.Text = "解决建议：" + advice;
            ErrorRawTextBox.Text = rawDetail ?? string.Empty;
            ShowStatePanel("error");
        }

        private void StopBtn_Click(object sender, RoutedEventArgs e)
        {
            _userStopped = true;
            if (_runningProcess != null)
            {
                try { if (!_runningProcess.HasExited) _runningProcess.Kill(); } catch { }
            }
        }

        private void OpenSavedFileFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_lastSavedFilePath) && File.Exists(_lastSavedFilePath))
                {
                    Process.Start("explorer.exe", "/select,\"" + _lastSavedFilePath + "\"");
                    return;
                }
                OpenSaveDir_Click(sender, e);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开文件位置失败：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void PlaySavedFile_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(_lastSavedFilePath) || !File.Exists(_lastSavedFilePath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(_lastSavedFilePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法直接播放：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CopyErrorBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string txt = ErrorSummaryText.Text + "\r\n" + ErrorAdviceText.Text + "\r\n" + ErrorRawTextBox.Text;
                Clipboard.SetText(txt);
                MessageBox.Show(this, "错误信息已复制到剪贴板。", "已复制", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch
            {
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            SavePreferences();

            bool runningProc = false;
            if (_runningProcess != null)
            {
                try { runningProc = !_runningProcess.HasExited; } catch { }
            }

            if (runningProc || _isNativeDownloading || _isAutoBusy)
            {
                MessageBoxResult res = MessageBox.Show(
                    this,
                    "当前仍有采集或下载任务正在运行，关闭窗口将停止任务，确定要关闭吗？",
                    "确认关闭",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
                _userStopped = true;
                if (_autoCts != null) { try { _autoCts.Cancel(); } catch { } }
                if (runningProc) { try { _runningProcess.Kill(); } catch { } }
            }
        }
    }
}
