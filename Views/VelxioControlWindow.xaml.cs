using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DesktopToolbox.Models;
using DesktopToolbox.Services;
using Microsoft.Win32;

namespace DesktopToolbox.Views
{
    /// <summary>
    /// Velxio 电路仿真器全生命周期控制与开源扩展设置窗口
    /// </summary>
    public partial class VelxioControlWindow : Window
    {
        private readonly ToolItem _tool;
        private readonly DataStoreService _dataStore;
        private readonly AppSettings _settings;
        private readonly VelxioManagerService _manager;
        private VelxioEnvStatus _lastStatus;

        public bool ToolWasUninstalled { get; private set; }
        public ToolItem UpdatedTool { get; private set; }

        public VelxioControlWindow(ToolItem tool, DataStoreService dataStore, AppSettings settings, bool isDarkTheme)
        {
            InitializeComponent();
            _tool = tool;
            _dataStore = dataStore;
            _settings = settings ?? new AppSettings();

            string installDir = VelxioManagerService.ResolveInstallDirectory(tool, _settings);
            _manager = new VelxioManagerService(installDir);

            LoadSavedConfigToUi();
            RefreshAllState();
        }

        private void LoadSavedConfigToUi()
        {
            VelxioLocalConfig cfg = _manager.LoadConfig();
            PortBox.Text = cfg.Port.ToString();
            AutoOpenBrowserCheck.IsChecked = cfg.AutoOpenBrowser;
            LlmBaseUrlBox.Text = cfg.LlmBaseUrl ?? string.Empty;
            LlmModelBox.Text = string.IsNullOrWhiteSpace(cfg.LlmModel) ? "gpt-4o-mini" : cfg.LlmModel;
            LlmApiKeyBox.Password = cfg.LlmApiKey ?? string.Empty;

            for (int i = 0; i < PreferredModeCombo.Items.Count; i++)
            {
                ComboBoxItem item = PreferredModeCombo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(Convert.ToString(item.Tag), cfg.PreferredMode, StringComparison.OrdinalIgnoreCase))
                {
                    PreferredModeCombo.SelectedIndex = i;
                    break;
                }
            }
            if (PreferredModeCombo.SelectedIndex < 0) PreferredModeCombo.SelectedIndex = 0;
        }

        private VelxioLocalConfig CollectConfigFromUi()
        {
            VelxioLocalConfig cfg = _manager.LoadConfig();
            int port;
            if (int.TryParse((PortBox.Text ?? string.Empty).Trim(), out port) && port > 0 && port <= 65535)
            {
                cfg.Port = port;
            }
            else
            {
                cfg.Port = 3080;
                PortBox.Text = "3080";
            }

            ComboBoxItem sel = PreferredModeCombo.SelectedItem as ComboBoxItem;
            cfg.PreferredMode = sel != null ? Convert.ToString(sel.Tag) : "Auto";
            cfg.AutoOpenBrowser = AutoOpenBrowserCheck.IsChecked == true;
            cfg.LlmBaseUrl = (LlmBaseUrlBox.Text ?? string.Empty).Trim();
            cfg.LlmModel = string.IsNullOrWhiteSpace(LlmModelBox.Text) ? "gpt-4o-mini" : LlmModelBox.Text.Trim();
            cfg.LlmApiKey = LlmApiKeyBox.Password ?? string.Empty;
            return cfg;
        }

