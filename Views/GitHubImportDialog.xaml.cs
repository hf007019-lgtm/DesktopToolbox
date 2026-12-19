using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;
using DesktopToolbox.Services;

namespace DesktopToolbox.Views
{
    public partial class GitHubImportDialog : Window
    {
        private readonly AppSettings _settings;
        private readonly List<CategoryItem> _categories;
        private readonly List<ToolItem> _existingTools;
        private readonly GitHubApiService _api = new GitHubApiService();
        private readonly ToolItem _updateOrRepairTarget;

        private CancellationTokenSource _cts;
        private ManualResetEventSlim _authWaitEvent;
        private bool _authGranted;
        private bool _isRunning;
        private ProjectAnalysisResult _currentAnalysis;

        public ToolItem DeployedTool { get; private set; }
        public bool LaunchRequestedAfterClose { get; private set; }

        public GitHubImportDialog(
            AppSettings settings,
            List<CategoryItem> categories,
            List<ToolItem> existingTools,
            bool isDarkTheme,
            ToolItem updateOrRepairTarget)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);

            _settings = settings ?? new AppSettings();
            _categories = categories ?? new List<CategoryItem>();
            _existingTools = existingTools ?? new List<ToolItem>();
            _updateOrRepairTarget = updateOrRepairTarget;

            CategoryCombo.ItemsSource = _categories;
            if (_categories.Count > 0)
            {
                CategoryCombo.SelectedIndex = _categories.Count - 1;
            }

