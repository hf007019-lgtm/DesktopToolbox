using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;
using DesktopToolbox.Services;
using Microsoft.Win32;

namespace DesktopToolbox.Views
{
    public partial class CliToolRunnerDialog : Window
    {
        private class CliPreset
        {
            public string Name { get; set; }
            public string ArgsTemplate { get; set; }
            public override string ToString() { return Name; }
        }

        private readonly ToolItem _tool;
        private readonly DataStoreService _dataStore;
        private Process _runningProcess;
        private Stopwatch _runWatch;
        private StringBuilder _stdoutBuf = new StringBuilder();
        private StringBuilder _stderrBuf = new StringBuilder();
        private string _lastCommand = string.Empty;

        public CliToolRunnerDialog(ToolItem tool, DataStoreService dataStore, bool isDarkTheme)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);
            _tool = tool;
            _dataStore = dataStore;

            ToolNameText.Text = tool.Name;
            VersionText.Text = string.IsNullOrWhiteSpace(tool.InstalledVersion) ? "CLI 工具" : tool.InstalledVersion;
            ExePathText.Text = "程序路径：" + (tool.TargetPath ?? string.Empty);
            ExePathText.ToolTip = tool.TargetPath;
            CapSummaryText.Text = string.IsNullOrWhiteSpace(tool.CliCapabilitiesSummary)
                ? "提示：CLI 命令行程序需传入参数执行。可在下方填写输入输出路径或自定义参数。"
                : tool.CliCapabilitiesSummary;

