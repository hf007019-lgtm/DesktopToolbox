using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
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
    public class EnvVarRow : INotifyPropertyChanged
    {
        private string _key;
        private string _value;

        public string Key
        {
            get { return _key; }
            set { _key = value; OnPropertyChanged("Key"); }
        }

        public string Value
        {
            get { return _value; }
            set { _value = value; OnPropertyChanged("Value"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    public partial class ToolEditDialog : Window
    {
        private readonly ToolItem _editingTool;
        private readonly AppSettings _settings;
        private readonly IconService _iconService;
        private readonly ToolLauncherService _launcher = new ToolLauncherService();
        private readonly ObservableCollection<EnvVarRow> _envRows = new ObservableCollection<EnvVarRow>();
        private string _customIconPath = string.Empty;
        private bool _isInitializing = true;

        public ToolItem ResultTool { get; private set; }

        public ToolEditDialog(
            ToolItem existingTool,
            List<CategoryItem> categories,
            AppSettings settings,
            IconService iconService,
            bool isDarkTheme,
            string prefilledPath)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);

            _settings = settings ?? new AppSettings();
            _iconService = iconService ?? new IconService();

            CategoryCombo.ItemsSource = categories;
            PythonEnvCombo.ItemsSource = _settings.PythonEnvironments;
            EnvVarsList.ItemsSource = _envRows;

            if (existingTool != null)
            {
                _editingTool = existingTool.Clone();
                DialogTitleText.Text = "编辑工具信息";
                Title = "编辑工具 - " + existingTool.Name;
            }
            else
            {
                _editingTool = new ToolItem();
                DialogTitleText.Text = "添加新工具";
                Title = "添加新工具";
            }

            LoadFieldsFromTool(_editingTool);

            if (!string.IsNullOrWhiteSpace(prefilledPath))
            {
                ApplyDroppedOrSelectedPath(prefilledPath);
            }

            _isInitializing = false;
            RefreshIconPreview();
            RefreshCommandPreview();
        }

        private void LoadFieldsFromTool(ToolItem tool)
        {
            NameBox.Text = tool.Name ?? string.Empty;
            DescBox.Text = tool.Description ?? string.Empty;
            TagsBox.Text = tool.Tags != null ? string.Join(", ", tool.Tags.ToArray()) : string.Empty;
            SourceUrlBox.Text = tool.SourceUrl ?? string.Empty;
            TargetPathBox.Text = tool.TargetPath ?? string.Empty;
            ArgumentsBox.Text = tool.Arguments ?? string.Empty;
            WorkDirBox.Text = tool.WorkingDirectory ?? string.Empty;
            CustomCmdBox.Text = tool.CustomCommand ?? string.Empty;
            FavoriteCheckBox.IsChecked = tool.IsFavorite;
            _customIconPath = tool.IconPath ?? string.Empty;

            // 类型
            for (int i = 0; i < TypeCombo.Items.Count; i++)
            {
                ComboBoxItem item = TypeCombo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, tool.ToolType.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    TypeCombo.SelectedIndex = i;
                    break;
                }
            }
            if (TypeCombo.SelectedIndex < 0) TypeCombo.SelectedIndex = 0;

            // 分类
            CategoryCombo.SelectedValue = tool.CategoryId;
            if (CategoryCombo.SelectedIndex < 0 && CategoryCombo.Items.Count > 0)
            {
                CategoryCombo.SelectedIndex = CategoryCombo.Items.Count - 1;
            }

            // Python 环境
            if (!string.IsNullOrWhiteSpace(tool.PythonEnvId))
            {
                PythonEnvCombo.SelectedValue = tool.PythonEnvId;
            }
            else if (_settings.PythonEnvironments != null && _settings.PythonEnvironments.Count > 0)
            {
                for (int i = 0; i < _settings.PythonEnvironments.Count; i++)
                {
                    if (_settings.PythonEnvironments[i].IsDefault)
                    {
                        PythonEnvCombo.SelectedIndex = i;
                        break;
                    }
                }
                if (PythonEnvCombo.SelectedIndex < 0) PythonEnvCombo.SelectedIndex = 0;
            }

            // 环境变量
            _envRows.Clear();
            if (tool.EnvironmentVariables != null)
            {
                foreach (KeyValuePair<string, string> kv in tool.EnvironmentVariables)
                {
                    _envRows.Add(new EnvVarRow { Key = kv.Key, Value = kv.Value });
                }
            }

            UpdateTypeDependentVisibility();
        }

        private ToolType GetSelectedToolType()
        {
            ComboBoxItem item = TypeCombo.SelectedItem as ComboBoxItem;
            if (item != null && item.Tag != null)
            {
                ToolType parsed;
                if (Enum.TryParse<ToolType>(item.Tag.ToString(), out parsed))
                {
                    return parsed;
                }
            }
            return ToolType.Executable;
        }

        private void SelectToolType(ToolType type)
        {
            for (int i = 0; i < TypeCombo.Items.Count; i++)
            {
                ComboBoxItem item = TypeCombo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, type.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    TypeCombo.SelectedIndex = i;
                    break;
                }
            }
        }

        private void UpdateTypeDependentVisibility()
        {
            ToolType type = GetSelectedToolType();
            PythonEnvPanel.Visibility = type == ToolType.Python ? Visibility.Visible : Visibility.Collapsed;

            switch (type)
            {
                case ToolType.Web:
                    TargetPathLabel.Text = "网页地址 (http:// 或 https://) *";
                    break;
                case ToolType.Folder:
                    TargetPathLabel.Text = "本地文件夹路径 *";
                    break;
                case ToolType.CustomCommand:
                    TargetPathLabel.Text = "关联路径（可选，用于图标或工作目录定位）";
                    break;
                default:
                    TargetPathLabel.Text = "程序或脚本文件路径 *";
                    break;
            }
        }

        public static ToolType DetectToolTypeFromPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return ToolType.Executable;
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return ToolType.Web;
            }
            if (Directory.Exists(path))
            {
                return ToolType.Folder;
            }
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".bat" || ext == ".cmd") return ToolType.Batch;
            if (ext == ".ps1") return ToolType.PowerShell;
            if (ext == ".py" || ext == ".pyw") return ToolType.Python;
            if (ext == ".url") return ToolType.Web;
            return ToolType.Executable;
        }

        private void ApplyDroppedOrSelectedPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string cleanPath = path.Trim();

            // 如果是 .url 快捷方式，尝试解析 URL=
            if (File.Exists(cleanPath) && string.Equals(Path.GetExtension(cleanPath), ".url", StringComparison.OrdinalIgnoreCase))
            {
                string parsedUrl = TryParseUrlShortcut(cleanPath);
                if (!string.IsNullOrEmpty(parsedUrl))
                {
                    SelectToolType(ToolType.Web);
                    TargetPathBox.Text = parsedUrl;
                    if (string.IsNullOrWhiteSpace(NameBox.Text))
                    {
                        NameBox.Text = Path.GetFileNameWithoutExtension(cleanPath);
                    }
                    return;
                }
            }

            ToolType detected = DetectToolTypeFromPath(cleanPath);
            SelectToolType(detected);
            TargetPathBox.Text = cleanPath;

            if (string.IsNullOrWhiteSpace(NameBox.Text))
            {
                if (Directory.Exists(cleanPath))
                {
                    NameBox.Text = Path.GetFileName(cleanPath.TrimEnd('\\', '/'));
                }
                else
                {
                    NameBox.Text = Path.GetFileNameWithoutExtension(cleanPath);
                }
            }

            if (string.IsNullOrWhiteSpace(WorkDirBox.Text) && detected != ToolType.Web)
            {
                try
                {
                    WorkDirBox.Text = Directory.Exists(cleanPath) ? cleanPath : Path.GetDirectoryName(cleanPath);
                }
                catch
                {
                }
            }
        }

        private static string TryParseUrlShortcut(string urlFilePath)
        {
            try
            {
                string[] lines = File.ReadAllLines(urlFilePath);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    {
                        return lines[i].Substring(4).Trim();
                    }
                }
            }
            catch
            {
            }
            return string.Empty;
        }

        private void RefreshIconPreview()
        {
            ToolItem temp = BuildTempToolFromInputs();
            var icon = _iconService.ResolveToolIcon(temp);
            PreviewIconImage.Source = icon;
            PreviewLetterText.Text = temp.InitialLetter;
            PreviewLetterText.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshCommandPreview()
        {
            if (_isInitializing) return;
            ToolItem temp = BuildTempToolFromInputs();
            string err;
            LaunchCommandPlan plan = _launcher.BuildPlan(temp, _settings, out err);
            if (plan != null)
            {
                CommandPreviewText.Text = plan.MaskedCommand;
            }
            else
            {
                CommandPreviewText.Text = "（待完善：" + err + "）";
            }
        }

        private ToolItem BuildTempToolFromInputs()
        {
            ToolItem item = _editingTool.Clone();
            item.Name = (NameBox.Text ?? string.Empty).Trim();
            item.Description = (DescBox.Text ?? string.Empty).Trim();
            item.ToolType = GetSelectedToolType();
            item.TargetPath = (TargetPathBox.Text ?? string.Empty).Trim();
            item.Arguments = (ArgumentsBox.Text ?? string.Empty).Trim();
            item.WorkingDirectory = (WorkDirBox.Text ?? string.Empty).Trim();
            item.CustomCommand = (CustomCmdBox.Text ?? string.Empty).Trim();
            item.SourceUrl = (SourceUrlBox.Text ?? string.Empty).Trim();
            item.IconPath = _customIconPath ?? string.Empty;
            item.IsFavorite = FavoriteCheckBox.IsChecked == true;

            CategoryItem cat = CategoryCombo.SelectedItem as CategoryItem;
            if (cat != null)
            {
                item.CategoryId = cat.Id;
                item.CategoryName = cat.Name;
            }

            if (PythonEnvCombo.SelectedValue != null)
            {
                item.PythonEnvId = PythonEnvCombo.SelectedValue.ToString();
            }

            // 标签解析
            List<string> tags = new List<string>();
            string rawTags = TagsBox.Text ?? string.Empty;
            string[] split = rawTags.Split(new char[] { ',', '，', ';' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < split.Length; i++)
            {
                string t = split[i].Trim();
                if (!string.IsNullOrEmpty(t) && !tags.Contains(t))
                {
                    tags.Add(t);
                }
            }
            item.Tags = tags;

            // 环境变量
            Dictionary<string, string> env = new Dictionary<string, string>();
            for (int i = 0; i < _envRows.Count; i++)
            {
                string k = (_envRows[i].Key ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(k))
                {
                    env[k] = _envRows[i].Value ?? string.Empty;
                }
            }
            item.EnvironmentVariables = env;

            item.RefreshPathStatus();
            return item;
        }

        private void TypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing) return;
            UpdateTypeDependentVisibility();
            RefreshIconPreview();
            RefreshCommandPreview();
        }

        private void PythonEnvCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshCommandPreview();
        }

        private void TargetPathBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            RefreshIconPreview();
            RefreshCommandPreview();
        }

        private void AnyField_Changed(object sender, TextChangedEventArgs e)
        {
            if (_isInitializing) return;
            PreviewLetterText.Text = string.IsNullOrWhiteSpace(NameBox.Text) ? "T" : NameBox.Text.Trim().Substring(0, 1).ToUpperInvariant();
            RefreshCommandPreview();
        }

        private void BrowseFile_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择工具程序或脚本";
            ofd.Filter = "所有支持的文件 (*.exe;*.bat;*.cmd;*.ps1;*.py;*.pyw;*.lnk;*.url)|*.exe;*.bat;*.cmd;*.ps1;*.py;*.pyw;*.lnk;*.url|所有文件 (*.*)|*.*";
            if (!string.IsNullOrWhiteSpace(_settings.DefaultToolsDirectory) && Directory.Exists(_settings.DefaultToolsDirectory))
            {
                ofd.InitialDirectory = _settings.DefaultToolsDirectory;
            }
            if (ofd.ShowDialog(this) == true)
            {
                ApplyDroppedOrSelectedPath(ofd.FileName);
            }
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                fbd.Description = "选择要添加的本地项目或工具文件夹";
                if (!string.IsNullOrWhiteSpace(_settings.DefaultToolsDirectory) && Directory.Exists(_settings.DefaultToolsDirectory))
                {
                    fbd.SelectedPath = _settings.DefaultToolsDirectory;
                }
                if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    ApplyDroppedOrSelectedPath(fbd.SelectedPath);
                }
            }
        }

        private void BrowseWorkDir_Click(object sender, RoutedEventArgs e)
        {
            using (WinForms.FolderBrowserDialog fbd = new WinForms.FolderBrowserDialog())
            {
                fbd.Description = "选择工具运行时的工作目录";
                if (!string.IsNullOrWhiteSpace(WorkDirBox.Text) && Directory.Exists(WorkDirBox.Text))
                {
                    fbd.SelectedPath = WorkDirBox.Text;
                }
                if (fbd.ShowDialog() == WinForms.DialogResult.OK)
                {
                    WorkDirBox.Text = fbd.SelectedPath;
                }
            }
        }

        private void OpenTargetDir_Click(object sender, RoutedEventArgs e)
        {
            string p = (TargetPathBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(p)) return;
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
                    MessageBox.Show(this, "当前路径不存在，无法打开目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "打开目录失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BrowseIcon_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog ofd = new OpenFileDialog();
            ofd.Title = "选择自定义图标图片或程序图标";
            ofd.Filter = "图标与图片 (*.png;*.jpg;*.jpeg;*.ico;*.exe)|*.png;*.jpg;*.jpeg;*.ico;*.exe|所有文件 (*.*)|*.*";
            if (ofd.ShowDialog(this) == true)
            {
                _customIconPath = ofd.FileName;
                _iconService.InvalidateCache(_customIconPath);
                RefreshIconPreview();
            }
        }

        private void ClearIcon_Click(object sender, RoutedEventArgs e)
        {
            _customIconPath = string.Empty;
            RefreshIconPreview();
        }

        private void AddEnvRow_Click(object sender, RoutedEventArgs e)
        {
            _envRows.Add(new EnvVarRow { Key = string.Empty, Value = string.Empty });
        }

        private void RemoveEnvRow_Click(object sender, RoutedEventArgs e)
        {
            Button btn = sender as Button;
            EnvVarRow row = btn != null ? btn.Tag as EnvVarRow : null;
            if (row != null)
            {
                _envRows.Remove(row);
            }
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
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0)
                {
                    ApplyDroppedOrSelectedPath(files[0]);
                }
            }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            ToolItem candidate = BuildTempToolFromInputs();
            if (string.IsNullOrWhiteSpace(candidate.Name))
            {
                MessageBox.Show(this, "请输入工具名称。", "验证提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                NameBox.Focus();
                return;
            }

            if (candidate.ToolType == ToolType.CustomCommand)
            {
                if (string.IsNullOrWhiteSpace(candidate.CustomCommand))
                {
                    MessageBox.Show(this, "自定义启动命令模式下，请填写启动命令。", "验证提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                    CustomCmdBox.Focus();
                    return;
                }
            }
            else if (string.IsNullOrWhiteSpace(candidate.TargetPath))
            {
                MessageBox.Show(this, "请填写或选择目标路径 / 网址。", "验证提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                TargetPathBox.Focus();
                return;
            }
            else if (candidate.ToolType == ToolType.Web &&
                     !candidate.TargetPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                     !candidate.TargetPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "网页工具地址必须以 http:// 或 https:// 开头。", "验证提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                TargetPathBox.Focus();
                return;
            }

            candidate.DisplayIcon = _iconService.ResolveToolIcon(candidate);
            ResultTool = candidate;
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
