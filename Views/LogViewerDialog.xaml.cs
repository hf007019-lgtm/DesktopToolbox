using System;
using System.Collections.Generic;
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
    public partial class LogViewerDialog : Window
    {
        private readonly DataStoreService _dataStore;
        private List<LaunchLogEntry> _allLogs = new List<LaunchLogEntry>();

        public LogViewerDialog(DataStoreService dataStore, bool isDarkTheme)
        {
            InitializeComponent();
            DwmHelper.ApplyWindowDarkMode(this, isDarkTheme);
            _dataStore = dataStore;
            LoadLogs();
        }

        private void LoadLogs()
        {
            _allLogs = _dataStore.LoadLogs();
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (LogsListView == null) return;

            string query = (SearchBox.Text ?? string.Empty).Trim().ToLowerInvariant();
            ComboBoxItem statusItem = StatusFilterCombo.SelectedItem as ComboBoxItem;
            string statusTag = statusItem != null && statusItem.Tag != null ? statusItem.Tag.ToString() : "ALL";

            List<LaunchLogEntry> filtered = new List<LaunchLogEntry>();
            for (int i = 0; i < _allLogs.Count; i++)
            {
                LaunchLogEntry entry = _allLogs[i];
                if (!string.Equals(statusTag, "ALL", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(entry.Status.ToString(), statusTag, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                if (!string.IsNullOrEmpty(query))
                {
                    string blob = ((entry.ToolName ?? "") + " " + (entry.MaskedCommand ?? "") + " " + (entry.DiagnosticMessage ?? "")).ToLowerInvariant();
                    if (!blob.Contains(query))
                    {
                        continue;
                    }
                }
                filtered.Add(entry);
            }

            LogsListView.ItemsSource = filtered;
            SummaryText.Text = string.Format("共 {0} 条日志（当前显示 {1} 条） | 存储文件：{2}",
                _allLogs.Count, filtered.Count, _dataStore.LogsFilePath);

            if (filtered.Count > 0 && LogsListView.SelectedItem == null)
            {
                LogsListView.SelectedIndex = 0;
            }
        }

        private void LogsListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            LaunchLogEntry entry = LogsListView.SelectedItem as LaunchLogEntry;
            if (entry == null)
            {
                DetailTextBox.Text = "未选中任何日志记录。";
                return;
            }
            DetailTextBox.Text = FormatEntryDetail(entry);
        }

        private static string FormatEntryDetail(LaunchLogEntry entry)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("时间：" + entry.Timestamp + (string.IsNullOrWhiteSpace(entry.TaskId) ? "" : "  |  任务ID：" + entry.TaskId));
            sb.AppendLine("工具：" + entry.ToolName + "  [" + entry.ToolTypeText + "]" +
                (string.IsNullOrWhiteSpace(entry.ToolVersion) ? "" : "  |  版本：" + entry.ToolVersion) +
                (string.IsNullOrWhiteSpace(entry.GitHubRepo) ? "" : "  |  仓库：" + entry.GitHubRepo));
            sb.AppendLine("状态：" + entry.StatusDisplay +
                (entry.ProcessId.HasValue ? "  |  PID: " + entry.ProcessId.Value : "") +
                (entry.ExitCode.HasValue ? "  |  ExitCode: " + entry.ExitCode.Value : "") +
                (entry.ElapsedMs > 0 ? "  |  耗时: " + entry.ElapsedMs + " ms" : ""));
            sb.AppendLine("启动方式：" + entry.LaunchModeSummary);
            sb.AppendLine("执行命令（已脱敏）：" + entry.MaskedCommand);
            sb.AppendLine("工作目录：" + (string.IsNullOrWhiteSpace(entry.WorkingDirectory) ? "（默认）" : entry.WorkingDirectory));
            if (!string.IsNullOrWhiteSpace(entry.EnvironmentSummary))
            {
                sb.AppendLine("运行环境：" + entry.EnvironmentSummary);
            }
            if (!string.IsNullOrWhiteSpace(entry.ExecutedSteps))
            {
                sb.AppendLine("执行步骤：" + entry.ExecutedSteps);
            }
            if (!string.IsNullOrWhiteSpace(entry.FailureStage))
            {
                sb.AppendLine("失败阶段：" + entry.FailureStage);
            }
            sb.AppendLine("诊断说明：" + entry.DiagnosticMessage);
            if (!string.IsNullOrWhiteSpace(entry.ResolutionAdvice))
            {
                sb.AppendLine("解决建议：" + entry.ResolutionAdvice);
            }
            if (!string.IsNullOrWhiteSpace(entry.StandardError))
            {
                sb.AppendLine("标准错误 (Stderr)：\n" + entry.StandardError);
            }
            if (!string.IsNullOrWhiteSpace(entry.StandardOutput))
            {
                sb.AppendLine("标准输出 (Stdout)：\n" + entry.StandardOutput);
            }
            if (!string.IsNullOrWhiteSpace(entry.ExceptionChain))
            {
                sb.AppendLine("异常链：\n" + entry.ExceptionChain);
            }
            sb.AppendLine("日志位置：" + entry.LogFileHint);
            return sb.ToString();
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void StatusFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyFilter();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            LoadLogs();
        }

        private void CopySelectedButton_Click(object sender, RoutedEventArgs e)
        {
            LaunchLogEntry entry = LogsListView.SelectedItem as LaunchLogEntry;
            if (entry == null)
            {
                MessageBox.Show(this, "请先选择一条日志记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Clipboard.SetText(FormatEntryDetail(entry));
            MessageBox.Show(this, "已复制该条脱敏日志详情到剪贴板。", "成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ExportDiagnosticButton_Click(object sender, RoutedEventArgs e)
        {
            LaunchLogEntry selected = LogsListView.SelectedItem as LaunchLogEntry;
            ToolItem focusTool = null;
            if (selected != null && !string.IsNullOrWhiteSpace(selected.ToolId))
            {
                List<ToolItem> tools = _dataStore.LoadTools();
                for (int i = 0; i < tools.Count; i++)
                {
                    if (string.Equals(tools[i].Id, selected.ToolId, StringComparison.OrdinalIgnoreCase))
                    {
                        focusTool = tools[i];
                        break;
                    }
                }
            }

            AppSettings settings = _dataStore.LoadSettings();
            string report = DiagnosticReportService.BuildReport(
                focusTool, _dataStore, settings, selected != null ? FormatEntryDetail(selected) : string.Empty);

            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Title = "导出脱敏诊断报告";
            sfd.Filter = "文本诊断报告 (*.txt)|*.txt";
            sfd.InitialDirectory = Directory.Exists(@"E:\Downloads") ? @"E:\Downloads" : Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            sfd.FileName = "DesktopToolbox_Diagnostic_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            if (sfd.ShowDialog(this) != true) return;

            File.WriteAllText(sfd.FileName, report, new UTF8Encoding(false));
            MessageBox.Show(this, "诊断报告（已自动脱敏）已保存：\n" + sfd.FileName, "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            SaveFileDialog sfd = new SaveFileDialog();
            sfd.Title = "导出运行日志（已脱敏）";
            sfd.Filter = "文本日志 (*.txt)|*.txt|JSON 日志 (*.json)|*.json";
            sfd.FileName = "toolbox_logs_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            if (sfd.ShowDialog(this) != true) return;

            try
            {
                if (sfd.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    File.WriteAllText(sfd.FileName, JsonHelper.Serialize(_allLogs, true), new UTF8Encoding(false));
                }
                else
                {
                    StringBuilder sb = new StringBuilder();
                    for (int i = 0; i < _allLogs.Count; i++)
                    {
                        sb.AppendLine(FormatEntryDetail(_allLogs[i]));
                        sb.AppendLine(new string('-', 60));
                    }
                    File.WriteAllText(sfd.FileName, sb.ToString(), new UTF8Encoding(false));
                }
                MessageBox.Show(this, "日志已导出：\n" + sfd.FileName, "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "导出失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            MessageBoxResult res = MessageBox.Show(this, "确定要清空所有运行日志吗？", "确认清空",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (res != MessageBoxResult.Yes) return;

            _dataStore.ClearLogs();
            LoadLogs();
            DetailTextBox.Text = "日志已清空。";
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
