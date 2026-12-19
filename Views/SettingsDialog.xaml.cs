using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;
using DesktopToolbox.Services;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace DesktopToolbox.Views
{
    public partial class SettingsDialog : Window
    {
        private readonly AppSettings _settings;
        private readonly DataStoreService _dataStore;
        private readonly ObservableCollection<PythonEnvItem> _pythonEnvs;
        private readonly Action _onDataRestoredOrImported;
        private readonly string _originalTheme;
        private bool _isInitializing = true;

        public bool SettingsSaved { get; private set; }
        public bool DataChangedByImportOrRestore { get; private set; }

        public SettingsDialog(AppSettings settings, DataStoreService dataStore, Action onDataRestoredOrImported)
        {
            InitializeComponent();
            _settings = settings;
            _dataStore = dataStore;
            _onDataRestoredOrImported = onDataRestoredOrImported;
            _originalTheme = settings.ThemeMode;

            bool isDark = !string.Equals(settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
            DwmHelper.ApplyWindowDarkMode(this, isDark);

            _pythonEnvs = new ObservableCollection<PythonEnvItem>(settings.PythonEnvironments ?? new List<PythonEnvItem>());
            PythonEnvListBox.ItemsSource = _pythonEnvs;

            SelectComboByTag(ThemeCombo, settings.ThemeMode);
            SelectComboByTag(CardSizeCombo, settings.CardSize.ToString());
            SelectComboByTag(CloseActionCombo, settings.CloseAction.ToString());

            DefaultDirBox.Text = settings.DefaultToolsDirectory ?? string.Empty;
            ManagedRootBox.Text = string.IsNullOrWhiteSpace(settings.ManagedToolsRootDirectory)
                ? @"E:\APP\DesktopToolboxTools"
                : settings.ManagedToolsRootDirectory;
            NodeExeBox.Text = settings.NodeExecutablePath ?? string.Empty;
            GitHubTokenBox.Password = settings.GitHubToken ?? string.Empty;
            EnableAiCheckBox.IsChecked = settings.EnableAiClassification;
            AiEndpointBox.Text = settings.AiEndpointUrl ?? string.Empty;
            AiModelBox.Text = settings.AiModelName ?? string.Empty;
            AiApiKeyBox.Password = settings.AiApiKey ?? string.Empty;
            RefreshNodeStatus();

            StartupCheckBox.IsChecked = StartupService.IsStartupEnabled();
            MinimizeTrayCheckBox.IsChecked = settings.MinimizeToTray;
            ScriptConfirmCheckBox.IsChecked = settings.ConfirmBeforeScriptLaunch;
            DataDirText.Text = "当前数据存储目录：" + _dataStore.DataDirectory + "（配置已与程序分离存储，Token 与 API Key 采用 Windows DPAPI 加密保护）";

            RefreshBackups();
            _isInitializing = false;
        }

        private void SelectComboByTag(ComboBox combo, string tag)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                ComboBoxItem item = combo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private string GetSelectedTag(ComboBox combo, string fallback)
        {
            ComboBoxItem item = combo.SelectedItem as ComboBoxItem;
            return item != null && item.Tag != null ? item.Tag.ToString() : fallback;
        }

        private void RefreshBackups()
        {
            List<BackupInfo> backups = _dataStore.ListBackups();
            BackupsCombo.ItemsSource = backups;
            if (backups.Count > 0) BackupsCombo.SelectedIndex = 0;
        }

        private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            string mode = GetSelectedTag(ThemeCombo, "Dark");
            ThemeService.ApplyTheme(mode, this);
        }

        private void BrowseDefaultDir_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                fbd.Description = "选择默认存放开源工具的根目录（建议 D/E 盘）";
                if (!string.IsNullOrWhiteSpace(DefaultDirBox.Text) && Directory.Exists(DefaultDirBox.Text))
                {
                    fbd.SelectedPath = DefaultDirBox.Text;
                }
                if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    DefaultDirBox.Text = fbd.SelectedPath;
                }
            }
        }

        private void BrowseManagedRoot_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                fbd.Description = "选择 GitHub 自动部署工具的统一管理目录";
                if (!string.IsNullOrWhiteSpace(ManagedRootBox.Text) && Directory.Exists(ManagedRootBox.Text))
                {
                    fbd.SelectedPath = ManagedRootBox.Text;
                }
                if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    ManagedRootBox.Text = fbd.SelectedPath;
                }
            }
        }

        private void RefreshNodeStatus()
        {
            NodeToolchainInfo info = NodeEnvService.DiscoverToolchain(_settings);
            NodeStatusText.Text = "Node.js 工具链状态：" + info.Summary;
            if (string.IsNullOrWhiteSpace(NodeExeBox.Text) && info.HasNode)
            {
                NodeExeBox.Text = info.NodeExePath;
            }
        }

        private void ScanNode_Click(object sender, RoutedEventArgs e)
        {
            _settings.NodeExecutablePath = (NodeExeBox.Text ?? string.Empty).Trim();
            NodeToolchainInfo info = NodeEnvService.DiscoverToolchain(_settings);
            if (info.HasNode)
            {
                NodeExeBox.Text = info.NodeExePath;
                _settings.PnpmExecutablePath = info.PnpmCmdPath;
                _settings.NpmExecutablePath = info.NpmCmdPath;
            }
            NodeStatusText.Text = "Node.js 工具链状态：" + info.Summary;
            MessageBox.Show(this, info.Summary, "Node.js 环境检测", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void BrowseNode_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择 node.exe";
            ofd.Filter = "Node.js (node.exe)|node.exe|可执行文件 (*.exe)|*.exe";
            if (ofd.ShowDialog(this) == true)
            {
                NodeExeBox.Text = ofd.FileName;
                _settings.NodeExecutablePath = ofd.FileName;
                RefreshNodeStatus();
            }
        }

        private void ScanPython_Click(object sender, RoutedEventArgs e)
        {
            List<PythonEnvItem> found = PythonEnvService.DiscoverLocalEnvironments();
            int added = 0;
            for (int i = 0; i < found.Count; i++)
            {
                bool exists = false;
                for (int j = 0; j < _pythonEnvs.Count; j++)
                {
                    if (string.Equals(_pythonEnvs[j].ExecutablePath, found[i].ExecutablePath, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    found[i].IsDefault = _pythonEnvs.Count == 0;
                    _pythonEnvs.Add(found[i]);
                    added++;
                }
            }

            MessageBox.Show(this,
                added > 0 ? string.Format("扫描完成，新发现 {0} 个可用 Python 环境。", added) : "扫描完成，未发现新的 Python 环境。",
                "Python 环境扫描",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void AddPython_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择 Python 解释器 (python.exe)";
            ofd.Filter = "Python 解释器 (python.exe;pythonw.exe)|python.exe;pythonw.exe|可执行文件 (*.exe)|*.exe";
            if (ofd.ShowDialog(this) != true) return;

            for (int i = 0; i < _pythonEnvs.Count; i++)
            {
                if (string.Equals(_pythonEnvs[i].ExecutablePath, ofd.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "该 Python 环境已在列表中。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }

            string ver = PythonEnvService.DetectVersion(ofd.FileName);
            string dirName = Path.GetFileName(Path.GetDirectoryName(ofd.FileName));
            if (string.Equals(dirName, "Scripts", StringComparison.OrdinalIgnoreCase))
            {
                dirName = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(ofd.FileName))) + " (venv)";
            }

            _pythonEnvs.Add(new PythonEnvItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = string.IsNullOrWhiteSpace(dirName) ? "Custom Python" : dirName,
                ExecutablePath = ofd.FileName,
                Version = ver,
                IsDefault = _pythonEnvs.Count == 0
            });
        }

        private void SetDefaultPython_Click(object sender, RoutedEventArgs e)
        {
            PythonEnvItem selected = PythonEnvListBox.SelectedItem as PythonEnvItem;
            if (selected == null) return;
            for (int i = 0; i < _pythonEnvs.Count; i++)
            {
                _pythonEnvs[i].IsDefault = _pythonEnvs[i] == selected;
            }
        }

        private void RemovePython_Click(object sender, RoutedEventArgs e)
        {
            PythonEnvItem selected = PythonEnvListBox.SelectedItem as PythonEnvItem;
            if (selected == null) return;
            bool wasDefault = selected.IsDefault;
            _pythonEnvs.Remove(selected);
            if (wasDefault && _pythonEnvs.Count > 0)
            {
                _pythonEnvs[0].IsDefault = true;
            }
        }

        private void OpenDataDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("explorer.exe", "\"" + _dataStore.DataDirectory + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "无法打开目录：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ChangeDataDir_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                fbd.Description = "选择新的工具箱配置数据存放目录（将自动备份并迁移现有配置，不删除原文件）";
                fbd.SelectedPath = _dataStore.DataDirectory;
                if (fbd.ShowDialog() != WinForms.DialogResult.OK) return;
                try
                {
                    _dataStore.MigrateDataFilesToDirectory(fbd.SelectedPath);
                    _settings.CustomDataDirectory = fbd.SelectedPath;
                    DataDirText.Text = "下次启动生效的新数据目录：" + fbd.SelectedPath + "（已安全迁移并保留原目录备份）";
                    MessageBox.Show(this,
                        "已安全备份并迁移配置文件至：\n" + fbd.SelectedPath + "\n\n请重启桌面工具箱后使用新数据目录。",
                        "迁移成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "迁移数据目录失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ExportConfig_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Title = "导出工具箱配置（自动脱敏，不含密码与敏感环境变量）";
            sfd.Filter = "JSON 配置文件 (*.json)|*.json";
            sfd.FileName = "desktop_toolbox_export_" + DateTime.Now.ToString("yyyyMMdd") + ".json";
            if (sfd.ShowDialog(this) != true) return;

            try
            {
                List<ToolItem> tools = _dataStore.LoadTools();
                List<CategoryItem> cats = _dataStore.LoadCategories();
                _dataStore.ExportConfiguration(sfd.FileName, tools, cats);
                MessageBox.Show(this, "配置导出成功（已自动移除敏感环境变量与密码参数）：\n" + sfd.FileName,
                    "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ImportConfig_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择要导入的配置文件";
            ofd.Filter = "JSON 配置文件 (*.json)|*.json";
            if (ofd.ShowDialog(this) != true) return;

            try
            {
                ToolboxExportPackage pkg = _dataStore.ImportConfiguration(ofd.FileName);
                MessageBoxResult choice = MessageBox.Show(
                    this,
                    string.Format("读取到 {0} 个工具、{1} 个分类。\n\n选“是”：合并追加到现有工具列表（不覆盖已有同 ID 工具）\n选“否”：完全替换为导入的配置（操作前会自动备份）\n选“取消”：放弃导入",
                        pkg.Tools.Count, pkg.Categories.Count),
                    "选择导入方式",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (choice == MessageBoxResult.Cancel) return;

                List<ToolItem> currentTools = _dataStore.LoadTools();
                List<CategoryItem> currentCats = _dataStore.LoadCategories();
                _dataStore.CreateBackup(currentTools, currentCats, "before_import");

                if (choice == MessageBoxResult.No)
                {
                    _dataStore.SaveCategories(pkg.Categories);
                    _dataStore.SaveTools(pkg.Tools);
                }
                else
                {
                    // 合并分类
                    for (int i = 0; i < pkg.Categories.Count; i++)
                    {
                        bool exists = false;
                        for (int j = 0; j < currentCats.Count; j++)
                        {
                            if (string.Equals(currentCats[j].Id, pkg.Categories[i].Id, StringComparison.OrdinalIgnoreCase))
                            {
                                exists = true;
                                break;
                            }
                        }
                        if (!exists) currentCats.Add(pkg.Categories[i]);
                    }
                    // 合并工具
                    for (int i = 0; i < pkg.Tools.Count; i++)
                    {
                        bool exists = false;
                        for (int j = 0; j < currentTools.Count; j++)
                        {
                            if (string.Equals(currentTools[j].Id, pkg.Tools[i].Id, StringComparison.OrdinalIgnoreCase))
                            {
                                exists = true;
                                break;
                            }
                        }
                        if (!exists) currentTools.Add(pkg.Tools[i]);
                    }
                    _dataStore.SaveCategories(currentCats);
                    _dataStore.SaveTools(currentTools);
                }

                RefreshBackups();
                DataChangedByImportOrRestore = true;
                if (_onDataRestoredOrImported != null) _onDataRestoredOrImported();
                MessageBox.Show(this, "配置导入完成！", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导入失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CreateBackup_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<ToolItem> tools = _dataStore.LoadTools();
                List<CategoryItem> cats = _dataStore.LoadCategories();
                string path = _dataStore.CreateBackup(tools, cats, "manual");
                RefreshBackups();
                MessageBox.Show(this, "已创建本地备份：\n" + path, "备份成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "备份失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            BackupInfo selected = BackupsCombo.SelectedItem as BackupInfo;
            if (selected == null)
            {
                MessageBox.Show(this, "当前没有可恢复的备份。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MessageBoxResult res = MessageBox.Show(
                this,
                string.Format("确定从备份「{0}」恢复工具列表吗？\n恢复前会自动备份当前列表。", selected.FileName),
                "确认恢复",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;

            try
            {
                List<ToolItem> currentTools = _dataStore.LoadTools();
                List<CategoryItem> currentCats = _dataStore.LoadCategories();
                _dataStore.CreateBackup(currentTools, currentCats, "before_restore");

                ToolboxExportPackage pkg = _dataStore.ImportConfiguration(selected.FullPath);
                _dataStore.SaveCategories(pkg.Categories);
                _dataStore.SaveTools(pkg.Tools);
                RefreshBackups();
                DataChangedByImportOrRestore = true;
                if (_onDataRestoredOrImported != null) _onDataRestoredOrImported();
                MessageBox.Show(this, "已成功恢复备份！", "恢复成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "恢复失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            _settings.ThemeMode = GetSelectedTag(ThemeCombo, "Dark");

            CardSizeMode cardSize;
            if (Enum.TryParse<CardSizeMode>(GetSelectedTag(CardSizeCombo, "Medium"), out cardSize))
            {
                _settings.CardSize = cardSize;
            }

            CloseActionMode closeAction;
            if (Enum.TryParse<CloseActionMode>(GetSelectedTag(CloseActionCombo, "MinimizeToTray"), out closeAction))
            {
                _settings.CloseAction = closeAction;
            }

            _settings.DefaultToolsDirectory = (DefaultDirBox.Text ?? string.Empty).Trim();
            _settings.ManagedToolsRootDirectory = string.IsNullOrWhiteSpace(ManagedRootBox.Text)
                ? @"E:\APP\DesktopToolboxTools"
                : ManagedRootBox.Text.Trim();
            _settings.NodeExecutablePath = (NodeExeBox.Text ?? string.Empty).Trim();
            _settings.GitHubToken = (GitHubTokenBox.Password ?? string.Empty).Trim();
            _settings.EnableAiClassification = EnableAiCheckBox.IsChecked == true;
            _settings.AiEndpointUrl = (AiEndpointBox.Text ?? string.Empty).Trim();
            _settings.AiModelName = (AiModelBox.Text ?? string.Empty).Trim();
            _settings.AiApiKey = (AiApiKeyBox.Password ?? string.Empty).Trim();
            _settings.MinimizeToTray = MinimizeTrayCheckBox.IsChecked == true;
            _settings.ConfirmBeforeScriptLaunch = ScriptConfirmCheckBox.IsChecked == true;
            _settings.PythonEnvironments = new List<PythonEnvItem>(_pythonEnvs);

            bool wantStartup = StartupCheckBox.IsChecked == true;
            string regError;
            if (!StartupService.SetStartupEnabled(wantStartup, out regError))
            {
                MessageBox.Show(this, "更新开机自启动注册表失败：" + regError, "警告", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                _settings.StartWithWindows = wantStartup;
            }

            _dataStore.SaveSettings(_settings);
            SettingsSaved = true;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            // 若用户取消，则恢复原本主题
            ThemeService.ApplyTheme(_originalTheme, Owner);
            DialogResult = false;
            Close();
        }
    }
}