            if (_updateOrRepairTarget != null)
            {
                HeaderTitleText.Text = "更新 / 修复 GitHub 工具：" + _updateOrRepairTarget.Name;
                Title = "更新与修复 - " + _updateOrRepairTarget.Name;
                string repoUrl = !string.IsNullOrWhiteSpace(_updateOrRepairTarget.SourceUrl)
                    ? _updateOrRepairTarget.SourceUrl
                    : ("https://github.com/" + _updateOrRepairTarget.GitHubRepo);
                UrlBox.Text = repoUrl;
                UrlBox.IsReadOnly = true;
                Loaded += delegate { BeginPipeline(); };
            }
            else
            {
                // 如果剪贴板恰好是 GitHub 链接，自动预填方便一键部署
                try
                {
                    if (Clipboard.ContainsText())
                    {
                        string clip = Clipboard.GetText().Trim();
                        string o, r;
                        if (clip.IndexOf("github.com", StringComparison.OrdinalIgnoreCase) >= 0 &&
                            GitHubApiService.TryParseRepoUrl(clip, out o, out r))
                        {
                            UrlBox.Text = clip;
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UrlPlaceholder.Visibility = string.IsNullOrEmpty(UrlBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UrlBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && !_isRunning)
            {
                StartBtn_Click(sender, e);
            }
        }

        private void StartBtn_Click(object sender, RoutedEventArgs e)
        {
            BeginPipeline();
        }

        private void RetryBtn_Click(object sender, RoutedEventArgs e)
        {
            BeginPipeline();
        }

        private void BeginPipeline()
        {
            if (_isRunning) return;

            string input = (UrlBox.Text ?? string.Empty).Trim();
            string owner, repo;
            if (!GitHubApiService.TryParseRepoUrl(input, out owner, out repo))
            {
                MessageBox.Show(this,
                    "请输入有效的 GitHub 项目链接，例如：\nhttps://github.com/jely2002/youtube-dl-gui",
                    "链接格式无效",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                UrlBox.Focus();
                return;
            }

            // 重复导入检测（第七节：同一个 GitHub 项目再次导入时先检测是否已安装）
            if (_updateOrRepairTarget == null)
            {
                string slug = owner + "/" + repo;
                ToolItem duplicate = FindExistingByRepo(slug);
                if (duplicate != null)
                {
                    MessageBoxResult dupChoice = MessageBox.Show(
                        this,
                        string.Format("工具箱中已安装「{0}」（版本：{1}，目录：{2}）。\n\n是否要重新部署/更新此工具并覆盖旧目录？选“否”将取消避免重复添加。",
                            duplicate.Name,
                            string.IsNullOrEmpty(duplicate.InstalledVersion) ? "未知" : duplicate.InstalledVersion,
                            duplicate.InstallDirectory),
                        "检测到重复项目",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (dupChoice != MessageBoxResult.Yes)
                    {
                        return;
                    }
                }
            }

            // 校验统一管理目录可写性
            string rootDir = string.IsNullOrWhiteSpace(_settings.ManagedToolsRootDirectory)
                ? @"E:\APP\DesktopToolboxTools"
                : _settings.ManagedToolsRootDirectory;
            if (!EnsureRootWritable(rootDir))
            {
                MessageBox.Show(this,
                    "统一工具管理目录不可写或无法创建：\n" + rootDir + "\n\n请在「设置与数据管理」中更换为可写目录（如 E 盘路径）。",
                    "目录不可写",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            _isRunning = true;
            DeployedTool = null;
            _currentAnalysis = null;
            _cts = new CancellationTokenSource();
            _authWaitEvent = new ManualResetEventSlim(false);
            _authGranted = false;

            LogTextBox.Clear();
            AnalysisCard.Visibility = Visibility.Collapsed;
            AuthPanel.Visibility = Visibility.Collapsed;
            BlockerPanel.Visibility = Visibility.Collapsed;
            OpenInstallDirBtn.Visibility = Visibility.Collapsed;
            RetryBtn.Visibility = Visibility.Collapsed;
            LaunchNowBtn.Visibility = Visibility.Collapsed;
            CancelDeployBtn.Visibility = Visibility.Visible;
            StartBtn.IsEnabled = false;
            UrlBox.IsEnabled = false;

            AppendLog("开始处理 GitHub 仓库：" + owner + "/" + repo);

            ThreadPool.QueueUserWorkItem(delegate
            {
                ExecutePipelineWorker(owner, repo, _cts.Token);
            });
        }

        private void ExecutePipelineWorker(string owner, string repo, CancellationToken ct)
        {
            try
            {
                if (_updateOrRepairTarget != null)
                {
                    // 更新或修复模式（支持自动回滚）
                    UpdateAndRepairService svc = new UpdateAndRepairService();
                    DeploymentResult updRes = svc.UpdateOrRepair(
                        _updateOrRepairTarget, _categories, _settings, ct,
                        delegate(DeployProgressInfo info) { UpdateProgressUi(info); });

                    HandleDeploymentResult(updRes, null);
                    return;
                }

                // Step 1: 获取仓库信息
                UpdateProgressUi(new DeployProgressInfo
                {
                    StepIndex = 1,
                    TotalSteps = 8,
                    StepTitle = "正在识别 GitHub 项目...",
                    DetailText = "连接 GitHub API 获取项目元数据与 Releases",
                    ProgressPercent = 8,
                    IsIndeterminate = true,
                    LogLine = "请求 GitHub API: repos/" + owner + "/" + repo
                });

                string token = _settings != null ? _settings.GitHubToken : string.Empty;
                GitHubRepoInfo repoInfo = _api.FetchRepoMetadata(owner, repo, token, ct);
                ct.ThrowIfCancellationRequested();

                // Step 2 & 3: 读取说明与智能分析
                UpdateProgressUi(new DeployProgressInfo
                {
                    StepIndex = 2,
                    TotalSteps = 8,
                    StepTitle = "正在读取项目安装说明与文件结构...",
                    DetailText = string.Format("仓库：{0} | 语言：{1} | Releases：{2} 个",
                        repoInfo.FullName,
                        string.IsNullOrEmpty(repoInfo.Language) ? "未知" : repoInfo.Language,
                        repoInfo.Releases.Count),
                    ProgressPercent = 18,
                    IsIndeterminate = true,
                    LogLine = "已完成仓库结构与 README 读取，开始智能分析安装方式与用途分类..."
                });

                ProjectAnalyzerService analyzer = new ProjectAnalyzerService(_api);
                ProjectAnalysisResult analysis = analyzer.Analyze(repoInfo, _categories, _settings);
                _currentAnalysis = analysis;

                Dispatcher.Invoke(new Action(delegate
                {
                    ShowAnalysisCard(analysis);
                }));

                if (!analysis.CanAutoDeploy)
                {
                    UpdateProgressUi(new DeployProgressInfo
                    {
                        StepIndex = 3,
                        TotalSteps = 8,
                        StepTitle = "需要额外配置或暂不支持全自动部署",
                        DetailText = analysis.BlockerReason,
                        ProgressPercent = 30,
                        IsIndeterminate = false,
                        LogLine = "[阻断] " + analysis.BlockerReason + "\n[建议] " + analysis.ManualStepsHint
                    });

                    Dispatcher.Invoke(new Action(delegate
                    {
                        BlockerPanel.Visibility = Visibility.Visible;
                        BlockerTitleText.Text = "无法全自动部署（已定位具体原因）";
                        BlockerDetailText.Text = analysis.BlockerReason + "\n建议：" + analysis.ManualStepsHint;
                        FinishRunState(false);
                    }));
                    return;
                }

                // 安全授权检查（若安装包/源码/第三方构建推荐需要确认，在单窗口内请用户授权）
                if (analysis.RequiresUserAuthorization)
                {
                    UpdateProgressUi(new DeployProgressInfo
                    {
                        StepIndex = 3,
                        TotalSteps = 8,
                        StepTitle = "等待用户授权确认...",
                        DetailText = analysis.InstallStrategySummary,
                        ProgressPercent = 22,
                        IsIndeterminate = false,
                        LogLine = "[授权确认] " + analysis.AuthorizationReason
                    });

                    Dispatcher.Invoke(new Action(delegate
                    {
                        AuthReasonText.Text = analysis.AuthorizationReason;
                        AuthPanel.Visibility = Visibility.Visible;
                    }));

                    while (!_authWaitEvent.Wait(200))
                    {
                        if (ct.IsCancellationRequested)
                        {
                            ct.ThrowIfCancellationRequested();
                        }
                    }

                    if (!_authGranted)
                    {
                        ct.ThrowIfCancellationRequested();
                    }

                    Dispatcher.Invoke(new Action(delegate
                    {
                        AuthPanel.Visibility = Visibility.Collapsed;
                    }));

                    // 若当前是源码仓库推荐切换至可信第三方 Windows 构建源（如 FFmpeg/FFmpeg -> BtbN/FFmpeg-Builds）
                    if (analysis.IsRecommendedThirdPartyBuild && !string.IsNullOrWhiteSpace(analysis.RecommendedBuildSlug))
                    {
                        string tOwner, tRepo;
                        if (GitHubApiService.TryParseRepoUrl(analysis.RecommendedBuildSlug, out tOwner, out tRepo))
                        {
                            string disclosure = analysis.SourceTrustDisclosure;
                            string originSlug = repoInfo.FullName;

                            UpdateProgressUi(new DeployProgressInfo
                            {
                                StepIndex = 3,
                                TotalSteps = 8,
                                StepTitle = "正在拉取可信 Windows 编译发行信息...",
                                DetailText = analysis.RecommendedBuildSlug,
                                ProgressPercent = 24,
                                IsIndeterminate = true,
                                LogLine = string.Format("已授权切换可信构建源：{0} -> {1}", originSlug, analysis.RecommendedBuildSlug)
                            });

                            GitHubRepoInfo buildRepo = _api.FetchRepoMetadata(tOwner, tRepo, token, ct);
                            ct.ThrowIfCancellationRequested();
                            analysis = analyzer.Analyze(buildRepo, _categories, _settings);
                            analysis.SourceTrustDisclosure = disclosure;
                            if (!string.IsNullOrEmpty(disclosure))
                            {
                                analysis.PlannedActionsSummary = "[构建来源说明] " + disclosure + "\n\n" + (analysis.PlannedActionsSummary ?? string.Empty);
                            }
                            _currentAnalysis = analysis;

                            Dispatcher.Invoke(new Action(delegate
                            {
                                UrlBox.Text = analysis.RecommendedBuildRepoUrl ?? buildRepo.HtmlUrl;
                                ShowAnalysisCard(analysis);
                            }));

                            if (!analysis.CanAutoDeploy)
                            {
                                Dispatcher.Invoke(new Action(delegate
                                {
                                    BlockerPanel.Visibility = Visibility.Visible;
                                    BlockerTitleText.Text = "推荐构建源暂不可自动部署";
                                    BlockerDetailText.Text = analysis.BlockerReason + "\n建议：" + analysis.ManualStepsHint;
                                    FinishRunState(false);
                                }));
                                return;
                            }

                            // 若目标仓库是个需要向导确认的 EXE/MSI 安装器，再次请用户确认
                            if (analysis.InstallMethod == InstallMethod.WindowsInstallerExeOrMsi)
                            {
                                _authGranted = false;
                                _authWaitEvent.Reset();
                                Dispatcher.Invoke(new Action(delegate
                                {
                                    AuthReasonText.Text = analysis.AuthorizationReason;
                                    AuthPanel.Visibility = Visibility.Visible;
                                }));
                                while (!_authWaitEvent.Wait(200))
                                {
                                    if (ct.IsCancellationRequested) ct.ThrowIfCancellationRequested();
                                }
                                Dispatcher.Invoke(new Action(delegate { AuthPanel.Visibility = Visibility.Collapsed; }));
                            }
                        }
                    }
                }

                // 读取用户可能微调后的分类
                string chosenCatId = analysis.SuggestedCategoryId;
                string chosenCatName = analysis.SuggestedCategoryName;
                Dispatcher.Invoke(new Action(delegate
                {
                    CategoryItem sel = CategoryCombo.SelectedItem as CategoryItem;
                    if (sel != null)
                    {
                        chosenCatId = sel.Id;
                        chosenCatName = sel.Name;
                    }
                }));

                // Step 4~8: 执行下载、隔离部署、入口生成、验证
                DeploymentEngine engine = new DeploymentEngine();
                DeploymentResult deployRes = engine.Deploy(
                    analysis, chosenCatId, chosenCatName, _settings, ct,
                    delegate(DeployProgressInfo info) { UpdateProgressUi(info); });

                HandleDeploymentResult(deployRes, analysis);
            }
            catch (OperationCanceledException)
            {
                UpdateProgressUi(new DeployProgressInfo
                {
                    StepTitle = "部署任务已取消",
                    DetailText = "已保留部分下载缓存，下次可断点续传。",
                    ProgressPercent = 0,
                    IsIndeterminate = false,
                    LogLine = "任务已被用户取消。"
                });
                Dispatcher.Invoke(new Action(delegate { FinishRunState(false); }));
            }
            catch (Exception ex)
            {
                UpdateProgressUi(new DeployProgressInfo
                {
                    StepTitle = "处理过程发生错误",
                    DetailText = ex.Message,
                    ProgressPercent = 0,
                    IsIndeterminate = false,
                    LogLine = "[错误] " + ex.Message
                });
                Dispatcher.Invoke(new Action(delegate
                {
                    BlockerPanel.Visibility = Visibility.Visible;
                    BlockerTitleText.Text = "部署失败";
                    BlockerDetailText.Text = ex.Message;
                    FinishRunState(false);
                }));
            }
        }

        private void HandleDeploymentResult(DeploymentResult deployRes, ProjectAnalysisResult analysis)
        {
            Dispatcher.Invoke(new Action(delegate
            {
                if (deployRes != null && deployRes.IsSuccess && deployRes.Tool != null)
                {
                    DeployedTool = deployRes.Tool;
                    DeployProgressBar.IsIndeterminate = false;
                    DeployProgressBar.Value = 100;
                    ProgressPercentText.Text = "100%";

                    if (!string.IsNullOrWhiteSpace(DeployedTool.InstallDirectory) && Directory.Exists(DeployedTool.InstallDirectory))
                    {
                        OpenInstallDirBtn.Visibility = Visibility.Visible;
                    }
                    LaunchNowBtn.Visibility = DeployedTool.DeploymentStatus == DeploymentStatus.DeployedSuccess
                        ? Visibility.Visible
                        : Visibility.Collapsed;

                    CloseBtn.Content = "完成";
                    FinishRunState(true);
                }
                else
                {
                    string step = deployRes != null ? deployRes.FailedStep : "未知步骤";
                    string err = deployRes != null ? deployRes.ErrorMessage : "部署失败。";
                    string sug = deployRes != null ? deployRes.Suggestion : string.Empty;

                    StepStatusText.Text = "部署失败（卡在：" + step + "）";
                    StepDetailText.Text = err;
                    DeployProgressBar.IsIndeterminate = false;
                    BlockerPanel.Visibility = Visibility.Visible;
                    BlockerTitleText.Text = "卡在步骤：" + step;
                    BlockerDetailText.Text = err + (string.IsNullOrWhiteSpace(sug) ? "" : "\n建议：" + sug);
                    AppendLog("[失败 - " + step + "] " + err);
                    if (analysis != null && Directory.Exists(analysis.InstallDirectory))
                    {
                        OpenInstallDirBtn.Visibility = Visibility.Visible;
                    }
                    FinishRunState(false);
                }
            }));
        }

        private void ShowAnalysisCard(ProjectAnalysisResult analysis)
        {
            AnalysisCard.Visibility = Visibility.Visible;
            RepoNameText.Text = analysis.RepoInfo.FullName + "  ★ " + analysis.RepoInfo.StargazersCount +
                (string.IsNullOrWhiteSpace(analysis.TargetVersion) ? "" : "  |  版本：" + analysis.TargetVersion);
            RepoDescText.Text = string.IsNullOrWhiteSpace(analysis.RepoInfo.Description)
                ? "（仓库未填写描述）"
                : analysis.RepoInfo.Description;
            ProjectKindBadgeText.Text = FormatProjectKind(analysis.ProjectKind);

            string pkgSizeNote = string.Empty;
            if (analysis.RequiredAssets != null && analysis.RequiredAssets.Count > 0)
            {
                long totalBytes = 0;
                for (int i = 0; i < analysis.RequiredAssets.Count; i++)
                {
                    if (analysis.RequiredAssets[i].Asset != null && analysis.RequiredAssets[i].Asset.Size > 0)
                    {
                        totalBytes += analysis.RequiredAssets[i].Asset.Size;
                    }
                }
                pkgSizeNote = string.Format("  |  下载文件：{0} 个（{1}）",
                    analysis.RequiredAssets.Count,
                    totalBytes > 0 ? ProjectAnalyzerService.FormatFileSize(totalBytes) : "待响应获取大小");
            }

            InstallStrategyText.Text = "识别方案：" + (analysis.InstallStrategySummary ?? "未找到合适方案") +
                                       pkgSizeNote +
                                       "  |  自动分类：" + analysis.SuggestedCategoryName + "（" + analysis.ClassificationSource + "）" +
                                       "\n目标安装目录：" + (analysis.InstallDirectory ?? string.Empty);
            PlannedActionsText.Text = analysis.PlannedActionsSummary ?? string.Empty;

            CategoryCombo.SelectedValue = analysis.SuggestedCategoryId;
            AppendLog(string.Format("分析完成：类型={0}, 分类={1}, 方案={2}{3}",
                ProjectKindBadgeText.Text, analysis.SuggestedCategoryName, analysis.InstallStrategySummary, pkgSizeNote));
        }

        private static string FormatProjectKind(ProjectKind kind)
        {
            switch (kind)
            {
                case ProjectKind.WindowsBinaryRelease: return "Windows 预编译软件";
                case ProjectKind.PythonProject: return "Python 开源项目";
                case ProjectKind.NodeJsProject: return "Node.js / Electron 项目";
                case ProjectKind.ScriptProject: return "Windows 脚本项目";
                case ProjectKind.DotNetProject: return ".NET 源码项目";
                case ProjectKind.GoProject: return "Go 源码项目";
                case ProjectKind.RustProject: return "Rust 源码项目";
                case ProjectKind.JavaProject: return "Java 源码项目";
                case ProjectKind.DockerProject: return "Docker 容器项目";
                default: return "未知类型";
            }
        }

        private void UpdateProgressUi(DeployProgressInfo info)
        {
            if (info == null) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (!string.IsNullOrWhiteSpace(info.StepTitle))
                {
                    StepStatusText.Text = info.TotalSteps > 0 && info.StepIndex > 0
                        ? string.Format("[{0}/{1}] {2}", info.StepIndex, info.TotalSteps, info.StepTitle)
                        : info.StepTitle;
                }
                if (!string.IsNullOrWhiteSpace(info.DetailText))
                {
                    StepDetailText.Text = info.DetailText;
                }
                if (info.ProgressPercent > 0 || !info.IsIndeterminate)
                {
                    DeployProgressBar.IsIndeterminate = info.IsIndeterminate;
                    if (!info.IsIndeterminate)
                    {
                        DeployProgressBar.Value = Math.Max(0, Math.Min(100, info.ProgressPercent));
                        ProgressPercentText.Text = string.Format("{0:F0}%", DeployProgressBar.Value);
                    }
                    else
                    {
                        ProgressPercentText.Text = "进行中";
                    }
                }
                if (!string.IsNullOrWhiteSpace(info.LogLine))
                {
                    AppendLog(info.LogLine);
                }
            }));
        }

        private void AppendLog(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            LogTextBox.AppendText(string.Format("[{0}] {1}\r\n", DateTime.Now.ToString("HH:mm:ss"), line));
            LogTextBox.ScrollToEnd();
        }

        private void FinishRunState(bool succeeded)
        {
            _isRunning = false;
            CancelDeployBtn.Visibility = Visibility.Collapsed;
            StartBtn.IsEnabled = _updateOrRepairTarget == null;
            UrlBox.IsEnabled = _updateOrRepairTarget == null;
            RetryBtn.Visibility = succeeded ? Visibility.Collapsed : Visibility.Visible;
        }

        private ToolItem FindExistingByRepo(string fullName)
        {
            for (int i = 0; i < _existingTools.Count; i++)
            {
                if (string.Equals(_existingTools[i].GitHubRepo, fullName, StringComparison.OrdinalIgnoreCase))
                {
                    return _existingTools[i];
                }
            }
            return null;
        }

        private static bool EnsureRootWritable(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write_test_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void AuthorizeBtn_Click(object sender, RoutedEventArgs e)
        {
            _authGranted = true;
            if (_authWaitEvent != null) _authWaitEvent.Set();
        }

        private void CancelDeployBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null && !_cts.IsCancellationRequested)
            {
                _cts.Cancel();
            }
            if (_authWaitEvent != null)
            {
                _authWaitEvent.Set();
            }
        }

        private void OpenInstallDirBtn_Click(object sender, RoutedEventArgs e)
        {
            string dir = DeployedTool != null && !string.IsNullOrEmpty(DeployedTool.InstallDirectory)
                ? DeployedTool.InstallDirectory
                : (_currentAnalysis != null ? _currentAnalysis.InstallDirectory : string.Empty);

            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                try { Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
            }
        }

        private void LaunchNowBtn_Click(object sender, RoutedEventArgs e)
        {
            LaunchRequestedAfterClose = true;
            DialogResult = true;
            Close();
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isRunning)
            {
                MessageBoxResult res = MessageBox.Show(this, "部署任务正在进行中，确定取消并关闭窗口吗？", "确认取消",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes) return;
                CancelDeployBtn_Click(sender, e);
            }
            DialogResult = DeployedTool != null;
            Close();
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_isRunning && _cts != null && !_cts.IsCancellationRequested)
            {
                _cts.Cancel();
                if (_authWaitEvent != null) _authWaitEvent.Set();
            }
        }
    }
}