            InitPresets();
            ArgsBox.Text = tool.Arguments ?? string.Empty;
            UpdatePreview();
        }

        private void InitPresets()
        {
            List<CliPreset> presets = new List<CliPreset>();
            string customPresetsRaw;
            if (_tool.Metadata != null && _tool.Metadata.TryGetValue("cli_presets", out customPresetsRaw) && !string.IsNullOrWhiteSpace(customPresetsRaw))
            {
                string[] entries = customPresetsRaw.Split(new string[] { ";;" }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < entries.Length; i++)
                {
                    int sep = entries[i].IndexOf('|');
                    if (sep > 0)
                    {
                        presets.Add(new CliPreset
                        {
                            Name = entries[i].Substring(0, sep).Trim(),
                            ArgsTemplate = entries[i].Substring(sep + 1).Trim()
                        });
                    }
                }
            }
            presets.Add(new CliPreset { Name = "使用工具已配置参数", ArgsTemplate = _tool.Arguments ?? string.Empty });
            presets.Add(new CliPreset { Name = "查看程序版本 (--version)", ArgsTemplate = "--version" });
            presets.Add(new CliPreset { Name = "查看帮助说明 (--help)", ArgsTemplate = "--help" });
            if (!string.IsNullOrWhiteSpace(_tool.Arguments))
            {
                presets.Add(new CliPreset { Name = "输入+输出模式 ({input} -> {output})", ArgsTemplate = "\"{input}\" -o \"{output}\"" });
            }
            PresetCombo.ItemsSource = presets;
            PresetCombo.SelectedIndex = 0;
        }

        private void PresetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            CliPreset p = PresetCombo.SelectedItem as CliPreset;
            if (p != null)
            {
                ArgsBox.Text = p.ArgsTemplate;
                UpdatePreview();
            }
        }

        private void UpdatePreview_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdatePreview();
        }

        private string BuildEffectiveArgs()
        {
            string raw = (ArgsBox.Text ?? string.Empty).Trim();
            string inp = (InputPathBox.Text ?? string.Empty).Trim();
            string outp = (OutputPathBox.Text ?? string.Empty).Trim();

            if (raw.Contains("{input}"))
            {
                raw = raw.Replace("{input}", inp);
            }
            else if (!string.IsNullOrEmpty(inp) && !raw.Contains(inp))
            {
                raw = (raw + " \"" + inp + "\"").Trim();
            }

            if (raw.Contains("{output}"))
            {
                raw = raw.Replace("{output}", outp);
            }
            else if (!string.IsNullOrEmpty(outp) && !raw.Contains(outp))
            {
                raw = (raw + " \"" + outp + "\"").Trim();
            }
            return raw;
        }

        private void UpdatePreview()
        {
            if (CommandPreviewText == null || _tool == null) return;
            string args = BuildEffectiveArgs();
            string exe = _tool.TargetPath ?? string.Empty;
            CommandPreviewText.Text = string.Format("\"{0}\" {1}", exe, args).Trim();
        }

        private void BrowseInput_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择输入文件";
            ofd.Filter = "所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) == true)
            {
                InputPathBox.Text = ofd.FileName;
                UpdatePreview();
            }
        }

        private void BrowseOutput_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Title = "指定输出文件路径";
            sfd.Filter = "所有文件 (*.*)|*.*";
            if (sfd.ShowDialog(this) == true)
            {
                OutputPathBox.Text = sfd.FileName;
                UpdatePreview();
            }
        }

        private void ProbeBtn_Click(object sender, RoutedEventArgs e)
        {
            ExecuteArgs("--version");
        }

        private void HelpBtn_Click(object sender, RoutedEventArgs e)
        {
            ExecuteArgs("--help");
        }

        private void RunBtn_Click(object sender, RoutedEventArgs e)
        {
            ExecuteArgs(BuildEffectiveArgs());
        }

        private void ExecuteArgs(string args)
        {
            if (_runningProcess != null)
            {
                MessageBox.Show(this, "当前已有命令正在运行，请先等待完成或点击停止。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (string.IsNullOrWhiteSpace(_tool.TargetPath) || !File.Exists(_tool.TargetPath))
            {
                MessageBox.Show(this, "找不到可执行文件：" + _tool.TargetPath, "文件缺失", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _stdoutBuf.Clear();
            _stderrBuf.Clear();
            ConsoleOutputBox.Clear();
            _lastCommand = string.Format("\"{0}\" {1}", _tool.TargetPath, args).Trim();
            AppendConsole("[" + DateTime.Now.ToString("HH:mm:ss") + "] 执行: " + _lastCommand);
            AppendConsole("------------------------------------------------------------");

            RunBtn.IsEnabled = false;
            StopBtn.IsEnabled = true;
            RunStatusText.Text = "正在执行中...";
            _runWatch = Stopwatch.StartNew();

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

                if (_tool.EnvironmentVariables != null)
                {
                    foreach (KeyValuePair<string, string> kv in _tool.EnvironmentVariables)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            psi.EnvironmentVariables[kv.Key.Trim()] = kv.Value ?? string.Empty;
                        }
                    }
                }

                Process p = new Process();
                p.StartInfo = psi;
                p.EnableRaisingEvents = true;
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        if (_stdoutBuf.Length < 65536) _stdoutBuf.AppendLine(ev.Data);
                        Dispatcher.BeginInvoke(new Action(delegate { AppendConsole(ev.Data); }));
                    }
                };
                p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs ev)
                {
                    if (ev.Data != null)
                    {
                        if (_stderrBuf.Length < 65536) _stderrBuf.AppendLine(ev.Data);
                        Dispatcher.BeginInvoke(new Action(delegate { AppendConsole("[ERR] " + ev.Data); }));
                    }
                };
                p.Exited += delegate
                {
                    Dispatcher.BeginInvoke(new Action(delegate
                    {
                        OnProcessExited(p);
                    }));
                };

                _runningProcess = p;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                _runningProcess = null;
                RunBtn.IsEnabled = true;
                StopBtn.IsEnabled = false;
                RunStatusText.Text = "启动失败：" + ex.Message;
                AppendConsole("[启动异常] " + ex.Message);
            }
        }

        private void OnProcessExited(Process p)
        {
            int code = -1;
            try { code = p.ExitCode; } catch { }
            if (_runWatch != null) _runWatch.Stop();
            long elapsed = _runWatch != null ? _runWatch.ElapsedMilliseconds : 0;

            try { p.Dispose(); } catch { }
            _runningProcess = null;
            RunBtn.IsEnabled = true;
            StopBtn.IsEnabled = false;

            AppendConsole("------------------------------------------------------------");
            AppendConsole(string.Format("[结束] 退出码 = {0} | 耗时 {1} 毫秒", code, elapsed));
            RunStatusText.Text = string.Format("执行结束：退出码 {0}（耗时 {1} 毫秒）", code, elapsed);

            if (_dataStore != null)
            {
                LaunchLogEntry entry = new LaunchLogEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    TaskId = "cli_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    ToolId = _tool.Id,
                    ToolName = _tool.Name,
                    ToolVersion = _tool.InstalledVersion ?? string.Empty,
                    GitHubRepo = _tool.GitHubRepo ?? string.Empty,
                    ToolTypeText = _tool.BehaviorBadgeText,
                    LaunchModeSummary = "CLI 交互控制台执行",
                    MaskedCommand = SensitiveMasker.MaskCommand(_lastCommand),
                    WorkingDirectory = _tool.WorkingDirectory,
                    Status = code == 0 ? LaunchResultStatus.ProcessStarted : LaunchResultStatus.ExitedQuicklyWithError,
                    ExitCode = code,
                    ElapsedMs = elapsed,
                    StandardOutput = _stdoutBuf.ToString(),
                    StandardError = _stderrBuf.ToString(),
                    DiagnosticMessage = code == 0 ? "CLI 任务执行完成。" : ("CLI 命令返回非零退出码 ExitCode=" + code),
                    LogFileHint = _dataStore.LogsFilePath
                };
                _dataStore.AppendLog(entry);
            }
        }

        private void AppendConsole(string text)
        {
            ConsoleOutputBox.AppendText(text + "\r\n");
            ConsoleOutputBox.ScrollToEnd();
        }

        private void StopBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_runningProcess != null)
            {
                try
                {
                    _runningProcess.Kill();
                    AppendConsole("[用户操作] 已强制终止运行中的命令进程。");
                }
                catch (Exception ex)
                {
                    AppendConsole("[停止失败] " + ex.Message);
                }
            }
        }

        private void CopyOutBtn_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(ConsoleOutputBox.Text ?? string.Empty);
                RunStatusText.Text = "已复制控制台输出到剪贴板。";
            }
            catch
            {
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_runningProcess != null)
            {
                try
                {
                    if (!_runningProcess.HasExited) _runningProcess.Kill();
                }
                catch { }
            }
            base.OnClosing(e);
        }
    }
}
