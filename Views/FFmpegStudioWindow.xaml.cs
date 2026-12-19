using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;
using DesktopToolbox.Services;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using DrawingImaging = System.Drawing.Imaging;
using WinForms = System.Windows.Forms;

namespace DesktopToolbox.Views
{
    public class GifFrameTimingInfo
    {
        public int FrameIndex { get; set; }
        public int DelayMs { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int DisposalMethod { get; set; }
        public BitmapSource CompositedPreview { get; set; }

        public override string ToString()
        {
            return string.Format("第 {0:D3} 帧  |  延迟 {1} ms  |  局部区域 {2}x{3} @ ({4},{5})",
                FrameIndex + 1, DelayMs, Width, Height, Left, Top);
        }
    }

    public class SeqFrameEntry
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }

        public override string ToString()
        {
            return string.Format("{0}   ({1})", FileName, FilePath);
        }
    }

    public partial class FFmpegStudioWindow : Window
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int StrCmpLogicalW(string psz1, string psz2);

        private readonly ToolItem _tool;
        private readonly DataStoreService _dataStore;
        private readonly ObservableCollection<SeqFrameEntry> _seqFrames = new ObservableCollection<SeqFrameEntry>();
        private readonly List<GifFrameTimingInfo> _gifFrames = new List<GifFrameTimingInfo>();

        private Process _activeProcess;
        private readonly DispatcherTimer _previewTimer;
        private int _previewIndex = 0;
        private bool _isPlayingSeq = false;
        private bool _isPlayingSheet = false;
        private List<BitmapSource> _sheetPreviewSlices = new List<BitmapSource>();
        private int _sheetLoopIndex = 0;

        public FFmpegStudioWindow(ToolItem tool, DataStoreService dataStore, bool isDarkTheme)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);
            _tool = tool ?? new ToolItem { Name = "FFmpeg" };
            _dataStore = dataStore;

            FfmpegPathText.Text = "FFmpeg 可执行路径：" + (_tool.TargetPath ?? string.Empty);
            FfmpegPathText.ToolTip = _tool.TargetPath;
            FfmpegVersionBadge.Text = string.IsNullOrWhiteSpace(_tool.InstalledVersion)
                ? "FFmpeg CLI"
                : _tool.InstalledVersion;

            string defaultOutBase = @"E:\Downloads\FFmpegOutput";
            VidOutDirBox.Text = Path.Combine(defaultOutBase, "video_frames");
            GifOutDirBox.Text = Path.Combine(defaultOutBase, "gif_frames");
            Mp4OutPathBox.Text = Path.Combine(defaultOutBase, "output.mp4");
            OutGifPathBox.Text = Path.Combine(defaultOutBase, "output.gif");
            ApngOutPathBox.Text = Path.Combine(defaultOutBase, "output.apng");
            SheetOutPathBox.Text = Path.Combine(defaultOutBase, "sprite_sheet.png");

            SeqListBoxMp4.ItemsSource = _seqFrames;
            SeqListBoxGif.ItemsSource = _seqFrames;
            SeqListBoxApng.ItemsSource = _seqFrames;

            _previewTimer = new DispatcherTimer();
            _previewTimer.Tick += PreviewTimer_Tick;

            if (!string.IsNullOrWhiteSpace(_tool.CliCapabilitiesSummary))
            {
                AppendLog("[已保存能力摘要] " + _tool.CliCapabilitiesSummary.Replace("\n", " | "));
            }
        }

        private string FfmpegExePath
        {
            get { return _tool != null ? (_tool.TargetPath ?? string.Empty) : string.Empty; }
        }

        private void CheckVersionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(FfmpegExePath) || !File.Exists(FfmpegExePath))
            {
                MessageBox.Show(this, "找不到 ffmpeg.exe：" + FfmpegExePath, "文件缺失", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            int code;
            string output = ToolAdapterRegistry.CaptureCommandOutput(FfmpegExePath, "-version", _tool.WorkingDirectory, 5000, out code);
            AppendLog("=== ffmpeg -version (ExitCode=" + code + ") ===");
            AppendLog(output);
            if (code == 0 && !string.IsNullOrWhiteSpace(output))
            {
                string[] lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length > 0)
                {
                    FfmpegVersionBadge.Text = lines[0].Replace("ffmpeg version ", "").Split(' ')[0];
                }
                StudioStatusText.Text = "FFmpeg 运行环境检测正常（ExitCode=0）。";
            }
            else
            {
                StudioStatusText.Text = "FFmpeg 版本探测返回异常 ExitCode=" + code;
            }
        }

        #region Tab 1: 视频提取 PNG 序列帧

        private void BrowseVidInput_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择要提取帧的视频文件";
            ofd.Filter = "视频文件 (*.mp4;*.mov;*.webm;*.mkv;*.avi;*.flv)|*.mp4;*.mov;*.webm;*.mkv;*.avi;*.flv|所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) == true)
            {
                VidInputBox.Text = ofd.FileName;
                string dirName = Path.GetFileNameWithoutExtension(ofd.FileName) + "_frames";
                VidOutDirBox.Text = Path.Combine(Path.GetDirectoryName(ofd.FileName), dirName);
            }
        }

        private void BrowseVidOutDir_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                if (Directory.Exists(VidOutDirBox.Text)) fbd.SelectedPath = VidOutDirBox.Text;
                if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    VidOutDirBox.Text = fbd.SelectedPath;
                }
            }
        }

        public static string BuildVideoExtractArguments(
            string inputVideo,
            string outputDir,
            bool useTimeRange,
            string startTime,
            string endTime,
            string modeTag,
            double rateValue,
            bool keepOriginalResolution,
            string widthText,
            string heightText,
            string prefix,
            int digits,
            bool overwrite)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(overwrite ? "-y " : "-n ");

            if (useTimeRange)
            {
                if (!string.IsNullOrWhiteSpace(startTime)) sb.Append("-ss \"").Append(startTime.Trim()).Append("\" ");
                if (!string.IsNullOrWhiteSpace(endTime)) sb.Append("-to \"").Append(endTime.Trim()).Append("\" ");
            }

            sb.Append("-i \"").Append(inputVideo).Append("\" ");

            List<string> filters = new List<string>();
            if (string.Equals(modeTag, "interval", StringComparison.OrdinalIgnoreCase))
            {
                string secStr = rateValue.ToString(CultureInfo.InvariantCulture);
                filters.Add("fps=1/" + secStr);
            }
            else if (string.Equals(modeTag, "step", StringComparison.OrdinalIgnoreCase))
            {
                int n = Math.Max(1, (int)Math.Round(rateValue));
                filters.Add(string.Format("select=not(mod(n\\,{0}))", n));
            }
            else
            {
                string fpsStr = rateValue.ToString(CultureInfo.InvariantCulture);
                filters.Add("fps=" + fpsStr);
            }

            if (!keepOriginalResolution)
            {
                string w = string.IsNullOrWhiteSpace(widthText) ? "-1" : widthText.Trim();
                string h = string.IsNullOrWhiteSpace(heightText) ? "-1" : heightText.Trim();
                filters.Add(string.Format("scale={0}:{1}:flags=lanczos", w, h));
            }

            sb.Append("-vf \"").Append(string.Join(",", filters.ToArray())).Append("\" ");
            if (string.Equals(modeTag, "step", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("-fps_mode vfr ");
            }

            string cleanPrefix = string.IsNullOrEmpty(prefix) ? "frame_" : prefix.Trim();
            int safeDigits = Math.Max(2, Math.Min(8, digits));
            string pattern = Path.Combine(outputDir, string.Format("{0}%0{1}d.png", cleanPrefix, safeDigits));
            sb.Append("-pix_fmt rgba \"").Append(pattern).Append("\"");
            return sb.ToString();
        }

        private void RunVidExtractBtn_Click(object sender, RoutedEventArgs e)
        {
            string input = (VidInputBox.Text ?? string.Empty).Trim();
            string outDir = (VidOutDirBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(input) || !File.Exists(input))
            {
                MessageBox.Show(this, "请先选择有效的输入视频文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(outDir))
            {
                MessageBox.Show(this, "请指定输出文件夹。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            double rateVal;
            if (!double.TryParse((VidRateBox.Text ?? "5").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out rateVal) || rateVal <= 0)
            {
                MessageBox.Show(this, "请输入大于 0 的有效帧率/间隔/步长数值。", "参数错误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            int digits;
            if (!int.TryParse((VidDigitsBox.Text ?? "4").Trim(), out digits)) digits = 4;
            ComboBoxItem modeItem = VidModeCombo.SelectedItem as ComboBoxItem;
            string modeTag = modeItem != null && modeItem.Tag != null ? modeItem.Tag.ToString() : "fps";

            string prefix = (VidPrefixBox.Text ?? "frame_").Trim();
            string args = BuildVideoExtractArguments(
                input, outDir, VidRangeRadio.IsChecked == true,
                VidStartBox.Text, VidEndBox.Text, modeTag, rateVal,
                VidKeepResCheck.IsChecked == true, VidWidthBox.Text, VidHeightBox.Text,
                prefix, digits, VidOverwriteCheck.IsChecked == true);

            VidResultSummaryText.Text = "正在提取 PNG 序列帧...";
            RunFfmpegAsync(args, "视频提取 PNG 序列帧", delegate(bool ok, string summary)
            {
                if (ok)
                {
                    string[] pngs = Directory.GetFiles(outDir, prefix + "*.png");
                    Array.Sort(pngs, StrCmpLogicalW);
                    VidResultSummaryText.Text = string.Format("提取完成：共生成 {0} 张 PNG 序列帧。\n目录：{1}", pngs.Length, outDir);
                    if (pngs.Length > 0)
                    {
                        VidPreviewImage.Source = LoadBitmapFrozen(pngs[0]);
                    }
                }
                else
                {
                    VidResultSummaryText.Text = "提取失败：" + summary;
                }
            });
        }

        private void OpenVidOutBtn_Click(object sender, RoutedEventArgs e)
        {
            string dir = (VidOutDirBox.Text ?? string.Empty).Trim();
            if (Directory.Exists(dir))
            {
                try { Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
            }
        }

        #endregion

        #region Tab 2: GIF 拆分为 PNG（真实时序与局部更新画布还原）

        public static List<GifFrameTimingInfo> AnalyzeGifTiming(string gifPath, bool renderCompositePreviews)
        {
            List<GifFrameTimingInfo> result = new List<GifFrameTimingInfo>();
            if (string.IsNullOrWhiteSpace(gifPath) || !File.Exists(gifPath)) return result;

            using (FileStream fs = new FileStream(gifPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                GifBitmapDecoder decoder = new GifBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                int canvasW = decoder.Frames.Count > 0 ? decoder.Frames[0].PixelWidth : 0;
                int canvasH = decoder.Frames.Count > 0 ? decoder.Frames[0].PixelHeight : 0;

                try
                {
                    BitmapMetadata globalMeta = decoder.Metadata as BitmapMetadata;
                    if (globalMeta != null)
                    {
                        object wObj = globalMeta.GetQuery("/logscrdesc/Width");
                        object hObj = globalMeta.GetQuery("/logscrdesc/Height");
                        if (wObj != null) canvasW = Math.Max(canvasW, Convert.ToInt32(wObj));
                        if (hObj != null) canvasH = Math.Max(canvasH, Convert.ToInt32(hObj));
                    }
                }
                catch
                {
                }

                Drawing.Bitmap canvasBmp = renderCompositePreviews && canvasW > 0 && canvasH > 0
                    ? new Drawing.Bitmap(canvasW, canvasH, DrawingImaging.PixelFormat.Format32bppArgb)
                    : null;
                Drawing.Bitmap backupBmp = null;

                try
                {
                    for (int i = 0; i < decoder.Frames.Count; i++)
                    {
                        BitmapFrame frame = decoder.Frames[i];
                        int delayMs = 100;
                        int disposal = 0;
                        int left = 0, top = 0, w = frame.PixelWidth, h = frame.PixelHeight;

                        try
                        {
                            BitmapMetadata fmeta = frame.Metadata as BitmapMetadata;
                            if (fmeta != null)
                            {
                                object dObj = fmeta.GetQuery("/grctlext/Delay");
                                if (dObj != null)
                                {
                                    int ticks = Convert.ToInt32(dObj);
                                    delayMs = ticks > 0 ? ticks * 10 : 100;
                                }
                                object dispObj = fmeta.GetQuery("/grctlext/Disposal");
                                if (dispObj != null) disposal = Convert.ToInt32(dispObj);
                                object lObj = fmeta.GetQuery("/imgdesc/Left");
                                object tObj = fmeta.GetQuery("/imgdesc/Top");
                                object wObj = fmeta.GetQuery("/imgdesc/Width");
                                object hObj = fmeta.GetQuery("/imgdesc/Height");
                                if (lObj != null) left = Convert.ToInt32(lObj);
                                if (tObj != null) top = Convert.ToInt32(tObj);
                                if (wObj != null) w = Convert.ToInt32(wObj);
                                if (hObj != null) h = Convert.ToInt32(hObj);
                            }
                        }
                        catch
                        {
                        }

                        BitmapSource preview = null;
                        if (canvasBmp != null)
                        {
                            if (disposal == 3)
                            {
                                if (backupBmp != null) backupBmp.Dispose();
                                backupBmp = (Drawing.Bitmap)canvasBmp.Clone();
                            }

                            using (Drawing.Bitmap frameGdi = BitmapSourceToGdiBitmap(frame))
                            using (Drawing.Graphics g = Drawing.Graphics.FromImage(canvasBmp))
                            {
                                g.CompositingMode = Drawing2D.CompositingMode.SourceOver;
                                g.DrawImage(frameGdi, left, top, w, h);
                            }

                            preview = GdiBitmapToFrozenSource(canvasBmp);

                            if (disposal == 2)
                            {
                                using (Drawing.Graphics gClear = Drawing.Graphics.FromImage(canvasBmp))
                                {
                                    gClear.CompositingMode = Drawing2D.CompositingMode.SourceCopy;
                                    gClear.FillRectangle(Drawing.Brushes.Transparent, left, top, w, h);
                                }
                            }
                            else if (disposal == 3 && backupBmp != null)
                            {
                                canvasBmp.Dispose();
                                canvasBmp = (Drawing.Bitmap)backupBmp.Clone();
                            }
                        }

                        result.Add(new GifFrameTimingInfo
                        {
                            FrameIndex = i,
                            DelayMs = delayMs,
                            Left = left,
                            Top = top,
                            Width = w,
                            Height = h,
                            DisposalMethod = disposal,
                            CompositedPreview = preview
                        });
                    }
                }
                finally
                {
                    if (canvasBmp != null) canvasBmp.Dispose();
                    if (backupBmp != null) backupBmp.Dispose();
                }
            }
            return result;
        }

        private void BrowseGifInput_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择要拆分帧的 GIF 文件";
            ofd.Filter = "GIF 动图 (*.gif)|*.gif|所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) != true) return;

            GifInputBox.Text = ofd.FileName;
            GifOutDirBox.Text = Path.Combine(Path.GetDirectoryName(ofd.FileName), Path.GetFileNameWithoutExtension(ofd.FileName) + "_pngs");

            try
            {
                _gifFrames.Clear();
                List<GifFrameTimingInfo> parsed = AnalyzeGifTiming(ofd.FileName, true);
                _gifFrames.AddRange(parsed);
                GifFramesListBox.ItemsSource = null;
                GifFramesListBox.ItemsSource = _gifFrames;

                int totalMs = 0;
                HashSet<int> uniqueDelays = new HashSet<int>();
                for (int i = 0; i < _gifFrames.Count; i++)
                {
                    totalMs += _gifFrames[i].DelayMs;
                    uniqueDelays.Add(_gifFrames[i].DelayMs);
                }

                GifMetaSummaryText.Text = string.Format("共 {0} 帧 | 总时长 {1} ms | {2}",
                    _gifFrames.Count, totalMs,
                    uniqueDelays.Count > 1 ? "检测到变速帧时序（每帧延迟不同）" : "等间隔帧时序");
                if (_gifFrames.Count > 0) GifFramesListBox.SelectedIndex = 0;
                AppendLog("已解析 GIF：" + Path.GetFileName(ofd.FileName) + "，" + GifMetaSummaryText.Text);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "解析 GIF 失败：" + ex.Message, "解析错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void GifFramesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            GifFrameTimingInfo item = GifFramesListBox.SelectedItem as GifFrameTimingInfo;
            if (item != null)
            {
                GifPreviewImage.Source = item.CompositedPreview;
            }
        }

        private void BrowseGifOutDir_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    GifOutDirBox.Text = fbd.SelectedPath;
                }
            }
        }

        private void ExportGifFramesBtn_Click(object sender, RoutedEventArgs e)
        {
            string gifPath = (GifInputBox.Text ?? string.Empty).Trim();
            string outDir = (GifOutDirBox.Text ?? string.Empty).Trim();
            string prefix = string.IsNullOrWhiteSpace(GifPrefixBox.Text) ? "gif_" : GifPrefixBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(gifPath) || !File.Exists(gifPath))
            {
                MessageBox.Show(this, "请先选择要拆分的 GIF 文件。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (string.IsNullOrWhiteSpace(outDir))
            {
                MessageBox.Show(this, "请指定输出目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            if (_gifFrames.Count == 0)
            {
                _gifFrames.AddRange(AnalyzeGifTiming(gifPath, false));
            }

            string pattern = Path.Combine(outDir, prefix + "%04d.png");
            // FFmpeg -fps_mode passthrough 自动完整还原 GIF 局部更新处置帧并输出带透明通道 rgba PNG
            string args = string.Format("-y -i \"{0}\" -fps_mode passthrough -pix_fmt rgba \"{1}\"", gifPath, pattern);

            bool saveTiming = GifExportTimingCheck.IsChecked == true;
            RunFfmpegAsync(args, "GIF 拆分为透明 PNG 序列帧", delegate(bool ok, string summary)
            {
                if (ok && saveTiming)
                {
                    WriteGifTimingJson(outDir, prefix, _gifFrames);
                }
            });
        }

        public static void WriteGifTimingJson(string outDir, string prefix, List<GifFrameTimingInfo> frames)
        {
            List<Dictionary<string, object>> items = new List<Dictionary<string, object>>();
            for (int i = 0; i < frames.Count; i++)
            {
                GifFrameTimingInfo f = frames[i];
                items.Add(new Dictionary<string, object>
                {
                    { "index", f.FrameIndex },
                    { "file", string.Format("{0}{1:D4}.png", prefix, i + 1) },
                    { "delayMs", f.DelayMs },
                    { "disposalMethod", f.DisposalMethod },
                    { "left", f.Left },
                    { "top", f.Top },
                    { "width", f.Width },
                    { "height", f.Height }
                });
            }
            Dictionary<string, object> root = new Dictionary<string, object>
            {
                { "frameCount", frames.Count },
                { "frames", items }
            };
            File.WriteAllText(Path.Combine(outDir, "frames_timing.json"), JsonHelper.Serialize(root, true), new UTF8Encoding(false));
        }

        #endregion

        #region Tab 3-6 共用图片序列管理 + MP4/GIF/APNG/SpriteSheet

        public static List<string> NaturalSortPaths(IEnumerable<string> paths)
        {
            List<string> list = new List<string>(paths);
            list.Sort(delegate(string a, string b)
            {
                return StrCmpLogicalW(Path.GetFileName(a), Path.GetFileName(b));
            });
            return list;
        }

        private void ImportSeqImages_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "批量导入 PNG / 图片序列（支持多选）";
            ofd.Multiselect = true;
            ofd.Filter = "图片序列 (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp|所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) != true) return;

            List<string> sorted = NaturalSortPaths(ofd.FileNames);
            for (int i = 0; i < sorted.Count; i++)
            {
                _seqFrames.Add(new SeqFrameEntry { FilePath = sorted[i], FileName = Path.GetFileName(sorted[i]) });
            }
            UpdateSeqHeaderCount();
            if (SeqListBoxMp4.Items.Count > 0 && SeqListBoxMp4.SelectedIndex < 0)
            {
                SeqListBoxMp4.SelectedIndex = 0;
            }
        }

        private void SortSeqNatural_Click(object sender, RoutedEventArgs e)
        {
            List<string> paths = new List<string>();
            for (int i = 0; i < _seqFrames.Count; i++) paths.Add(_seqFrames[i].FilePath);
            List<string> sorted = NaturalSortPaths(paths);
            _seqFrames.Clear();
            for (int i = 0; i < sorted.Count; i++)
            {
                _seqFrames.Add(new SeqFrameEntry { FilePath = sorted[i], FileName = Path.GetFileName(sorted[i]) });
            }
            UpdateSeqHeaderCount();
        }

        private void MoveSeqUp_Click(object sender, RoutedEventArgs e)
        {
            int idx = GetActiveSeqSelectedIndex();
            if (idx > 0)
            {
                SeqFrameEntry item = _seqFrames[idx];
                _seqFrames.RemoveAt(idx);
                _seqFrames.Insert(idx - 1, item);
                SetActiveSeqSelectedIndex(idx - 1);
            }
        }

        private void MoveSeqDown_Click(object sender, RoutedEventArgs e)
        {
            int idx = GetActiveSeqSelectedIndex();
            if (idx >= 0 && idx < _seqFrames.Count - 1)
            {
                SeqFrameEntry item = _seqFrames[idx];
                _seqFrames.RemoveAt(idx);
                _seqFrames.Insert(idx + 1, item);
                SetActiveSeqSelectedIndex(idx + 1);
            }
        }

        private void RemoveSeqSelected_Click(object sender, RoutedEventArgs e)
        {
            int idx = GetActiveSeqSelectedIndex();
            if (idx >= 0)
            {
                _seqFrames.RemoveAt(idx);
                UpdateSeqHeaderCount();
            }
        }

        private void ClearSeq_Click(object sender, RoutedEventArgs e)
        {
            StopPreviewTimers();
            _seqFrames.Clear();
            UpdateSeqHeaderCount();
        }

        private int GetActiveSeqSelectedIndex()
        {
            if (MainTabControl.SelectedIndex == 3 && SeqListBoxGif.SelectedIndex >= 0) return SeqListBoxGif.SelectedIndex;
            if (MainTabControl.SelectedIndex == 4 && SeqListBoxApng.SelectedIndex >= 0) return SeqListBoxApng.SelectedIndex;
            return SeqListBoxMp4.SelectedIndex;
        }

        private void SetActiveSeqSelectedIndex(int idx)
        {
            SeqListBoxMp4.SelectedIndex = idx;
            SeqListBoxGif.SelectedIndex = idx;
            SeqListBoxApng.SelectedIndex = idx;
        }

        private void UpdateSeqHeaderCount()
        {
            SeqCountText1.Text = string.Format("图片序列列表（共 {0} 张，全标签页自动同步）", _seqFrames.Count);
        }

        private void SeqListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SeqFrameEntry entry = SeqListBoxMp4.SelectedItem as SeqFrameEntry;
            if (entry != null && File.Exists(entry.FilePath))
            {
                SeqPreviewImageMp4.Source = LoadBitmapFrozen(entry.FilePath);
            }
        }

        private void ToggleSeqPreview_Click(object sender, RoutedEventArgs e)
        {
            if (_isPlayingSeq)
            {
                StopPreviewTimers();
                return;
            }
            if (_seqFrames.Count == 0)
            {
                MessageBox.Show(this, "请先导入 PNG 图片序列。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            double fps = ParsePositiveDouble(Mp4FpsBox.Text, 24);
            _isPlayingSeq = true;
            _isPlayingSheet = false;
            _previewIndex = 0;
            SeqPlayPreviewBtn.Content = "停止预览";
            _previewTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(15, 1000.0 / fps));
            _previewTimer.Start();
        }

        private void PreviewTimer_Tick(object sender, EventArgs e)
        {
            if (_isPlayingSeq && _seqFrames.Count > 0)
            {
                if (_previewIndex >= _seqFrames.Count) _previewIndex = 0;
                SeqFrameEntry entry = _seqFrames[_previewIndex++];
                if (File.Exists(entry.FilePath))
                {
                    SeqPreviewImageMp4.Source = LoadBitmapFrozen(entry.FilePath);
                }
            }
            else if (_isPlayingSheet && _sheetPreviewSlices.Count > 0)
            {
                if (_sheetLoopIndex >= _sheetPreviewSlices.Count) _sheetLoopIndex = 0;
                SheetLoopPreviewImage.Source = _sheetPreviewSlices[_sheetLoopIndex++];
            }
        }

        private void StopPreviewTimers()
        {
            _previewTimer.Stop();
            _isPlayingSeq = false;
            _isPlayingSheet = false;
            if (SeqPlayPreviewBtn != null) SeqPlayPreviewBtn.Content = "播放序列预览";
            if (ToggleSheetLoopBtn != null) ToggleSheetLoopBtn.Content = "循环动画预览";
        }

        public static string WriteConcatListFile(List<string> imageFiles, double fps, string listFilePath)
        {
            double dur = 1.0 / Math.Max(0.1, fps);
            string durStr = dur.ToString("0.######", CultureInfo.InvariantCulture);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < imageFiles.Count; i++)
            {
                string norm = imageFiles[i].Replace('\\', '/').Replace("'", "'\\''");
                sb.Append("file '").Append(norm).Append("'\n");
                sb.Append("duration ").Append(durStr).Append("\n");
            }
            if (imageFiles.Count > 0)
            {
                // FFmpeg concat 规范要求末尾重复一次最后一帧，避免末帧时长丢失
                string lastNorm = imageFiles[imageFiles.Count - 1].Replace('\\', '/').Replace("'", "'\\''");
                sb.Append("file '").Append(lastNorm).Append("'\n");
            }
            File.WriteAllText(listFilePath, sb.ToString(), new UTF8Encoding(false));
            return listFilePath;
        }

        private List<string> CollectSeqFiles()
        {
            List<string> list = new List<string>();
            for (int i = 0; i < _seqFrames.Count; i++)
            {
                if (File.Exists(_seqFrames[i].FilePath)) list.Add(_seqFrames[i].FilePath);
            }
            return list;
        }

        private static string BuildScaleFilterExpression(string scaleText, bool forceEvenForVideo)
        {
            string s = (scaleText ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(s) && s != "原尺寸" && (s.Contains("x") || s.Contains("X") || s.Contains(":")))
            {
                string[] parts = s.Split(new[] { 'x', 'X', ':' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2)
                {
                    string baseScale = string.Format("scale={0}:{1}:flags=lanczos", parts[0].Trim(), parts[1].Trim());
                    return forceEvenForVideo ? (baseScale + ",pad=ceil(iw/2)*2:ceil(ih/2)*2") : baseScale;
                }
            }
            return forceEvenForVideo ? "pad=ceil(iw/2)*2:ceil(ih/2)*2" : string.Empty;
        }

        private void BrowseMp4Out_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Filter = "MP4 视频 (*.mp4)|*.mp4";
            sfd.FileName = "output.mp4";
            if (sfd.ShowDialog(this) == true) Mp4OutPathBox.Text = sfd.FileName;
        }

        private void BuildMp4Btn_Click(object sender, RoutedEventArgs e)
        {
            List<string> files = CollectSeqFiles();
            if (files.Count == 0)
            {
                MessageBox.Show(this, "请先导入 PNG 图片序列。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string outMp4 = (Mp4OutPathBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(outMp4)) return;
            EnsureParentDir(outMp4);

            double fps = ParsePositiveDouble(Mp4FpsBox.Text, 24);
            string listFile = Path.Combine(Path.GetDirectoryName(outMp4), "_ff_concat_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
            WriteConcatListFile(files, fps, listFile);

            string vf = BuildScaleFilterExpression(Mp4ScaleBox.Text, true);
            string args = string.Format("-y -f concat -safe 0 -i \"{0}\" -vf \"{1}\" -fps_mode vfr -c:v libx264 -pix_fmt yuv420p -movflags +faststart \"{2}\"",
                listFile, vf, outMp4);

            RunFfmpegAsync(args, "PNG 序列帧合成 MP4", delegate(bool ok, string msg)
            {
                try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
            });
        }

        private void BrowseOutGif_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Filter = "GIF 动图 (*.gif)|*.gif";
            sfd.FileName = "output.gif";
            if (sfd.ShowDialog(this) == true) OutGifPathBox.Text = sfd.FileName;
        }

        private void BuildGifBtn_Click(object sender, RoutedEventArgs e)
        {
            List<string> files = CollectSeqFiles();
            if (files.Count == 0)
            {
                MessageBox.Show(this, "请先导入 PNG 图片序列。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string outGif = (OutGifPathBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(outGif)) return;
            EnsureParentDir(outGif);

            double fps = ParsePositiveDouble(OutGifFpsBox.Text, 12);
            int loops = ParseNonNegativeInt(OutGifLoopBox.Text, 0);
            int targetW = ParseNonNegativeInt(OutGifWidthBox.Text, 0);
            string targetHText = (OutGifHeightBox.Text ?? "-1").Trim();

            string listFile = Path.Combine(Path.GetDirectoryName(outGif), "_ff_gif_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
            WriteConcatListFile(files, fps, listFile);

            string scalePrefix = targetW > 0 ? string.Format("scale={0}:{1}:flags=lanczos,", targetW, targetHText) : string.Empty;
            bool highQuality = OutGifPaletteCheck.IsChecked == true;
            bool keepAlpha = OutGifAlphaCheck.IsChecked == true;

            string vf;
            if (highQuality)
            {
                vf = string.Format("{0}split[s0][s1];[s0]palettegen=reserve_transparent={1}:stats_mode=diff[p];[s1][p]paletteuse=dither=floyd_steinberg:alpha_threshold=128",
                    scalePrefix, keepAlpha ? 1 : 0);
            }
            else
            {
                vf = scalePrefix.TrimEnd(',');
            }

            string vfArg = string.IsNullOrWhiteSpace(vf) ? string.Empty : ("-vf \"" + vf + "\" ");
            string args = string.Format("-y -f concat -safe 0 -i \"{0}\" {1}-loop {2} \"{3}\"",
                listFile, vfArg, loops, outGif);

            RunFfmpegAsync(args, "PNG 序列帧合成高质量 GIF", delegate(bool ok, string msg)
            {
                try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
                if (ok && File.Exists(outGif))
                {
                    OutGifPreviewImage.Source = LoadBitmapFrozen(outGif);
                }
            });
        }

        private void PreviewBuiltGifBtn_Click(object sender, RoutedEventArgs e)
        {
            string outGif = (OutGifPathBox.Text ?? string.Empty).Trim();
            if (File.Exists(outGif))
            {
                OutGifPreviewImage.Source = LoadBitmapFrozen(outGif);
            }
        }

        private void BrowseApngOut_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Filter = "APNG 动画 (*.apng;*.png)|*.apng;*.png";
            sfd.FileName = "output.apng";
            if (sfd.ShowDialog(this) == true) ApngOutPathBox.Text = sfd.FileName;
        }

        private void BuildApngBtn_Click(object sender, RoutedEventArgs e)
        {
            List<string> files = CollectSeqFiles();
            if (files.Count == 0)
            {
                MessageBox.Show(this, "请先导入 PNG 图片序列。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string outApng = (ApngOutPathBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(outApng)) return;
            EnsureParentDir(outApng);

            double fps = ParsePositiveDouble(ApngFpsBox.Text, 12);
            int loops = ParseNonNegativeInt(ApngLoopsBox.Text, 0);
            string listFile = Path.Combine(Path.GetDirectoryName(outApng), "_ff_apng_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".txt");
            WriteConcatListFile(files, fps, listFile);

            string scaleExpr = BuildScaleFilterExpression(ApngScaleBox.Text, false);
            string vf = string.IsNullOrEmpty(scaleExpr) ? "format=rgba" : (scaleExpr + ",format=rgba");
            string args = string.Format("-y -f concat -safe 0 -i \"{0}\" -vf \"{1}\" -f apng -plays {2} -pix_fmt rgba \"{3}\"",
                listFile, vf, loops, outApng);

            RunFfmpegAsync(args, "PNG 序列帧合成 APNG", delegate(bool ok, string msg)
            {
                try { if (File.Exists(listFile)) File.Delete(listFile); } catch { }
            });
        }

        private void BrowseSheetOut_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Filter = "Sprite Sheet PNG (*.png)|*.png";
            sfd.FileName = "sprite_sheet.png";
            if (sfd.ShowDialog(this) == true) SheetOutPathBox.Text = sfd.FileName;
        }

        public static List<BitmapSource> ExportSpriteSheetWithJson(
            List<string> imageFiles,
            string outPngPath,
            int columns,
            int paddingPx,
            int explicitFrameW,
            int explicitFrameH,
            bool keepAlpha,
            bool exportJson,
            out string summaryText)
        {
            List<BitmapSource> slices = new List<BitmapSource>();
            summaryText = string.Empty;
            if (imageFiles == null || imageFiles.Count == 0)
            {
                throw new InvalidOperationException("图片序列为空。");
            }

            columns = Math.Max(1, columns);
            paddingPx = Math.Max(0, paddingPx);
            int count = imageFiles.Count;
            int rows = (int)Math.Ceiling((double)count / columns);

            int maxW = 0;
            int maxH = 0;
            List<Drawing.Bitmap> loaded = new List<Drawing.Bitmap>();
            try
            {
                for (int i = 0; i < count; i++)
                {
                    using (FileStream fs = new FileStream(imageFiles[i], FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (Drawing.Image img = Drawing.Image.FromStream(fs))
                    {
                        Drawing.Bitmap copy = new Drawing.Bitmap(img.Width, img.Height, DrawingImaging.PixelFormat.Format32bppArgb);
                        using (Drawing.Graphics g = Drawing.Graphics.FromImage(copy))
                        {
                            g.DrawImage(img, 0, 0, img.Width, img.Height);
                        }
                        loaded.Add(copy);
                        if (copy.Width > maxW) maxW = copy.Width;
                        if (copy.Height > maxH) maxH = copy.Height;
                    }
                }

                int cellW = explicitFrameW > 0 ? explicitFrameW : maxW;
                int cellH = explicitFrameH > 0 ? explicitFrameH : maxH;
                int sheetW = columns * cellW + Math.Max(0, columns - 1) * paddingPx;
                int sheetH = rows * cellH + Math.Max(0, rows - 1) * paddingPx;

                EnsureParentDir(outPngPath);
                List<Dictionary<string, object>> frameRects = new List<Dictionary<string, object>>();

                using (Drawing.Bitmap sheet = new Drawing.Bitmap(sheetW, sheetH, DrawingImaging.PixelFormat.Format32bppArgb))
                {
                    using (Drawing.Graphics g = Drawing.Graphics.FromImage(sheet))
                    {
                        g.CompositingMode = Drawing2D.CompositingMode.SourceCopy;
                        g.Clear(keepAlpha ? Drawing.Color.Transparent : Drawing.Color.Black);
                        g.CompositingMode = Drawing2D.CompositingMode.SourceOver;
                        g.InterpolationMode = Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = Drawing2D.PixelOffsetMode.HighQuality;

                        for (int i = 0; i < count; i++)
                        {
                            int col = i % columns;
                            int row = i / columns;
                            int x = col * (cellW + paddingPx);
                            int y = row * (cellH + paddingPx);

                            Drawing.Bitmap src = loaded[i];
                            // 按比例居中缩放适配格子，避免扭曲变形
                            double ratio = Math.Min((double)cellW / src.Width, (double)cellH / src.Height);
                            int drawW = Math.Max(1, (int)Math.Round(src.Width * ratio));
                            int drawH = Math.Max(1, (int)Math.Round(src.Height * ratio));
                            int drawX = x + (cellW - drawW) / 2;
                            int drawY = y + (cellH - drawH) / 2;

                            g.DrawImage(src, drawX, drawY, drawW, drawH);

                            frameRects.Add(new Dictionary<string, object>
                            {
                                { "index", i },
                                { "name", Path.GetFileName(imageFiles[i]) },
                                { "frame", new Dictionary<string, object> { { "x", x }, { "y", y }, { "w", cellW }, { "h", cellH } } }
                            });
                        }
                    }

                    sheet.Save(outPngPath, DrawingImaging.ImageFormat.Png);
                    BitmapSource frozenSheet = GdiBitmapToFrozenSource(sheet);
                    for (int i = 0; i < count; i++)
                    {
                        int col = i % columns;
                        int row = i / columns;
                        int x = col * (cellW + paddingPx);
                        int y = row * (cellH + paddingPx);
                        CroppedBitmap crop = new CroppedBitmap(frozenSheet, new Int32Rect(x, y, cellW, cellH));
                        crop.Freeze();
                        slices.Add(crop);
                    }
                }

                if (exportJson)
                {
                    string jsonPath = Path.ChangeExtension(outPngPath, ".json");
                    Dictionary<string, object> jsonRoot = new Dictionary<string, object>
                    {
                        {
                            "meta", new Dictionary<string, object>
                            {
                                { "app", "DesktopToolbox FFmpegStudio" },
                                { "image", Path.GetFileName(outPngPath) },
                                { "size", new Dictionary<string, object> { { "w", sheetW }, { "h", sheetH } } },
                                { "columns", columns },
                                { "rows", rows },
                                { "frameWidth", cellW },
                                { "frameHeight", cellH },
                                { "padding", paddingPx },
                                { "frameCount", count }
                            }
                        },
                        { "frames", frameRects }
                    };
                    File.WriteAllText(jsonPath, JsonHelper.Serialize(jsonRoot, true), new UTF8Encoding(false));
                    summaryText = string.Format("精灵图已生成：{0}x{1}（{2}x{3} 网格，共 {4} 帧），并导出坐标 JSON：{5}",
                        sheetW, sheetH, columns, rows, count, jsonPath);
                }
                else
                {
                    summaryText = string.Format("精灵图已生成：{0}x{1}（{2}x{3} 网格，共 {4} 帧）。",
                        sheetW, sheetH, columns, rows, count);
                }
            }
            finally
            {
                for (int i = 0; i < loaded.Count; i++) loaded[i].Dispose();
            }
            return slices;
        }

        private void BuildSheetBtn_Click(object sender, RoutedEventArgs e)
        {
            List<string> files = CollectSeqFiles();
            if (files.Count == 0)
            {
                MessageBox.Show(this, "请先导入图片序列。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string outPng = (SheetOutPathBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(outPng)) return;

            int cols = ParseNonNegativeInt(SheetColsBox.Text, 4);
            int pad = ParseNonNegativeInt(SheetPadBox.Text, 2);
            int fw = ParseNonNegativeInt(SheetFrameWBox.Text, 0);
            int fh = ParseNonNegativeInt(SheetFrameHBox.Text, 0);

            try
            {
                string summary;
                _sheetPreviewSlices = ExportSpriteSheetWithJson(
                    files, outPng, cols, pad, fw, fh,
                    SheetKeepAlphaCheck.IsChecked == true,
                    SheetJsonCheck.IsChecked == true,
                    out summary);

                SheetFullPreviewImage.Source = LoadBitmapFrozen(outPng);
                SheetSummaryText.Text = summary;
                AppendLog(summary);
                StudioStatusText.Text = "Sprite Sheet 精灵图导出成功！";

                if (_sheetPreviewSlices.Count > 0)
                {
                    _isPlayingSeq = false;
                    _isPlayingSheet = true;
                    _sheetLoopIndex = 0;
                    ToggleSheetLoopBtn.Content = "停止循环预览";
                    _previewTimer.Interval = TimeSpan.FromMilliseconds(100);
                    _previewTimer.Start();
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "生成 Sprite Sheet 失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ToggleSheetLoopBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isPlayingSheet)
            {
                StopPreviewTimers();
                return;
            }
            if (_sheetPreviewSlices.Count == 0)
            {
                MessageBox.Show(this, "请先点击「生成 Sprite Sheet + JSON」。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            _isPlayingSeq = false;
            _isPlayingSheet = true;
            _sheetLoopIndex = 0;
            ToggleSheetLoopBtn.Content = "停止循环预览";
            _previewTimer.Interval = TimeSpan.FromMilliseconds(100);
            _previewTimer.Start();
        }

        #endregion

        #region 异步 FFmpeg 执行与图像辅助方法

        private void RunFfmpegAsync(string args, string taskTitle, Action<bool, string> onDone)
        {
            if (_activeProcess != null)
            {
                MessageBox.Show(this, "已有 FFmpeg 任务正在运行，请先等待完成或点击停止。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(FfmpegExePath) || !File.Exists(FfmpegExePath))
            {
                MessageBox.Show(this, "找不到 ffmpeg.exe：" + FfmpegExePath, "文件缺失", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            string fullCmd = "\"" + FfmpegExePath + "\" " + args;
            AppendLog("[" + DateTime.Now.ToString("HH:mm:ss") + "] 开始" + taskTitle + "：" + fullCmd);
            StudioStatusText.Text = "正在执行：" + taskTitle + "...";
            StudioProgressBar.IsIndeterminate = true;
            StopTaskBtn.IsEnabled = true;

            StringBuilder stderrBuf = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = FfmpegExePath;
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

                Process p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (!string.IsNullOrEmpty(ev.Data))
                    {
                        Dispatcher.BeginInvoke(new Action(delegate { AppendLog(ev.Data); }));
                    }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (!string.IsNullOrEmpty(ev.Data))
                    {
                        if (stderrBuf.Length < 32768) stderrBuf.AppendLine(ev.Data);
                        Dispatcher.BeginInvoke(new Action(delegate { AppendLog(ev.Data); }));
                    }
                };
                p.Exited += delegate
                {
                    int code = -1;
                    try { code = p.ExitCode; } catch { }
                    sw.Stop();
                    try { p.Dispose(); } catch { }

                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        _activeProcess = null;
                        StopTaskBtn.IsEnabled = false;
                        StudioProgressBar.IsIndeterminate = false;
                        StudioProgressBar.Value = code == 0 ? 100 : 0;
                        bool ok = (code == 0);
                        string msg = ok
                            ? string.Format("{0}成功（耗时 {1:F1}s）", taskTitle, sw.Elapsed.TotalSeconds)
                            : string.Format("{0}失败（ExitCode={1}）", taskTitle, code);
                        StudioStatusText.Text = msg;
                        AppendLog("=== " + msg + " ===");

                        if (_dataStore != null)
                        {
                            _dataStore.AppendLog(new LaunchLogEntry
                            {
                                Id = Guid.NewGuid().ToString("N"),
                                TaskId = "ffmpeg_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                                ToolId = _tool.Id,
                                ToolName = _tool.Name + " (" + taskTitle + ")",
                                ToolVersion = _tool.InstalledVersion ?? string.Empty,
                                GitHubRepo = _tool.GitHubRepo ?? string.Empty,
                                ToolTypeText = "图形转换台",
                                LaunchModeSummary = taskTitle,
                                MaskedCommand = SensitiveMasker.MaskCommand(fullCmd),
                                WorkingDirectory = _tool.WorkingDirectory,
                                Status = ok ? LaunchResultStatus.ProcessStarted : LaunchResultStatus.ExitedQuicklyWithError,
                                ExitCode = code,
                                ElapsedMs = sw.ElapsedMilliseconds,
                                StandardError = ok ? string.Empty : stderrBuf.ToString(),
                                DiagnosticMessage = msg,
                                LogFileHint = _dataStore.LogsFilePath
                            });
                        }

                        if (onDone != null) onDone(ok, msg);
                    }));
                };

                _activeProcess = p;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                _activeProcess = null;
                StopTaskBtn.IsEnabled = false;
                StudioProgressBar.IsIndeterminate = false;
                StudioStatusText.Text = "启动 FFmpeg 失败：" + ex.Message;
                AppendLog("[错误] " + ex.Message);
                if (onDone != null) onDone(false, ex.Message);
            }
        }

        private void StopTaskBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_activeProcess != null)
            {
                try
                {
                    _activeProcess.Kill();
                    AppendLog("[用户停止] 已强行终止 FFmpeg 任务。");
                }
                catch
                {
                }
            }
        }

        private void AppendLog(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            StudioLogBox.AppendText(line + "\r\n");
            StudioLogBox.ScrollToEnd();
        }

        private static BitmapSource LoadBitmapFrozen(string filePath)
        {
            byte[] bytes = File.ReadAllBytes(filePath);
            using (MemoryStream ms = new MemoryStream(bytes))
            {
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }

        private static Drawing.Bitmap BitmapSourceToGdiBitmap(BitmapSource source)
        {
            PngBitmapEncoder enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(source));
            using (MemoryStream ms = new MemoryStream())
            {
                enc.Save(ms);
                ms.Position = 0;
                using (Drawing.Image img = Drawing.Image.FromStream(ms))
                {
                    return new Drawing.Bitmap(img);
                }
            }
        }

        private static BitmapSource GdiBitmapToFrozenSource(Drawing.Bitmap bmp)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                bmp.Save(ms, DrawingImaging.ImageFormat.Png);
                ms.Position = 0;
                BitmapImage bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
        }

        private static void EnsureParentDir(string filePath)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        private static double ParsePositiveDouble(string text, double fallback)
        {
            double v;
            if (double.TryParse((text ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0)
            {
                return v;
            }
            return fallback;
        }

        private static int ParseNonNegativeInt(string text, int fallback)
        {
            int v;
            if (int.TryParse((text ?? string.Empty).Trim(), out v) && v >= 0)
            {
                return v;
            }
            return fallback;
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            StopPreviewTimers();
            if (_activeProcess != null)
            {
                try { if (!_activeProcess.HasExited) _activeProcess.Kill(); } catch { }
            }
            base.OnClosing(e);
        }

        #endregion
    }
}
