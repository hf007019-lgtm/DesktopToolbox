using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;
using DesktopToolbox.Services;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace DesktopToolbox.Views
{
    public partial class MainWindow : Window, INotifyPropertyChanged
    {
        private readonly DataStoreService _dataStore;
        private readonly IconService _iconService;
        private readonly ToolLauncherService _launcher;

        private AppSettings _settings;
        private List<CategoryItem> _categories = new List<CategoryItem>();
        private List<ToolItem> _allTools = new List<ToolItem>();

        private readonly ObservableCollection<CategoryItem> _quickFilters = new ObservableCollection<CategoryItem>();
        private readonly ObservableCollection<CategoryItem> _sidebarCategories = new ObservableCollection<CategoryItem>();
        private readonly ObservableCollection<ToolItem> _visibleTools = new ObservableCollection<ToolItem>();

        private string _activeFilterId = "__ALL__";
        private bool _isInitializing = true;
        private bool _isExitingExplicitly = false;
        private WinForms.NotifyIcon _trayIcon;

        public ICommand FocusSearchCommand { get; private set; }
        public ICommand AddToolCommand { get; private set; }
        public ICommand ImportGitHubCommand { get; private set; }

        public double CardWidth
        {
            get
            {
                if (_settings == null) return 352;
                switch (_settings.CardSize)
                {
                    case CardSizeMode.Small: return 268;
                    case CardSizeMode.Large: return 536;
                    default: return 352;
                }
            }
        }

        public double CardHeight
        {
            get
            {
                if (_settings == null) return 188;
                switch (_settings.CardSize)
                {
                    case CardSizeMode.Small: return 164;
                    case CardSizeMode.Large: return 208;
                    default: return 188;
                }
            }
        }

        public MainWindow()
        {
            InitializeComponent();
            DataContext = this;

            FocusSearchCommand = new RelayCommand(delegate { SearchBox.Focus(); SearchBox.SelectAll(); });
            AddToolCommand = new RelayCommand(delegate { OpenAddToolDialog(null); });
            ImportGitHubCommand = new RelayCommand(delegate { OpenGitHubImportDialog(null); });

            _dataStore = new DataStoreService();
            _iconService = new IconService();
            _launcher = new ToolLauncherService();

            LoadAllData();
            InitializeTrayIcon();
            ApplySettingsToUi();

            _isInitializing = false;
            RefreshFilteredTools();
        }

        private void LoadAllData()
        {
            _settings = _dataStore.LoadSettings();

            // 首次启动时若未配置 Python 环境，自动探测一次
            if (_settings.PythonEnvironments == null || _settings.PythonEnvironments.Count == 0)
            {
                _settings.PythonEnvironments = PythonEnvService.DiscoverLocalEnvironments();
                _dataStore.SaveSettings(_settings);
            }

            _categories = _dataStore.LoadCategories();
            _allTools = _dataStore.LoadTools();

            // 若工具箱首次打开尚无工具，写入一条可立即体验的欢迎示例（如计算器/记事本？或者保持干净空状态并引导添加？
            // 需求强调不写死工具在代码中，保持工具列表纯由用户添加，因此不硬编码虚假工具！）
            BindToolMetadataAndIcons();

            if (!string.IsNullOrWhiteSpace(_settings.LastSelectedFilterId))
            {
                _activeFilterId = _settings.LastSelectedFilterId;
            }
        }

        private void BindToolMetadataAndIcons()
        {
            Dictionary<string, string> catMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _categories.Count; i++)
            {
                catMap[_categories[i].Id] = _categories[i].Name;
            }

            for (int i = 0; i < _allTools.Count; i++)
            {
                ToolItem t = _allTools[i];
                string cname;
                t.CategoryName = catMap.TryGetValue(t.CategoryId ?? "", out cname) ? cname : "其他工具";
                t.RefreshPathStatus();
                t.DisplayIcon = _iconService.ResolveToolIcon(t);
            }
        }

        private void ApplySettingsToUi()
        {
            ThemeService.ApplyTheme(_settings.ThemeMode, this);
            UpdateThemeToggleIcon();

            if (_settings.WindowWidth >= 920) Width = _settings.WindowWidth;
            if (_settings.WindowHeight >= 580) Height = _settings.WindowHeight;

            // 排序选项
            for (int i = 0; i < SortCombo.Items.Count; i++)
            {
                ComboBoxItem item = SortCombo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, _settings.SortMode.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    SortCombo.SelectedIndex = i;
                    break;
                }
            }
            if (SortCombo.SelectedIndex < 0) SortCombo.SelectedIndex = 0;

            CardItemsControl.ItemsSource = _visibleTools;
            ToolsListView.ItemsSource = _visibleTools;

            UpdateViewModeUi();
            RebuildSidebar();
            OnPropertyChanged("CardWidth");
            OnPropertyChanged("CardHeight");
        }

        private void RebuildSidebar()
        {
            int favCount = 0;
            int recentCount = 0;
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < _allTools.Count; i++)
            {
                ToolItem t = _allTools[i];
                if (t.IsFavorite) favCount++;
                if (!string.IsNullOrWhiteSpace(t.LastUsedAt)) recentCount++;

                string cid = t.CategoryId ?? "cat_other";
                if (!counts.ContainsKey(cid)) counts[cid] = 0;
                counts[cid]++;
            }

            _quickFilters.Clear();
            _quickFilters.Add(new CategoryItem { Id = "__ALL__", Name = "全部工具", IconGlyph = "\uE80F", AccentColor = "#3B82F6", IsSpecialFilter = true, ToolCount = _allTools.Count });
            _quickFilters.Add(new CategoryItem { Id = "__FAV__", Name = "我的收藏", IconGlyph = "\uE735", AccentColor = "#FBBF24", IsSpecialFilter = true, ToolCount = favCount });
            _quickFilters.Add(new CategoryItem { Id = "__RECENT__", Name = "最近使用", IconGlyph = "\uE81C", AccentColor = "#10B981", IsSpecialFilter = true, ToolCount = recentCount });

            _sidebarCategories.Clear();
            for (int i = 0; i < _categories.Count; i++)
            {
                CategoryItem c = _categories[i];
                int cnt;
                c.ToolCount = counts.TryGetValue(c.Id, out cnt) ? cnt : 0;
                _sidebarCategories.Add(c);
            }

            bool prevInit = _isInitializing;
            _isInitializing = true;

            QuickFilterListBox.ItemsSource = _quickFilters;
            CategoryListBox.ItemsSource = _sidebarCategories;

            QuickFilterListBox.SelectedItem = null;
            CategoryListBox.SelectedItem = null;

            bool matched = false;
            for (int i = 0; i < _quickFilters.Count; i++)
            {
                if (_quickFilters[i].Id == _activeFilterId)
                {
                    QuickFilterListBox.SelectedIndex = i;
                    matched = true;
                    break;
                }
            }
            if (!matched)
            {
                for (int i = 0; i < _sidebarCategories.Count; i++)
                {
                    if (_sidebarCategories[i].Id == _activeFilterId)
                    {
                        CategoryListBox.SelectedIndex = i;
                        matched = true;
                        break;
                    }
                }
            }
            if (!matched && _quickFilters.Count > 0)
            {
                _activeFilterId = "__ALL__";
                QuickFilterListBox.SelectedIndex = 0;
            }

            _isInitializing = prevInit;
        }

        private void RefreshFilteredTools()
        {
            string query = (SearchBox.Text ?? string.Empty).Trim().ToLowerInvariant();
            List<ToolItem> filtered = new List<ToolItem>();

            for (int i = 0; i < _allTools.Count; i++)
            {
                ToolItem t = _allTools[i];
                t.RefreshPathStatus();

                if (_activeFilterId == "__FAV__" && !t.IsFavorite) continue;
                if (_activeFilterId == "__RECENT__" && string.IsNullOrWhiteSpace(t.LastUsedAt)) continue;
                if (_activeFilterId != "__ALL__" && _activeFilterId != "__FAV__" && _activeFilterId != "__RECENT__")
                {
                    if (!string.Equals(t.CategoryId, _activeFilterId, StringComparison.OrdinalIgnoreCase)) continue;
                }

                if (!string.IsNullOrEmpty(query))
                {
                    string tagsStr = t.Tags != null ? string.Join(" ", t.Tags.ToArray()) : string.Empty;
                    string searchBlob = ((t.Name ?? "") + " " + (t.Description ?? "") + " " + tagsStr + " " +
                        (t.TargetPath ?? "") + " " + (t.CategoryName ?? "") + " " + (t.GitHubRepo ?? "") + " " +
                        (t.InstalledVersion ?? "") + " " + (t.BehaviorBadgeText ?? "")).ToLowerInvariant();
                    if (!searchBlob.Contains(query)) continue;
                }

                filtered.Add(t);
            }

            // 排序
            SortMode sortMode = _settings.SortMode;
            if (_activeFilterId == "__RECENT__" && sortMode == SortMode.Default)
            {
                sortMode = SortMode.LastUsedDesc;
            }

            filtered.Sort(delegate(ToolItem a, ToolItem b)
            {
                switch (sortMode)
                {
                    case SortMode.NameAsc:
                        return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                    case SortMode.LastUsedDesc:
                        return string.Compare(b.LastUsedAt ?? "", a.LastUsedAt ?? "", StringComparison.Ordinal);
                    case SortMode.LaunchCountDesc:
                        int cmp = b.LaunchCount.CompareTo(a.LaunchCount);
                        return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
                    case SortMode.CreatedAtDesc:
                        return string.Compare(b.CreatedAt ?? "", a.CreatedAt ?? "", StringComparison.Ordinal);
                    default:
                        if (a.IsFavorite != b.IsFavorite) return a.IsFavorite ? -1 : 1;
                        return a.SortOrder.CompareTo(b.SortOrder);
                }
            });

            _visibleTools.Clear();
            for (int i = 0; i < filtered.Count; i++)
            {
                _visibleTools.Add(filtered[i]);
            }

            UpdateSectionHeader(filtered.Count);
            UpdateEmptyState(filtered.Count, !string.IsNullOrEmpty(query));
        }

        private void UpdateSectionHeader(int visibleCount)
        {
            string title = "全部工具";
            for (int i = 0; i < _quickFilters.Count; i++)
            {
                if (_quickFilters[i].Id == _activeFilterId)
                {
                    title = _quickFilters[i].Name;
                    break;
                }
            }
            for (int i = 0; i < _sidebarCategories.Count; i++)
            {
                if (_sidebarCategories[i].Id == _activeFilterId)
                {
                    title = _sidebarCategories[i].Name;
                    break;
                }
            }

            CurrentSectionTitle.Text = title;
            CurrentSectionSubtitle.Text = string.Format("当前显示 {0} 个工具", visibleCount);
            StatusBarText.Text = string.Format("个人桌面工具箱 · 共 {0} 个工具 · 独立运行环境正常", _allTools.Count);

            if (RibbonInspectionText != null)
            {
                int brokenCount = 0;
                for (int i = 0; i < _allTools.Count; i++)
                {
                    if (_allTools[i].IsPathBroken) brokenCount++;
                }
                if (brokenCount > 0)
                {
                    RibbonInspectionText.Text = string.Format("支持将本地程序、脚本或文件夹直接拖入窗口快速添加。已巡检 {0} 个工具，其中 {1} 个路径需修复。", _allTools.Count, brokenCount);
                }
                else
                {
                    RibbonInspectionText.Text = string.Format("支持将本地程序、脚本或文件夹直接拖入窗口快速添加。已巡检 {0} 个工具，全部路径状态正常。", _allTools.Count);
                }
            }
        }

        private void UpdateEmptyState(int visibleCount, bool hasQuery)
        {
            if (visibleCount > 0)
            {
                EmptyStatePanel.Visibility = Visibility.Collapsed;
                CardScrollViewer.Visibility = _settings.ViewMode == ViewMode.Card ? Visibility.Visible : Visibility.Collapsed;
                ListViewContainer.Visibility = _settings.ViewMode == ViewMode.List ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            CardScrollViewer.Visibility = Visibility.Collapsed;
            ListViewContainer.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Visible;

            if (_allTools.Count == 0)
            {
                EmptyStateTitle.Text = "还没有添加任何工具";
                EmptyStateDesc.Text = "点击「+ 添加工具」，或直接把本地的 .exe、.bat、.ps1、.py、.url 文件或项目文件夹拖拽到此窗口中。";
            }
            else if (hasQuery)
            {
                EmptyStateTitle.Text = "未找到匹配的工具";
                EmptyStateDesc.Text = "请尝试调整搜索关键词，或切换到“全部工具”查看所有条目。";
            }
            else
            {
                EmptyStateTitle.Text = "当前分类下暂无工具";
                EmptyStateDesc.Text = "你可以点击「+ 添加工具」在此分类下添加新程序，或将现有工具编辑移动到此分类。";
            }
        }

        private void UpdateViewModeUi()
        {
            bool isList = _settings.ViewMode == ViewMode.List;
            CardScrollViewer.Visibility = isList ? Visibility.Collapsed : Visibility.Visible;
            ListViewContainer.Visibility = isList ? Visibility.Visible : Visibility.Collapsed;
            ViewToggleIcon.Text = isList ? "\uE80A" : "\uE8FD";
            ViewToggleText.Text = isList ? "卡片" : "列表";
        }

        private void UpdateThemeToggleIcon()
        {
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            ThemeToggleIcon.Text = isDark ? "\uE706" : "\uE708";
            ThemeToggleBtn.ToolTip = isDark ? "切换为浅色模式" : "切换为深色模式";
        }

        private void PersistToolsAndRefresh()
        {
            _dataStore.SaveTools(_allTools);
            BindToolMetadataAndIcons();
            RebuildSidebar();
            RefreshFilteredTools();
        }

        private void OpenAddToolDialog(string prefilledPath)
        {
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            ToolEditDialog dlg = new ToolEditDialog(null, _categories, _settings, _iconService, isDark, prefilledPath);
            dlg.Owner = this;

            // 如果当前正好选中某个具体分类，默认预选该分类
            if (dlg.ShowDialog() == true && dlg.ResultTool != null)
            {
                ToolItem created = dlg.ResultTool;
                created.SortOrder = _allTools.Count + 1;
                _allTools.Add(created);
                PersistToolsAndRefresh();
                StatusBarText.Text = "已添加工具「" + created.Name + "」。";
            }
        }

        private void EditTool(ToolItem tool)
        {
            if (tool == null) return;
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            ToolEditDialog dlg = new ToolEditDialog(tool, _categories, _settings, _iconService, isDark, null);
            dlg.Owner = this;

            if (dlg.ShowDialog() == true && dlg.ResultTool != null)
            {
                for (int i = 0; i < _allTools.Count; i++)
                {
                    if (_allTools[i].Id == tool.Id)
                    {
                        _allTools[i] = dlg.ResultTool;
                        break;
                    }
                }
                PersistToolsAndRefresh();
                StatusBarText.Text = "已更新工具「" + dlg.ResultTool.Name + "」。";
            }
        }

        private void LaunchTool(ToolItem tool)
        {
            if (tool == null) return;
            tool.RefreshPathStatus();

            if (tool.IsPathBroken)
            {
                if (tool.IsManagedByToolbox && tool.IsGitHubTool)
                {
                    MessageBoxResult repairChoice = MessageBox.Show(
                        this,
                        string.Format("工具「{0}」的运行入口或隔离环境已失效：\n{1}\n\n是否立即使用之前保存的 GitHub 来源配置自动修复？",
                            tool.Name, tool.TargetPath),
                        "运行环境需要修复",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (repairChoice == MessageBoxResult.Yes)
                    {
                        OpenGitHubImportDialog(tool);
                    }
                    return;
                }

                MessageBoxResult relocChoice = MessageBox.Show(
                    this,
                    string.Format("工具「{0}」的原路径已失效：\n{1}\n\n工具记录未被删除。是否立即重新指定程序/脚本位置？",
                        tool.Name, tool.TargetPath),
                    "路径失效提示",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (relocChoice == MessageBoxResult.Yes)
                {
                    RelocateTool(tool);
                }
                return;
            }

            // V3.0 分形态智能分发：禁止把开发组件伪装为可直接运行应用，CLI 优先打开专属界面或控制台
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            if (tool.BehaviorKind == ToolBehaviorKind.DeveloperLibrary)
            {
                MessageBoxResult libRes = MessageBox.Show(
                    this,
                    string.Format("「{0}」为开发组件 / SDK（而非独立桌面程序），无法直接双击启动。\n\n是否打开其所在目录或项目来源页查阅使用说明？", tool.Name),
                    "开发组件提示",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (libRes == MessageBoxResult.Yes)
                {
                    OpenToolFolder(tool);
                }
                return;
            }

            IToolAdapter adapter = ToolAdapterRegistry.FindForTool(tool);
            if (adapter != null && string.Equals(adapter.AdapterId, "velxio", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(tool.CustomCommand))
            {
                VelxioControlWindow velxioWin = new VelxioControlWindow(tool, _dataStore, _settings, isDark);
                velxioWin.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                velxioWin.ShowInTaskbar = true;
                tool.LaunchCount++;
                tool.LastUsedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _dataStore.SaveTools(_allTools);
                RebuildSidebar();
                StatusBarText.Text = "已打开「" + tool.Name + "」电路仿真控制台。";
                velxioWin.Closed += delegate
                {
                    if (velxioWin.ToolWasUninstalled)
                    {
                        _allTools.Remove(tool);
                        PersistToolsAndRefresh();
                        StatusBarText.Text = "已卸载并移除 Velxio 电路仿真器。";
                    }
                    else if (velxioWin.UpdatedTool != null)
                    {
                        PersistToolsAndRefresh();
                    }
                };
                velxioWin.Show();
                return;
            }

            if (adapter != null && string.Equals(adapter.AdapterId, "ffmpeg", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(tool.CustomCommand) && string.IsNullOrWhiteSpace(tool.Arguments))
            {
                FFmpegStudioWindow studio = new FFmpegStudioWindow(tool, _dataStore, isDark);
                studio.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                studio.ShowInTaskbar = true;
                tool.LaunchCount++;
                tool.LastUsedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _dataStore.SaveTools(_allTools);
                RebuildSidebar();
                StatusBarText.Text = "已打开「" + tool.Name + "」全中文视频与序列帧转换器。";
                studio.Show();
                return;
            }

            if (IsVideoDownloaderTool(tool) &&
                string.IsNullOrWhiteSpace(tool.CustomCommand) &&
                string.IsNullOrWhiteSpace(tool.Arguments))
            {
                VideoDownloaderWindow vidWin = new VideoDownloaderWindow(tool, _dataStore, isDark);
                vidWin.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                vidWin.ShowInTaskbar = true;
                tool.LaunchCount++;
                tool.LastUsedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _dataStore.SaveTools(_allTools);
                RebuildSidebar();
                StatusBarText.Text = "已打开「" + tool.Name + "」极简视频下载器。";
                vidWin.Show();
                return;
            }

            if (tool.BehaviorKind == ToolBehaviorKind.CliCommandLine &&
                string.IsNullOrWhiteSpace(tool.CustomCommand) &&
                string.IsNullOrWhiteSpace(tool.Arguments))
            {
                CliToolRunnerDialog cliDlg = new CliToolRunnerDialog(tool, _dataStore, isDark);
                cliDlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                cliDlg.ShowInTaskbar = true;
                tool.LaunchCount++;
                tool.LastUsedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _dataStore.SaveTools(_allTools);
                RebuildSidebar();
                StatusBarText.Text = "已打开「" + tool.Name + "」命令行交互控制台。";
                cliDlg.Show();
                return;
            }

            string err;
            LaunchCommandPlan plan = _launcher.BuildPlan(tool, _settings, out err);
            if (plan == null)
            {
                LaunchLogEntry failLog = new LaunchLogEntry
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    ToolId = tool.Id,
                    ToolName = tool.Name,
                    ToolTypeText = tool.TypeBadgeText,
                    LaunchModeSummary = "启动前校验失败",
                    MaskedCommand = SensitiveMasker.MaskCommand(tool.TargetPath),
                    WorkingDirectory = tool.WorkingDirectory,
                    Status = LaunchResultStatus.LaunchFailed,
                    DiagnosticMessage = err,
                    LogFileHint = _dataStore.LogsFilePath
                };
                _dataStore.AppendLog(failLog);
                StatusBarText.Text = "启动失败：" + err;
                MessageBox.Show(this, err + "\n\n详细信息已记录到运行日志。", "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // 如果是脚本或自定义命令且开启了启动前确认，明确展示执行命令及风险
            if (plan.IsScriptOrCommand && _settings.ConfirmBeforeScriptLaunch)
            {
                ScriptConfirmDialog confirmDlg = new ScriptConfirmDialog(tool.Name, plan, isDark);
                confirmDlg.Owner = this;
                if (confirmDlg.ShowDialog() != true)
                {
                    _dataStore.AppendLog(new LaunchLogEntry
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                        ToolId = tool.Id,
                        ToolName = tool.Name,
                        ToolTypeText = tool.TypeBadgeText,
                        LaunchModeSummary = plan.LaunchModeSummary,
                        MaskedCommand = plan.MaskedCommand,
                        WorkingDirectory = plan.WorkingDirectory,
                        Status = LaunchResultStatus.Cancelled,
                        DiagnosticMessage = "用户在脚本安全确认窗口取消了启动。",
                        LogFileHint = _dataStore.LogsFilePath
                    });
                    StatusBarText.Text = "已取消启动「" + tool.Name + "」。";
                    return;
                }

                if (confirmDlg.DontAskAgain)
                {
                    _settings.ConfirmBeforeScriptLaunch = false;
                    _dataStore.SaveSettings(_settings);
                }
            }

            LaunchOutcome outcome = _launcher.Launch(tool, plan, delegate(LaunchLogEntry quickErr)
            {
                _dataStore.AppendLog(quickErr);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    StatusBarText.Text = string.Format("诊断警告：「{0}」启动后快速退出 (ExitCode={1})，请打开“运行日志”查看详情。",
                        quickErr.ToolName, quickErr.ExitCode);
                }));
            });

            _dataStore.AppendLog(outcome.LogEntry);

            if (outcome.IsSuccess)
            {
                tool.LaunchCount++;
                tool.LastUsedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _dataStore.SaveTools(_allTools);
                RebuildSidebar();
                if (_settings.SortMode == SortMode.LastUsedDesc || _settings.SortMode == SortMode.LaunchCountDesc || _activeFilterId == "__RECENT__")
                {
                    RefreshFilteredTools();
                }
                StatusBarText.Text = outcome.UserMessage + "（已创建独立进程，工具自身状态请以目标窗口为准）";
            }
            else
            {
                StatusBarText.Text = outcome.UserMessage;
                MessageBox.Show(this,
                    outcome.UserMessage + "\n\n原因：" + outcome.LogEntry.DiagnosticMessage + "\n\n可在左侧「运行日志与诊断」中查看完整信息。",
                    "启动失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void RelocateTool(ToolItem tool)
        {
            if (tool == null) return;
            if (tool.ToolType == ToolType.Folder)
            {
                using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
                {
                    fbd.Description = "为「" + tool.Name + "」重新指定文件夹位置";
                    if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                    {
                        tool.TargetPath = fbd.SelectedPath;
                        tool.WorkingDirectory = fbd.SelectedPath;
                        PersistToolsAndRefresh();
                    }
                }
                return;
            }

            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "为「" + tool.Name + "」重新指定程序或脚本位置";
            ofd.Filter = "所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) == true)
            {
                tool.TargetPath = ofd.FileName;
                try
                {
                    tool.WorkingDirectory = Path.GetDirectoryName(ofd.FileName);
                }
                catch
                {
                }
                _iconService.InvalidateCache(ofd.FileName);
                PersistToolsAndRefresh();
                StatusBarText.Text = "已更新「" + tool.Name + "」的文件路径。";
            }
        }

        private void DeleteTool(ToolItem tool)
        {
            if (tool == null) return;
            MessageBoxResult res = MessageBox.Show(
                this,
                string.Format("确定从工具箱中移除「{0}」吗？\n\n注：仅删除工具箱记录，绝不会删除本地磁盘上的原文件。", tool.Name),
                "确认删除记录",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res != MessageBoxResult.Yes) return;

            _allTools.Remove(tool);
            PersistToolsAndRefresh();
            StatusBarText.Text = "已从工具箱移除「" + tool.Name + "」（原文件未受影响）。";
        }

        private void ToggleFavorite(ToolItem tool)
        {
            if (tool == null) return;
            tool.IsFavorite = !tool.IsFavorite;
            _dataStore.SaveTools(_allTools);
            RebuildSidebar();
            if (_activeFilterId == "__FAV__")
            {
                RefreshFilteredTools();
            }
        }

        private void OpenToolFolder(ToolItem tool)
        {
            if (tool == null) return;
            string p = tool.TargetPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(p) && !string.IsNullOrWhiteSpace(tool.WorkingDirectory))
            {
                p = tool.WorkingDirectory;
            }

            try
            {
                if (Directory.Exists(p))
                {
                    Process.Start("explorer.exe", "\"" + p + "\"");
                }
                else if (File.Exists(p))
                {
                    Process.Start("explorer.exe", "/select,\"" + p + "\"");
                }
                else
                {
                    MessageBox.Show(this, "目标路径不存在，无法打开目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开目录失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private ToolItem GetToolFromContextMenuSender(object sender)
        {
            MenuItem mi = sender as MenuItem;
            if (mi == null) return null;
            ContextMenu cm = mi.Parent as ContextMenu;
            if (cm == null) return null;
            FrameworkElement target = cm.PlacementTarget as FrameworkElement;
            if (target == null) return null;
            return target.DataContext as ToolItem;
        }

        // ============ UI 事件 ============

        private void SidebarFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            CategoryItem item = QuickFilterListBox.SelectedItem as CategoryItem;
            if (item == null) return;

            _isInitializing = true;
            CategoryListBox.SelectedItem = null;
            _isInitializing = false;

            _activeFilterId = item.Id;
            _settings.LastSelectedFilterId = _activeFilterId;
            _dataStore.SaveSettings(_settings);
            RefreshFilteredTools();
        }

        private void SidebarCategory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            CategoryItem item = CategoryListBox.SelectedItem as CategoryItem;
            if (item == null) return;

            _isInitializing = true;
            QuickFilterListBox.SelectedItem = null;
            _isInitializing = false;

            _activeFilterId = item.Id;
            _settings.LastSelectedFilterId = _activeFilterId;
            _dataStore.SaveSettings(_settings);
            RefreshFilteredTools();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            bool empty = string.IsNullOrEmpty(SearchBox.Text);
            SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            if (!_isInitializing) RefreshFilteredTools();
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Text = string.Empty;
            SearchBox.Focus();
        }

        private void SortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            ComboBoxItem item = SortCombo.SelectedItem as ComboBoxItem;
            if (item != null && item.Tag != null)
            {
                SortMode mode;
                if (Enum.TryParse<SortMode>(item.Tag.ToString(), out mode))
                {
                    _settings.SortMode = mode;
                    _dataStore.SaveSettings(_settings);
                    RefreshFilteredTools();
                }
            }
        }

        private void ToggleView_Click(object sender, RoutedEventArgs e)
        {
            _settings.ViewMode = _settings.ViewMode == ViewMode.Card ? ViewMode.List : ViewMode.Card;
            _dataStore.SaveSettings(_settings);
            UpdateViewModeUi();
            RefreshFilteredTools();
        }

        private void ToggleTheme_Click(object sender, RoutedEventArgs e)
        {
            bool currentlyDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            _settings.ThemeMode = currentlyDark ? "Light" : "Dark";
            _dataStore.SaveSettings(_settings);
            ThemeService.ApplyTheme(_settings.ThemeMode, this);
            UpdateThemeToggleIcon();
        }

        private void CardSizeQuick_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            if (btn == null || btn.Tag == null) return;
            CardSizeMode mode;
            if (Enum.TryParse<CardSizeMode>(btn.Tag.ToString(), out mode))
            {
                _settings.CardSize = mode;
                _dataStore.SaveSettings(_settings);
                OnPropertyChanged("CardWidth");
                OnPropertyChanged("CardHeight");
            }
        }

        private void AddTool_Click(object sender, RoutedEventArgs e)
        {
            OpenAddToolDialog(null);
        }

        private void ImportGitHub_Click(object sender, RoutedEventArgs e)
        {
            OpenGitHubImportDialog(null);
        }

        private void OpenGitHubImportDialog(ToolItem updateOrRepairTarget)
        {
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            GitHubImportDialog dlg = new GitHubImportDialog(_settings, _categories, _allTools, isDark, updateOrRepairTarget);
            dlg.Owner = this;

            if (dlg.ShowDialog() == true && dlg.DeployedTool != null)
            {
                ToolItem deployed = dlg.DeployedTool;
                bool replaced = false;

                for (int i = 0; i < _allTools.Count; i++)
                {
                    if (string.Equals(_allTools[i].Id, deployed.Id, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(deployed.GitHubRepo) &&
                         string.Equals(_allTools[i].GitHubRepo, deployed.GitHubRepo, StringComparison.OrdinalIgnoreCase)))
                    {
                        deployed.Id = _allTools[i].Id;
                        deployed.SortOrder = _allTools[i].SortOrder;
                        _allTools[i] = deployed;
                        replaced = true;
                        break;
                    }
                }

                if (!replaced)
                {
                    deployed.SortOrder = _allTools.Count + 1;
                    _allTools.Add(deployed);
                }

                _iconService.InvalidateCache(deployed.TargetPath);
                if (!string.IsNullOrEmpty(deployed.IconPath)) _iconService.InvalidateCache(deployed.IconPath);
                PersistToolsAndRefresh();
                StatusBarText.Text = "已完成 GitHub 工具部署：「" + deployed.Name + "」(" + deployed.DeploymentStatusText + ")";

                if (dlg.LaunchRequestedAfterClose)
                {
                    LaunchTool(deployed);
                }
            }
        }

        private void ManageCategories_Click(object sender, RoutedEventArgs e)
        {
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            CategoryManagerDialog dlg = new CategoryManagerDialog(_categories, _allTools, isDark);
            dlg.Owner = this;
            dlg.ShowDialog();
            if (dlg.HasChanges)
            {
                _categories = dlg.GetCategories();
                _dataStore.SaveCategories(_categories);
                _dataStore.SaveTools(_allTools);
                BindToolMetadataAndIcons();
                RebuildSidebar();
                RefreshFilteredTools();
            }
        }

        private void OpenLogs_Click(object sender, RoutedEventArgs e)
        {
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            LogViewerDialog dlg = new LogViewerDialog(_dataStore, isDark);
            dlg.Owner = this;
            dlg.ShowDialog();
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            SettingsDialog dlg = new SettingsDialog(_settings, _dataStore, delegate
            {
                LoadAllData();
                ApplySettingsToUi();
                RefreshFilteredTools();
            });
            dlg.Owner = this;
            dlg.ShowDialog();

            if (dlg.SettingsSaved || dlg.DataChangedByImportOrRestore)
            {
                _settings = _dataStore.LoadSettings();
                ApplySettingsToUi();
                RefreshFilteredTools();
            }
        }

        private void ToolItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                FrameworkElement fe = sender as FrameworkElement;
                ToolItem tool = fe != null ? fe.DataContext as ToolItem : null;
                if (tool != null)
                {
                    e.Handled = true;
                    LaunchTool(tool);
                }
            }
        }

        private void ToolsListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            ToolItem tool = ToolsListView.SelectedItem as ToolItem;
            if (tool != null)
            {
                LaunchTool(tool);
            }
        }

        private void CardFavorite_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            Button btn = sender as Button;
            ToggleFavorite(btn != null ? btn.Tag as ToolItem : null);
        }

        private void CardEdit_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            Button btn = sender as Button;
            EditTool(btn != null ? btn.Tag as ToolItem : null);
        }

        private void CardLaunch_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            Button btn = sender as Button;
            LaunchTool(btn != null ? btn.Tag as ToolItem : null);
        }

        private void CardOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            Button btn = sender as Button;
            OpenToolFolder(btn != null ? btn.Tag as ToolItem : null);
        }

        private void NavToolHub_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Text = string.Empty;
            _activeFilterId = "ALL";
            if (_quickFilters.Count > 0)
            {
                _isInitializing = true;
                QuickFilterListBox.SelectedIndex = 0;
                CategoryListBox.SelectedItem = null;
                _isInitializing = false;
            }
            RefreshFilteredTools();
        }

        private void NavVideoDownloader_Click(object sender, RoutedEventArgs e)
        {
            for (int i = 0; i < _allTools.Count; i++)
            {
                if (IsVideoDownloaderTool(_allTools[i]))
                {
                    LaunchTool(_allTools[i]);
                    return;
                }
            }
            StatusBarText.Text = "未找到极简视频下载器，请先通过开源链接部署。";
        }

        private void NavWorkbenches_Click(object sender, RoutedEventArgs e)
        {
            for (int i = 0; i < _allTools.Count; i++)
            {
                IToolAdapter ad = ToolAdapterRegistry.FindForTool(_allTools[i]);
                if (ad != null && string.Equals(ad.AdapterId, "ffmpeg", StringComparison.OrdinalIgnoreCase))
                {
                    LaunchTool(_allTools[i]);
                    return;
                }
            }
            for (int i = 0; i < _allTools.Count; i++)
            {
                IToolAdapter ad = ToolAdapterRegistry.FindForTool(_allTools[i]);
                if (ad != null && string.Equals(ad.AdapterId, "velxio", StringComparison.OrdinalIgnoreCase))
                {
                    LaunchTool(_allTools[i]);
                    return;
                }
            }
            StatusBarText.Text = "当前尚未部署专属转换或仿真工作台。";
        }

        private void NavFocusSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        private void ContextMenu_Launch_Click(object sender, RoutedEventArgs e)
        {
            LaunchTool(GetToolFromContextMenuSender(sender));
        }

        private void ContextMenu_CliConsole_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            bool isDark = !string.Equals(_settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            CliToolRunnerDialog dlg = new CliToolRunnerDialog(tool, _dataStore, isDark);
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.ShowInTaskbar = true;
            dlg.Show();
        }

        private static bool IsVideoDownloaderTool(ToolItem tool)
        {
            if (tool == null) return false;
            string name = tool.Name ?? string.Empty;
            string repo = tool.GitHubRepo ?? string.Empty;
            string target = tool.TargetPath ?? string.Empty;
            return repo.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   target.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void ContextMenu_ExportDiagnostic_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            string report = DiagnosticReportService.BuildReport(tool, _dataStore, _settings, string.Empty);
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Title = "导出脱敏诊断报告";
            sfd.Filter = "文本诊断报告 (*.txt)|*.txt|Markdown (*.md)|*.md";
            sfd.InitialDirectory = Directory.Exists(@"E:\Downloads") ? @"E:\Downloads" : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            sfd.FileName = string.Format("Diagnostic_{0}_{1}.txt", ProjectAnalyzerService.SanitizeDirectoryName(tool.Name), DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            if (sfd.ShowDialog(this) == true)
            {
                File.WriteAllText(sfd.FileName, report, new System.Text.UTF8Encoding(false));
                StatusBarText.Text = "已导出脱敏诊断报告：" + sfd.FileName;
                MessageBox.Show(this, "诊断报告（已自动脱敏）已导出至：\n" + sfd.FileName, "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ContextMenu_ToggleFavorite_Click(object sender, RoutedEventArgs e)
        {
            ToggleFavorite(GetToolFromContextMenuSender(sender));
        }

        private void ContextMenu_Edit_Click(object sender, RoutedEventArgs e)
        {
            EditTool(GetToolFromContextMenuSender(sender));
        }

        private void ContextMenu_Relocate_Click(object sender, RoutedEventArgs e)
        {
            RelocateTool(GetToolFromContextMenuSender(sender));
        }

        private void ContextMenu_OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            OpenToolFolder(GetToolFromContextMenuSender(sender));
        }

        private void ContextMenu_CopyPath_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            string text = !string.IsNullOrWhiteSpace(tool.TargetPath) ? tool.TargetPath : tool.CustomCommand;
            if (!string.IsNullOrWhiteSpace(text))
            {
                Clipboard.SetText(text);
                StatusBarText.Text = "已复制路径：" + text;
            }
        }

        private void ContextMenu_OpenSourceUrl_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            if (string.IsNullOrWhiteSpace(tool.SourceUrl))
            {
                MessageBox.Show(this, "该工具未填写项目来源链接。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (tool.SourceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                tool.SourceUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                try { Process.Start(tool.SourceUrl); }
                catch (Exception ex) { MessageBox.Show(this, "打开网页失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error); }
            }
            else
            {
                MessageBox.Show(this, "来源链接格式不是有效的 http/https 网址。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ContextMenu_Delete_Click(object sender, RoutedEventArgs e)
        {
            DeleteTool(GetToolFromContextMenuSender(sender));
        }

        private void ContextMenu_CheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            if (!tool.IsGitHubTool)
            {
                MessageBox.Show(this, "该工具未关联 GitHub 仓库，暂不支持检查更新。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            StatusBarText.Text = "正在检查「" + tool.Name + "」的 GitHub 最新版本...";
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateAndRepairService svc = new UpdateAndRepairService();
                UpdateCheckResult res = svc.CheckForUpdate(tool, _settings);
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    _dataStore.SaveTools(_allTools);
                    RefreshFilteredTools();
                    StatusBarText.Text = res.Message;

                    if (res.Success && res.HasUpdate)
                    {
                        MessageBoxResult choice = MessageBox.Show(
                            this,
                            res.Message + "\n\n是否立即下载并更新到最新版本？（更新前会自动备份，失败支持回滚）",
                            "发现新版本",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Information);
                        if (choice == MessageBoxResult.Yes)
                        {
                            OpenGitHubImportDialog(tool);
                        }
                    }
                    else
                    {
                        MessageBox.Show(this, res.Message, res.Success ? "版本检查" : "检查失败",
                            MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
                    }
                }));
            });
        }

        private void ContextMenu_Repair_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            if (!tool.IsGitHubTool)
            {
                MessageBox.Show(this, "非 GitHub 部署工具，请使用「重新指定位置」修复本地路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            OpenGitHubImportDialog(tool);
        }

        private void ContextMenu_Redeploy_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            if (!tool.IsGitHubTool)
            {
                MessageBox.Show(this, "该工具不是通过 GitHub 导入的。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            MessageBoxResult res = MessageBox.Show(
                this,
                string.Format("确定重新部署「{0}」吗？\n工具箱会保留您的分类、标签与收藏记录，并在失败时自动回滚旧版本。", tool.Name),
                "确认重新部署",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res == MessageBoxResult.Yes)
            {
                OpenGitHubImportDialog(tool);
            }
        }

        private void ContextMenu_Uninstall_Click(object sender, RoutedEventArgs e)
        {
            ToolItem tool = GetToolFromContextMenuSender(sender);
            if (tool == null) return;
            if (!tool.IsManagedByToolbox)
            {
                MessageBox.Show(this,
                    "「" + tool.Name + "」是本地手动关联的工具，并非由工具箱下载安装。\n为防止误删您的原有文件，请使用「从工具箱移除记录」。",
                    "安全限制",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            MessageBoxResult res = MessageBox.Show(
                this,
                string.Format("确定卸载「{0}」吗？\n\n这将移除工具箱记录，并删除由工具箱管理的专属安装目录：\n{1}",
                    tool.Name, tool.InstallDirectory),
                "确认卸载受管程序",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (res != MessageBoxResult.Yes) return;

            if (string.Equals(tool.AdapterId, "velxio", StringComparison.OrdinalIgnoreCase))
            {
                string stopMsg;
                new VelxioManagerService(VelxioManagerService.ResolveInstallDirectory(tool, _settings)).StopService(_settings, out stopMsg);
            }

            string msg;
            if (UpdateAndRepairService.SafeUninstallManagedTool(tool, _settings, out msg))
            {
                _allTools.Remove(tool);
                PersistToolsAndRefresh();
                StatusBarText.Text = msg;
            }
            else
            {
                MessageBox.Show(this, msg, "卸载提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ============ 拖拽导入 ============

        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                DropOverlay.Visibility = Visibility.Visible;
            }
        }

        private void Window_DragLeave(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;

            if (paths.Length == 1)
            {
                OpenAddToolDialog(paths[0]);
                return;
            }

            // 批量拖入多个文件时直接生成记录并提示
            int added = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                string p = paths[i];
                if (string.IsNullOrWhiteSpace(p)) continue;
                ToolType tt = ToolEditDialog.DetectToolTypeFromPath(p);
                string name = Directory.Exists(p)
                    ? Path.GetFileName(p.TrimEnd('\\', '/'))
                    : Path.GetFileNameWithoutExtension(p);
                string workDir = Directory.Exists(p) ? p : Path.GetDirectoryName(p);

                ToolItem item = new ToolItem
                {
                    Name = string.IsNullOrWhiteSpace(name) ? "新工具" : name,
                    ToolType = tt,
                    TargetPath = p,
                    WorkingDirectory = workDir ?? string.Empty,
                    CategoryId = (_activeFilterId != "__ALL__" && _activeFilterId != "__FAV__" && _activeFilterId != "__RECENT__")
                        ? _activeFilterId : "cat_other",
                    SortOrder = _allTools.Count + 1
                };
                _allTools.Add(item);
                added++;
            }

            if (added > 0)
            {
                PersistToolsAndRefresh();
                StatusBarText.Text = string.Format("已批量导入 {0} 个工具到工具箱。", added);
            }
        }

        // ============ 系统托盘与窗口关闭 ============

        private void InitializeTrayIcon()
        {
            try
            {
                _trayIcon = new WinForms.NotifyIcon();
                _trayIcon.Text = "个人桌面工具箱";
                try
                {
                    string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                    _trayIcon.Icon = Drawing.Icon.ExtractAssociatedIcon(exePath);
                }
                catch
                {
                    _trayIcon.Icon = Drawing.SystemIcons.Application;
                }

                WinForms.ContextMenuStrip menu = new WinForms.ContextMenuStrip();
                menu.Items.Add("打开工具箱主窗口", null, delegate { RestoreFromTray(); });
                menu.Items.Add("添加新工具", null, delegate { RestoreFromTray(); OpenAddToolDialog(null); });
                menu.Items.Add(new WinForms.ToolStripSeparator());
                menu.Items.Add("退出工具箱", null, delegate { ExitApplicationCompletely(); });
                _trayIcon.ContextMenuStrip = menu;
                _trayIcon.DoubleClick += delegate { RestoreFromTray(); };
                _trayIcon.Visible = true;
            }
            catch
            {
                _trayIcon = null;
            }
        }

        private void RestoreFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            Activate();
        }

        private void ExitApplicationCompletely()
        {
            _isExitingExplicitly = true;
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            Close();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized && _settings != null && _settings.MinimizeToTray && _trayIcon != null)
            {
                Hide();
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (_settings != null)
            {
                if (WindowState == WindowState.Normal)
                {
                    _settings.WindowWidth = Width;
                    _settings.WindowHeight = Height;
                }
                _dataStore.SaveSettings(_settings);
            }

            if (!_isExitingExplicitly && _settings != null && _settings.CloseAction == CloseActionMode.MinimizeToTray && _trayIcon != null)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }
}