        private void RefreshAllState()
        {
            VelxioEnvStatus status = _manager.ProbeEnvironment(_settings);
            _lastStatus = status;

            InstallDirText.Text = "E 盘部署目录：" + status.InstallDir + "    |    本地访问地址：" + status.WebUrl;
            ProjectsDirText.Text = "存储路径：" + _manager.ProjectsDirectory;

            if (status.IsRunning)
            {
                StatusBadgeText.Text = string.Format("运行中 ({0} · 端口 {1})", status.RuntimeMode ?? "Active", status.Port);
                StatusBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                StatusBadgeText.Foreground = Brushes.White;
            }
            else
            {
                StatusBadgeText.Text = "未启动（已准备：" + (status.FrontendDistExists && status.BackendVenvExists ? "E 盘原生运行时" : (status.SourceExists ? "源码已就绪" : "待部署")) + "）";
                StatusBadgeBorder.Background = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                StatusBadgeText.Foreground = Brushes.White;
            }

            StartBtn.IsEnabled = !status.IsRunning;
            StopBtn.IsEnabled = status.IsRunning;
            OpenWebBtn.IsEnabled = status.IsRunning;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Docker Desktop: " + (status.DockerInstalled ? (status.DockerDaemonReady ? "已就绪 (" + status.DockerVersion + ")" : "已安装但 Daemon 未启动") : "未安装（自动使用 E 盘原生模式）"));
            sb.AppendLine("Git:            " + (!string.IsNullOrEmpty(status.GitExePath) ? status.GitExePath : "未检测到"));
            sb.AppendLine("Node.js:        " + (!string.IsNullOrEmpty(status.NodeExePath) ? status.NodeExePath : "未检测到"));
            sb.AppendLine("npm:            " + (!string.IsNullOrEmpty(status.NpmCmdPath) ? status.NpmCmdPath : "未检测到"));
            sb.AppendLine("Python:         " + (!string.IsNullOrEmpty(status.PythonExePath) ? status.PythonExePath : "未检测到"));
            sb.AppendLine("源码与后端.venv: " + (status.SourceExists ? "已拉取" : "缺失") + " / " + (status.BackendVenvExists ? "已创建" : "未创建"));
            sb.AppendLine("前端生产构建:    " + (status.FrontendDistExists ? "frontend\\dist 已构建" : "尚未构建"));
            sb.AppendLine("Docker Compose: " + (status.DockerComposeExists ? "已生成 (E 盘数据卷)" : "未生成"));
            sb.AppendLine("arduino-cli:    " + (!string.IsNullOrEmpty(status.ArduinoCliPath) ? status.ArduinoCliPath : "未安装（AVR/RP2040/SPICE 等浏览器前端仿真仍可用）"));
            sb.AppendLine("QEMU ARM (STM32):" + (!string.IsNullOrEmpty(status.QemuArmPath) ? status.QemuArmPath : "未检测到（需开源 qemu-system-arm）"));
            sb.AppendLine("QEMU AArch64(Pi):" + (!string.IsNullOrEmpty(status.QemuAarch64Path) ? status.QemuAarch64Path : "未检测到（需开源 qemu-system-aarch64）"));
            sb.AppendLine("Renode:         " + (!string.IsNullOrEmpty(status.RenodePath) ? status.RenodePath : "未检测到"));
            sb.AppendLine("RPi Linux 镜像:  " + (status.HasBootImages ? "boot-images 目录下已找到镜像" : "未检测到 *.img/*.ext4 启动镜像"));
            sb.AppendLine("端口状态:        " + (string.IsNullOrEmpty(status.PortOccupantSummary) ? ("端口 " + status.Port + " 空闲可用") : status.PortOccupantSummary));
            EnvDetailBox.Text = sb.ToString();

            StringBuilder guide = new StringBuilder();
            guide.AppendLine("1. 本地直接可用功能（无需 velxio.dev 账号）：");
            guide.AppendLine("   - AVR / RP2040 / SPICE 浏览器端电路仿真、波形与常用电子元件交互。");
            guide.AppendLine("   - ESP32-C6 DevKitM-1 开发板通过开源扩展注册表 (proBoardRegistry) 已开放添加与接线。");
            guide.AppendLine("   - 本地 .vlx 项目库持久化保存/读取/导入/导出，全部写入 " + _manager.ProjectsDirectory + "。");
            guide.AppendLine("   - 自定义 OpenAI 兼容大模型 API 网关（/api/local-ext/ai/chat）与网页右下角悬浮中文 AI 助手。");
            guide.AppendLine();
            guide.AppendLine("2. STM32 与 Raspberry Pi Linux 开源替代仿真说明（诚实状态探测）：");
            guide.AppendLine("   - STM32：后端 oss_sim_bridge 已接入开源 WebSocket 协议桥接。若本机未安装 qemu-system-arm / renode，将明确提示缺失工具路径而不会伪造运行成功；把开源 QEMU Windows 版放入 " + Path.Combine(status.InstallDir, "tools", "qemu") + " 后即可自动识别启用。");
            guide.AppendLine("   - Raspberry Pi Linux：后端已支持通过 qemu-system-aarch64 / qemu-system-arm 挂载内核与 rootfs 启动串口控制台；请将开源镜像放入 " + Path.Combine(status.InstallDir, "boot-images") + "。");
            OssCapabilityGuideText.Text = guide.ToString();

            ServerLogBox.Text = _manager.ReadServerLogsTail(150);
            RefreshProjectsList();
        }

