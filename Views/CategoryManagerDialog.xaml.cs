using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using DesktopToolbox.Helpers;
using DesktopToolbox.Models;

namespace DesktopToolbox.Views
{
    public partial class CategoryManagerDialog : Window
    {
        private readonly ObservableCollection<CategoryItem> _categories;
        private readonly List<ToolItem> _tools;
        private readonly string[] _colorOptions = new string[]
        {
            "#3B82F6", "#8B5CF6", "#10B981", "#F59E0B", "#EC4899", "#06B6D4", "#6366F1", "#EF4444", "#64748B"
        };

        public bool HasChanges { get; private set; }

        public CategoryManagerDialog(List<CategoryItem> categories, List<ToolItem> tools, bool isDarkTheme)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);

            _tools = tools ?? new List<ToolItem>();
            _categories = new ObservableCollection<CategoryItem>(categories ?? new List<CategoryItem>());
            RefreshToolCounts();

            CategoryListBox.ItemsSource = _categories;
            for (int i = 0; i < _colorOptions.Length; i++)
            {
                ColorComboBox.Items.Add(_colorOptions[i]);
            }
            ColorComboBox.SelectedIndex = 0;

            if (_categories.Count > 0)
            {
                CategoryListBox.SelectedIndex = 0;
            }
            UpdateButtonStates();
        }

        public List<CategoryItem> GetCategories()
        {
            return new List<CategoryItem>(_categories);
        }

        private void RefreshToolCounts()
        {
            for (int i = 0; i < _categories.Count; i++)
            {
                int count = 0;
                for (int j = 0; j < _tools.Count; j++)
                {
                    if (string.Equals(_tools[j].CategoryId, _categories[i].Id, StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
                _categories[i].ToolCount = count;
            }
        }

        private void CategoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            CategoryItem selected = CategoryListBox.SelectedItem as CategoryItem;
            if (selected != null)
            {
                CategoryNameBox.Text = selected.Name;
                ColorComboBox.SelectedItem = selected.AccentColor;
                if (ColorComboBox.SelectedIndex < 0)
                {
                    ColorComboBox.SelectedIndex = 0;
                }
            }
            UpdateButtonStates();
        }

        private void UpdateButtonStates()
        {
            CategoryItem selected = CategoryListBox.SelectedItem as CategoryItem;
            RenameButton.IsEnabled = selected != null;
            DeleteButton.IsEnabled = selected != null && !selected.IsBuiltIn;
        }

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            string name = (CategoryNameBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show(this, "请输入分类名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            for (int i = 0; i < _categories.Count; i++)
            {
                if (string.Equals(_categories[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "已存在同名分类。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }

            string color = ColorComboBox.SelectedItem as string;
            if (string.IsNullOrEmpty(color)) color = "#3B82F6";

            CategoryItem item = new CategoryItem
            {
                Id = "cat_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Name = name,
                IconGlyph = "\uE8F1",
                AccentColor = color,
                IsBuiltIn = false,
                SortOrder = _categories.Count + 1,
                ToolCount = 0
            };

            _categories.Add(item);
            CategoryListBox.SelectedItem = item;
            HasChanges = true;
        }

        private void RenameButton_Click(object sender, RoutedEventArgs e)
        {
            CategoryItem selected = CategoryListBox.SelectedItem as CategoryItem;
            if (selected == null) return;

            string name = (CategoryNameBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show(this, "分类名称不能为空。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            for (int i = 0; i < _categories.Count; i++)
            {
                if (_categories[i] != selected && string.Equals(_categories[i].Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "已存在同名分类。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }

            selected.Name = name;
            string color = ColorComboBox.SelectedItem as string;
            if (!string.IsNullOrEmpty(color))
            {
                selected.AccentColor = color;
            }

            for (int i = 0; i < _tools.Count; i++)
            {
                if (string.Equals(_tools[i].CategoryId, selected.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _tools[i].CategoryName = name;
                }
            }

            HasChanges = true;
        }

        private void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            CategoryItem selected = CategoryListBox.SelectedItem as CategoryItem;
            if (selected == null || selected.IsBuiltIn) return;

            MessageBoxResult res = MessageBox.Show(
                this,
                string.Format("确定删除自定义分类「{0}」吗？\n该分类下的工具将自动移动到“其他工具”，不会删除任何本地文件。", selected.Name),
                "确认删除分类",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res != MessageBoxResult.Yes) return;

            for (int i = 0; i < _tools.Count; i++)
            {
                if (string.Equals(_tools[i].CategoryId, selected.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _tools[i].CategoryId = "cat_other";
                    _tools[i].CategoryName = "其他工具";
                }
            }

            _categories.Remove(selected);
            RefreshToolCounts();
            if (_categories.Count > 0)
            {
                CategoryListBox.SelectedIndex = 0;
            }
            HasChanges = true;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