        private void RefreshProjectsList()
        {
            List<VelxioProjectItem> list = _manager.ListLocalProjects();
            ProjectsGrid.ItemsSource = list;
        }

        private void RefreshStatusBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshAllState();
            OperationFeedbackText.Text = "已刷新本机环境与服务运行状态。";
        }

        private void CheckPortBtn_Click(object sender, RoutedEventArgs e)
        {
            VelxioLocalConfig cfg = CollectConfigFromUi();
            _manager.SaveConfig(cfg);
            string occ;
            if (VelxioManagerService.CheckPortConflict(cfg.Port, out occ))
            {
                OperationFeedbackText.Text = "端口检测提示：" + occ;
            }
            else
            {
                OperationFeedbackText.Text = string.Format("端口 {0} 当前空闲，可以正常使用。", cfg.Port);
            }
        }

        private void StartBtn_Click(object sender, RoutedEventArgs e)
        {
            VelxioLocalConfig cfg = CollectConfigFromUi();
            _manager.SaveConfig(cfg);
            OperationFeedbackText.Text = "正在启动 Velxio 服务并等待健康检查就绪，请稍候...";
            SetButtonsBusy(true);

            ThreadPool.QueueUserWorkItem(delegate
            {
                string url;
                string msg;
                bool ok = _manager.StartService(cfg.Port, _settings, cfg.AutoOpenBrowser, out url, out msg);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    SetButtonsBusy(false);
                    OperationFeedbackText.Text = msg;
                    if (_tool != null)
                    {
                        _tool.PostLaunchUrl = url;
                        UpdatedTool = _tool;
                    }
                    RefreshAllState();
                    if (!ok)
                    {
                        MessageBox.Show(this, msg, "启动失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }));
            });
        }

        private void StopBtn_Click(object sender, RoutedEventArgs e)
        {
            SetButtonsBusy(true);
            OperationFeedbackText.Text = "正在停止 Velxio 服务...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg;
                _manager.StopService(_settings, out msg);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    SetButtonsBusy(false);
                    OperationFeedbackText.Text = msg;
                    RefreshAllState();
                }));
            });
        }

        private void RestartBtn_Click(object sender, RoutedEventArgs e)
        {
            VelxioLocalConfig cfg = CollectConfigFromUi();
            _manager.SaveConfig(cfg);
            SetButtonsBusy(true);
            OperationFeedbackText.Text = "正在重启 Velxio 服务...";
            ThreadPool.QueueUserWorkItem(delegate
            {
                string stopMsg;
                _manager.StopService(_settings, out stopMsg);
                Thread.Sleep(400);
                string url;
                string startMsg;
                bool ok = _manager.StartService(cfg.Port, _settings, cfg.AutoOpenBrowser, out url, out startMsg);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    SetButtonsBusy(false);
                    OperationFeedbackText.Text = startMsg;
                    if (_tool != null)
                    {
                        _tool.PostLaunchUrl = url;
                        UpdatedTool = _tool;
                    }
                    RefreshAllState();
                    if (!ok)
                    {
                        MessageBox.Show(this, startMsg, "重启失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }));
            });
        }

        private void UpdateBtn_Click(object sender, RoutedEventArgs e)
        {
            VelxioLocalConfig cfg = CollectConfigFromUi();
            _manager.SaveConfig(cfg);
            SetButtonsBusy(true);
            OperationFeedbackText.Text = "正在停止服务并重新注入扩展/构建 Velxio...";

            ThreadPool.QueueUserWorkItem(delegate
            {
                string stopMsg;
                _manager.StopService(_settings, out stopMsg);
                ProjectAnalysisResult fakeAnalysis = new ProjectAnalysisResult();
                fakeAnalysis.RepoInfo = new GitHubRepoInfo { Owner = "davidmonterocrespo24", Repo = "velxio", FullName = "davidmonterocrespo24/velxio", Name = "velxio" };
                fakeAnalysis.TargetVersion = _tool != null ? _tool.InstalledVersion : "master";
                DeploymentResult res = _manager.DeployOrRepair(
                    fakeAnalysis,
                    "cat_embedded",
                    "嵌入式与电路仿真",
                    _settings,
                    CancellationToken.None,
                    delegate(DeployProgressInfo p)
                    {
                        Dispatcher.BeginInvoke(new Action(delegate
                        {
                            OperationFeedbackText.Text = string.Format("[{0}/{1}] {2} {3}", p.StepIndex, p.TotalSteps, p.StepTitle, p.DetailText);
                        }));
                    });

                Dispatcher.BeginInvoke(new Action(delegate
                {
                    SetButtonsBusy(false);
                    if (res.IsSuccess && res.Tool != null)
                    {
                        if (_tool != null)
                        {
                            _tool.TargetPath = res.Tool.TargetPath;
                            _tool.DeploymentSummary = res.Tool.DeploymentSummary;
                            _tool.PostLaunchUrl = res.Tool.PostLaunchUrl;
                            _tool.Metadata["LastUpdatedAt"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                            UpdatedTool = _tool;
                        }
                        OperationFeedbackText.Text = "更新与重建完成：" + res.Tool.DeploymentSummary;
                    }
                    else
                    {
                        OperationFeedbackText.Text = "更新失败：" + res.ErrorMessage;
                        MessageBox.Show(this, res.ErrorMessage + "\n\n" + res.Suggestion, "更新失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    RefreshAllState();
                }));
            });
        }

        private void UninstallBtn_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult confirm = MessageBox.Show(
                this,
                "确定完整卸载 Velxio 吗？\n这将停止服务、清理 E 盘安装目录并从工具箱移除该工具卡片：\n" + _manager.RootDirectory,
                "确认卸载 Velxio",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            string msg;
            if (_manager.UninstallAll(_settings, out msg))
            {
                ToolWasUninstalled = true;
                MessageBox.Show(this, msg, "卸载完成", MessageBoxButton.OK, MessageBoxImage.Information);
                Close();
            }
            else
            {
                MessageBox.Show(this, msg, "卸载失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenWebBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_lastStatus != null && !string.IsNullOrWhiteSpace(_lastStatus.WebUrl))
            {
                try { Process.Start(_lastStatus.WebUrl); } catch { }
            }
        }

        private void SaveAiConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            VelxioLocalConfig cfg = CollectConfigFromUi();
            _manager.SaveConfig(cfg);
            AiConfigSavedText.Text = "已加密保存（" + DateTime.Now.ToString("HH:mm:ss") + "），重启 Velxio 服务即可生效。";
        }

        private void ImportVlxBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog();
            dlg.Filter = "Velxio 工程文件 (*.vlx)|*.vlx|所有文件 (*.*)|*.*";
            dlg.Title = "选择要导入本地项目库的 .vlx 文件";
            if (dlg.ShowDialog(this) == true)
            {
                try
                {
                    string saved = _manager.ImportVlxFile(dlg.FileName);
                    RefreshProjectsList();
                    MessageBox.Show(this, "已导入至本地项目库：\n" + saved + "\n\n可在 Velxio 页面右下角「本地 .vlx 项目」中一键打开。", "导入成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "导入失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void OpenProjectsDirBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderSafe(_manager.ProjectsDirectory);
        }

        private void RefreshProjectsBtn_Click(object sender, RoutedEventArgs e)
        {
            RefreshProjectsList();
        }

        private void OpenLogsDirBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderSafe(Path.Combine(_manager.RootDirectory, "logs"));
        }

        private void RefreshLogsBtn_Click(object sender, RoutedEventArgs e)
        {
            ServerLogBox.Text = _manager.ReadServerLogsTail(200);
        }

        private void OpenToolsDirBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderSafe(Path.Combine(_manager.RootDirectory, "tools"));
        }

        private void OpenBootImagesDirBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderSafe(Path.Combine(_manager.RootDirectory, "boot-images"));
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void SetButtonsBusy(bool busy)
        {
            StartBtn.IsEnabled = !busy && (_lastStatus == null || !_lastStatus.IsRunning);
            StopBtn.IsEnabled = !busy && (_lastStatus != null && _lastStatus.IsRunning);
            RestartBtn.IsEnabled = !busy;
            UpdateBtn.IsEnabled = !busy;
            UninstallBtn.IsEnabled = !busy;
        }

        private static void OpenFolderSafe(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", dir);
            }
            catch { }
        }
    }
}
